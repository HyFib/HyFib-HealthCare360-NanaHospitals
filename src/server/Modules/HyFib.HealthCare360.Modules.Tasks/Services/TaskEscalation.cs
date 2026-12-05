using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Modules.Tasks.Services;

/// <summary>Who a task concerns: the members of a role's queue, for notifications and for the queue's access rules.</summary>
internal sealed class TaskAudience(HospitalDbContext db)
{
    /// <summary>The active staff who hold the role (a role in use) and work in the facility.</summary>
    public Task<List<Guid>> RoleMembersAsync(string role, Guid facilityId, CancellationToken ct) =>
        db.Set<User>()
            .Where(u => u.IsActive && u.Type == UserType.Staff
                        && u.Roles.Any(r => r.Role!.IsActive && r.Role.Name == role)
                        && (u.AllFacilities || u.Facilities.Any(f => f.FacilityId == facilityId)))
            .Select(u => u.Id)
            .ToListAsync(ct);
}

/// <summary>
/// Every 5 minutes on nodes that run jobs: raises overdue tasks (TSK-05). Level 1, once a task is past its due time, tells the
/// assignee, or the members of its role's queue, and the supervisors (holders of <c>tasks.manage</c>); level 2, once it is
/// late by the facility's further grace, tells the hospital administrators (holders of <c>tasks.escalations</c>). A task
/// rises one level a run and never falls, so running again tells nobody twice. (The hospital's other jobs are hosted
/// services too, so this one follows them rather than adding a second scheduler.)
/// </summary>
internal sealed class TaskEscalationJob(
    IServiceScopeFactory scopeFactory,
    IOptions<PlatformOptions> options,
    TimeProvider time,
    JobHeartbeats heartbeats,
    ILogger<TaskEscalationJob> logger) : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunsJobs)
        {
            return;
        }

        heartbeats.Expect(nameof(TaskEscalationJob), Interval);
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var escalated = await scope.ServiceProvider.GetRequiredService<TaskEscalationMonitor>().EscalateOverdueAsync(stoppingToken);
                if (escalated > 0)
                {
                    logger.LogInformation("Task escalation: {Count} task(s) escalated", escalated);
                }

                heartbeats.Beat(nameof(TaskEscalationJob));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Task escalation failed; it will run again in {Minutes} minutes", Interval.TotalMinutes);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

/// <summary>One pass of the escalation, a scoped unit of work holding a PostgreSQL advisory lock so two job nodes never escalate twice.</summary>
internal sealed class TaskEscalationMonitor(
    HospitalDbContext db,
    TaskSettings settings,
    TaskAudience audience,
    INotificationService notifications,
    IOutbox outbox,
    TimeProvider time)
{
    private const long EscalationLockKey = 4_247_511;
    internal const int BatchSize = 200;

    public async Task<int> EscalateOverdueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        List<(WorkItem Item, int Level)> escalated = [];
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock({EscalationLockKey}) AS \"Value\"").SingleAsync(ct))
            {
                return 0;
            }

            // The batch holds only the tasks whose next level is due (EscalationRules.LevelFor): late and not raised yet, or
            // raised once and late by more than its facility's grace. Tasks still within their grace would otherwise fill it
            // run after run, and hold back newer late tasks, in their facility or another, for as long as the grace lasts.
            var graces = new Dictionary<Guid, int>();
            List<WorkItem> due = [];
            foreach (var facilityId in await Overdue(now).Select(t => t.FacilityId).Distinct().ToListAsync(ct))
            {
                var grace = graces[facilityId] = await settings.Level2GraceMinutesAsync(facilityId, ct);
                var level2Before = now.AddMinutes(-grace);
                due.AddRange(await Overdue(now)
                    .Where(t => t.FacilityId == facilityId && (t.EscalationLevel == 0 || t.DueAt <= level2Before))
                    .OrderBy(t => t.DueAt)
                    .Take(BatchSize)
                    .ToListAsync(ct));
            }

            foreach (var item in due.OrderBy(t => t.DueAt).Take(BatchSize))
            {
                if (EscalationRules.NextLevel(item, now, graces[item.FacilityId]) is { } level && item.Escalate(level, now))
                {
                    escalated.Add((item, level));
                    TasksRealtime.ChangedAfterCommit(outbox, item);
                }
            }

            if (escalated.Count == 0)
            {
                return 0;
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        // Alerts follow the commit: one may be lost, but none is sent for an escalation that was not saved.
        foreach (var (item, level) in escalated)
        {
            await NotifyAsync(item, level, ct);
        }

        return escalated.Count;
    }

    /// <summary>The open tasks past their due time and not yet at the top level, in every facility.</summary>
    private IQueryable<WorkItem> Overdue(DateTimeOffset now) =>
        db.Set<WorkItem>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(t => (t.Status == WorkItemStatus.Open || t.Status == WorkItemStatus.InProgress || t.Status == WorkItemStatus.Blocked)
                        && t.DueAt < now && t.EscalationLevel < 2);

    private async Task NotifyAsync(WorkItem item, int level, CancellationToken ct)
    {
        var late = item.DueAt is { } due ? (int)Math.Max(1, (time.GetUtcNow() - due).TotalMinutes) : 0;
        var title = level == 1 ? $"Task overdue: {item.Title}" : $"Task long overdue: {item.Title}";
        var body = $"{item.Title} is {late} minute(s) past its due time{(item.AssigneeRole is { } role ? $" (queue: {role})" : string.Empty)}.";
        var severity = level == 1 ? "warning" : "critical";
        var link = $"/tasks?task={item.Id}";
        if (level == 1)
        {
            var people = new List<Guid>();
            if (item.AssigneeUserId is { } assignee)
            {
                people.Add(assignee);
            }
            else if (item.AssigneeRole is { } queue)
            {
                people.AddRange(await audience.RoleMembersAsync(queue, item.FacilityId, ct));
            }

            await notifications.NotifyUsersAsync(people, title, body, link, "tasks", severity, ct);
            await notifications.NotifyPermissionHoldersAsync(TasksPermissions.Manage, item.FacilityId, title, body, link, "tasks", severity, ct);
        }
        else
        {
            await notifications.NotifyPermissionHoldersAsync(TasksPermissions.Escalations, item.FacilityId, title, body, link, "tasks", severity, ct);
        }
    }
}
