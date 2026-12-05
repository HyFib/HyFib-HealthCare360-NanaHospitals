using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Modules.Tasks.Features.Tasks;
using HyFib.HealthCare360.Platform.Identity;
using JourneyStep = HyFib.HealthCare360.Modules.Tasks.Features.Tasks.JourneyStep;

namespace HyFib.HealthCare360.Modules.Tasks.Services;

public enum TaskScope
{
    /// <summary>Tasks assigned to the user.</summary>
    Mine,

    /// <summary>Unassigned tasks in the queues of the user's roles.</summary>
    Queues,

    /// <summary>Every task of the facility: supervisors only (the caller checks).</summary>
    All,
}

public sealed record TaskFilter(
    TaskScope Scope,
    WorkItemStatus? Status = null,
    string? TypeCode = null,
    Guid? DepartmentId = null,
    Guid? PatientId = null,
    bool? OverdueOnly = null,
    bool IncludeClosed = false,
    Guid? AssigneeUserId = null,
    string? Role = null);

/// <summary>
/// The task lists, the detail, the end-to-end view of a source record and the turnaround summary (TSK-06). Lists name a
/// patient by UHID and name, a restricted (VIP) patient by initials as the OPD queue does; opening a task of a patient
/// follows the restricted-record rules and is audited as patient-record access.
/// </summary>
public sealed class TaskQueries(
    HospitalDbContext db,
    ICurrentUser currentUser,
    TaskService service,
    TaskSettings settings,
    PatientAccessGuard guard,
    IAuditLogger audit,
    TimeProvider time)
{
    /// <summary>The most finished tasks one turnaround summary reads.</summary>
    public const int MaxTatRows = 100_000;

    public async Task<PagedResult<TaskListItem>> ListAsync(TaskFilter filter, PageRequest page, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var me = currentUser.UserId;
        var roles = currentUser.Roles.ToList();
        var tasks = db.Set<WorkItem>().AsNoTracking();
        tasks = filter.Scope switch
        {
            TaskScope.Mine => tasks.Where(t => t.AssigneeUserId == me),
            TaskScope.Queues => tasks.Where(t => t.AssigneeUserId == null && t.AssigneeRole != null && roles.Contains(t.AssigneeRole)),
            _ => tasks,
        };

        if (filter.Status is { } status)
        {
            tasks = tasks.Where(t => t.Status == status);
        }
        else if (!filter.IncludeClosed)
        {
            tasks = tasks.Where(t => t.Status == WorkItemStatus.Open || t.Status == WorkItemStatus.InProgress || t.Status == WorkItemStatus.Blocked);
        }

        if (!string.IsNullOrWhiteSpace(filter.TypeCode))
        {
            tasks = tasks.Where(t => t.TypeCode == filter.TypeCode);
        }

        if (filter.DepartmentId is { } department)
        {
            tasks = tasks.Where(t => t.DepartmentId == department);
        }

        if (filter.PatientId is { } patientId)
        {
            tasks = tasks.Where(t => t.PatientId == patientId);
        }

        if (filter.AssigneeUserId is { } assignee && filter.Scope == TaskScope.All)
        {
            tasks = tasks.Where(t => t.AssigneeUserId == assignee);
        }

        if (!string.IsNullOrWhiteSpace(filter.Role) && filter.Scope == TaskScope.All)
        {
            tasks = tasks.Where(t => t.AssigneeRole == filter.Role);
        }

        if (filter.OverdueOnly == true)
        {
            tasks = tasks.Where(t => (t.Status == WorkItemStatus.Open || t.Status == WorkItemStatus.InProgress || t.Status == WorkItemStatus.Blocked)
                                     && t.DueAt != null && t.DueAt < now);
        }

        if (page.SearchTerm is { } term)
        {
            var like = term.ToLikePattern();
            tasks = tasks.Where(t => EF.Functions.ILike(t.Title, like, QueryExtensions.LikeEscape));
        }

        var rows =
            from t in tasks
            join p in db.Set<Patient>() on t.PatientId equals p.Id into patients
            from p in patients.DefaultIfEmpty()
            join u in db.Set<User>() on t.AssigneeUserId equals u.Id into users
            from u in users.DefaultIfEmpty()
            select new { Task = t, Uhid = p.Uhid, p.FullName, Assignee = u.DisplayName };

        // Enums are stored as text, so priority is ranked explicitly: urgent first, then the earliest due, then the oldest.
        var result = await rows
            .OrderBy(r => r.Task.Priority == WorkItemPriority.Urgent ? 0 : r.Task.Priority == WorkItemPriority.High ? 1 : r.Task.Priority == WorkItemPriority.Normal ? 2 : 3)
            .ThenBy(r => r.Task.DueAt == null).ThenBy(r => r.Task.DueAt).ThenBy(r => r.Task.OpenedAt)
            .ToPagedResultAsync(page, ct);

        var withheld = await guard.WithheldChartsAsync([.. result.Items.Where(r => r.Task.PatientId != null).Select(r => r.Task.PatientId!.Value).Distinct()], ct);
        return result.Map(r => ToItem(r.Task, r.Uhid, Name(r.Task.PatientId, r.FullName, withheld), r.Assignee, now));
    }

    public async Task<TaskSummary> SummaryAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var me = currentUser.UserId;
        var roles = currentUser.Roles.ToList();
        var open = db.Set<WorkItem>().AsNoTracking()
            .Where(t => t.Status == WorkItemStatus.Open || t.Status == WorkItemStatus.InProgress || t.Status == WorkItemStatus.Blocked);
        var mine = open.Where(t => t.AssigneeUserId == me);
        return new TaskSummary(
            await mine.CountAsync(ct),
            await mine.CountAsync(t => t.DueAt != null && t.DueAt < now, ct),
            await open.CountAsync(t => t.AssigneeUserId == null && t.AssigneeRole != null && roles.Contains(t.AssigneeRole), ct));
    }

    public async Task<Result<TaskDetail>> GetAsync(Guid id, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var item = await db.Set<WorkItem>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (item is null || !await service.CanSeeAsync(item, ct))
        {
            return Error.NotFound(nameof(WorkItem), id);
        }

        string? uhid = null;
        string? patientName = null;
        if (item.PatientId is { } patientId)
        {
            var access = await guard.EnsureCanOpenAsync(patientId, ct);
            if (access.IsFailure)
            {
                return access.Error!;
            }

            var patient = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == patientId).Select(p => new { p.Uhid, p.FullName }).FirstAsync(ct);
            (uhid, patientName) = (patient.Uhid, patient.FullName);
            await audit.PatientRecordAccessedAsync(patientId, "Opened a task", ct);
        }

        var history = await db.Set<WorkItemHistory>().AsNoTracking().Where(h => h.WorkItemId == id).OrderBy(h => h.At).ToListAsync(ct);
        var comments = await db.Set<WorkItemComment>().AsNoTracking().Where(c => c.WorkItemId == id).OrderBy(c => c.At).ToListAsync(ct);
        var userIds = history.Select(h => h.ByUserId).Concat(comments.Select(c => c.ByUserId)).Append(item.AssigneeUserId).OfType<Guid>().Distinct().ToList();
        var names = await db.Set<User>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        string? NameOf(Guid? user) => user is { } key ? names.GetValueOrDefault(key) : null;

        var mayCancelOrReopen = await service.CanCancelOrReopenAsync(item, ct);
        return new TaskDetail(
            ToItem(item, uhid, patientName, NameOf(item.AssigneeUserId), now),
            item.Description, item.BlockedReason, item.CancelReason, item.Origin, item.StartedAt, item.CompletedAt, item.WaitMinutes, item.TurnaroundMinutes,
            await service.CanWorkAsync(item, ct), await service.CanManageAsync(ct), item.IsOpen && mayCancelOrReopen, !item.IsOpen && mayCancelOrReopen,
            [.. history.Select(h => new TaskHistoryItem(h.Action, h.At, h.ByUserId, NameOf(h.ByUserId), h.Status, h.Detail))],
            [.. comments.Select(c => new TaskCommentItem(c.Id, c.At, c.ByUserId, NameOf(c.ByUserId), c.Text))],
            item.Version);
    }

    /// <summary>Every task opened for a source record, in order, with the wait and turnaround of each step (supervisors).</summary>
    public async Task<Result<SourceJourney>> JourneyAsync(string sourceModule, string sourceReference, CancellationToken ct)
    {
        var items = await db.Set<WorkItem>().AsNoTracking()
            .Where(t => t.SourceModule == sourceModule && t.SourceReference == sourceReference)
            .OrderBy(t => t.OpenedAt)
            .ToListAsync(ct);
        if (items.Count == 0)
        {
            return Error.NotFound("Tasks", sourceReference);
        }

        string? uhid = null;
        string? name = null;
        var patientId = items.Select(t => t.PatientId).FirstOrDefault(p => p is not null);
        if (patientId is { } pid)
        {
            var access = await guard.EnsureCanOpenAsync(pid, ct);
            if (access.IsFailure)
            {
                return access.Error!;
            }

            var patient = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == pid).Select(p => new { p.Uhid, p.FullName }).FirstAsync(ct);
            (uhid, name) = (patient.Uhid, patient.FullName);
            await audit.PatientRecordAccessedAsync(pid, "Viewed the tasks of a visit", ct);
        }

        var userIds = items.Select(t => t.AssigneeUserId).OfType<Guid>().Distinct().ToList();
        var names = await db.Set<User>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var first = items.Min(t => t.OpenedAt);
        var done = items.Where(t => t.Status != WorkItemStatus.Cancelled).Select(t => t.CompletedAt).ToList();
        DateTimeOffset? last = done.Count > 0 && done.All(d => d is not null) ? done.Max() : null;
        return new SourceJourney(
            sourceModule, sourceReference, patientId, uhid, name, first, last, last is { } end ? Math.Round((end - first).TotalMinutes, 1) : null,
            [.. items.Select(t => new JourneyStep(
                t.Id, t.TypeCode, t.Title, t.Status, t.AssigneeRole, t.AssigneeUserId is { } u ? names.GetValueOrDefault(u) : null,
                t.OpenedAt, t.StartedAt, t.CompletedAt, t.DueAt, Round(t.WaitMinutes), Round(t.TurnaroundMinutes),
                t.DueAt is { } due && ((t.CompletedAt ?? time.GetUtcNow()) > due)))]);
    }

    /// <summary>Average, median and 90th-percentile turnaround of the tasks completed in the date range (hospital days), per kind.</summary>
    public async Task<Result<TatSummary>> TatAsync(DateOnly from, DateOnly to, string? typeCode, CancellationToken ct)
    {
        if (to < from)
        {
            return Error.Field("to", "The end of the range cannot be before its start.");
        }

        if (to.DayNumber - from.DayNumber > 366)
        {
            return Error.Field("to", "Choose a range of at most a year.");
        }

        var start = TasksClock.StartOfDayUtc(from);
        var end = TasksClock.StartOfDayUtc(to.AddDays(1));
        var done = db.Set<WorkItem>().AsNoTracking().Where(t => t.Status == WorkItemStatus.Done && t.CompletedAt >= start && t.CompletedAt < end);
        if (!string.IsNullOrWhiteSpace(typeCode))
        {
            done = done.Where(t => t.TypeCode == typeCode);
        }

        var rows = await done.OrderBy(t => t.CompletedAt)
            .Select(t => new { t.TypeCode, t.OpenedAt, t.StartedAt, t.CompletedAt, t.DueAt })
            .Take(MaxTatRows)
            .ToListAsync(ct);
        var types = rows.GroupBy(r => r.TypeCode).Select(g =>
        {
            var tat = TatMath.Summarise(g.Select(r => Math.Max(0, (r.CompletedAt!.Value - r.OpenedAt).TotalMinutes)), g.Count(r => r.DueAt is { } due && r.CompletedAt > due));
            var wait = g.Average(r => Math.Max(0, ((r.StartedAt ?? r.CompletedAt)!.Value - r.OpenedAt).TotalMinutes));
            return new TatRow(g.Key, TaskTypes.TitleOf(g.Key), tat.Count, tat.AverageMinutes, tat.MedianMinutes, tat.P90Minutes, Math.Round(wait, 1), tat.Late);
        }).OrderBy(r => r.Title, StringComparer.Ordinal).ToList();
        return new TatSummary(from, to, types);
    }

    /// <summary>The kinds of task with the service level the facility has set for each.</summary>
    public async Task<IReadOnlyList<TaskTypeItem>> TypesAsync(CancellationToken ct)
    {
        var items = new List<TaskTypeItem>();
        foreach (var type in TaskTypes.All)
        {
            items.Add(new TaskTypeItem(type.Code, type.Title, type.DefaultRole, await settings.SlaMinutesAsync(type.Code, currentUser.FacilityId, ct)));
        }

        return items;
    }

    private static double? Round(double? minutes) => minutes is { } value ? Math.Round(value, 1) : null;

    private static string? Name(Guid? patientId, string? fullName, IReadOnlyDictionary<Guid, ChartWithholding> withheld) =>
        fullName is null ? null
        : patientId is { } id && withheld.TryGetValue(id, out var why) && why == ChartWithholding.Restricted ? PatientNames.Restricted(fullName)
        : fullName;

    private static TaskListItem ToItem(WorkItem t, string? uhid, string? patientName, string? assignee, DateTimeOffset now) => new(
        t.Id, t.TypeCode, t.Title, t.Priority, t.Status, t.AssigneeUserId, assignee, t.AssigneeRole, t.DepartmentId, t.PatientId, uhid, patientName,
        t.SourceModule, t.SourceReference, t.OpenedAt, t.DueAt, t.IsOverdue(now), t.EscalationLevel);
}
