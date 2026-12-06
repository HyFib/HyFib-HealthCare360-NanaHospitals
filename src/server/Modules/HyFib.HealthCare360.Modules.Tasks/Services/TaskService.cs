using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Modules.Tasks.Features.Tasks;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Tasks.Services;

/// <summary>
/// Manual tasks and the actions on any task (TSK-04): create, assign and reassign, start, block, complete, cancel, reopen
/// and comment. Who may act is decided here, not by the screen: a supervisor (<c>tasks.manage</c>) on any task of the
/// facility, the assignee on theirs, and a member of the role whose queue holds an unassigned task, who takes it by
/// starting or claiming it; a task the system opened is cancelled or reopened by a supervisor only. Anyone else is refused,
/// and a task outside one's reach is not found. An action on a patient's task opens the patient's record as opening the
/// task does (EHR-07): a restricted (VIP) record's task is acted on only with <c>patients.restricted.read</c> or a
/// break-the-glass grant, and is refused (<c>patient.restricted</c>) otherwise. The steps the system closes by itself
/// (<see cref="TaskAutomation"/>) are no user's action and are not checked.
/// </summary>
public sealed class TaskService(
    HospitalDbContext db,
    ICurrentUser currentUser,
    IPermissionService permissions,
    PatientAccessGuard guard,
    TaskSettings settings,
    IOutbox outbox,
    TimeProvider time)
{
    public async Task<Result<Guid>> CreateAsync(CreateTaskRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var assignee = await ValidateAssigneeAsync(request.AssigneeUserId, request.AssigneeRole, request.DepartmentId, facilityId, ct);
        if (assignee.IsFailure)
        {
            return assignee.Error!;
        }

        if (request.AssigneeUserId is null && string.IsNullOrWhiteSpace(request.AssigneeRole))
        {
            return Error.Field("assignee", "Choose a person or a role queue.");
        }

        if (request.PatientId is { } patientId)
        {
            if (!await db.Set<Patient>().AnyAsync(p => p.Id == patientId && p.IsActive, ct))
            {
                return Error.Field("patientId", "Choose an active registered patient.");
            }

            var access = await guard.EnsureCanOpenAsync(patientId, ct);
            if (access.IsFailure)
            {
                return access.Error!;
            }
        }

        var now = time.GetUtcNow();
        if (request.DueAt is { } due && due < now.AddMinutes(-1))
        {
            return Error.Field("dueAt", "The due time cannot be in the past.");
        }

        var item = new WorkItem
        {
            FacilityId = facilityId,
            TypeCode = TaskTypes.Manual,
            Title = request.Title.Trim(),
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            Priority = request.Priority,
            Origin = WorkItemOrigin.Manual,
            AssigneeUserId = request.AssigneeUserId,
            AssigneeRole = string.IsNullOrWhiteSpace(request.AssigneeRole) ? null : request.AssigneeRole.Trim(),
            DepartmentId = request.DepartmentId,
            PatientId = request.PatientId,
            DueAt = request.DueAt ?? await settings.DueAtAsync(TaskTypes.Manual, facilityId, now, ct),
        };
        item.RecordCreated(currentUser.UserId, now);
        db.Add(item);
        TasksRealtime.ChangedAfterCommit(outbox, item);
        await db.SaveChangesAsync(ct);
        return item.Id;
    }

    /// <summary>Gives the task to a person or a role queue: supervisors only.</summary>
    public async Task<Result> AssignAsync(Guid id, AssignTaskRequest request, CancellationToken ct)
    {
        if (!await CanManageAsync(ct))
        {
            return Error.Forbidden("task.assign_forbidden", "Only a supervisor can assign tasks to others.");
        }

        return await ChangeAsync(id, Needs.Visible, async (item, now) =>
        {
            var valid = await ValidateAssigneeAsync(request.AssigneeUserId, request.AssigneeRole, request.DepartmentId, item.FacilityId, ct);
            if (valid.IsFailure)
            {
                return valid;
            }

            // Choosing a person clears the queue's claim; choosing a role alone puts the task back in that queue.
            var role = string.IsNullOrWhiteSpace(request.AssigneeRole) ? item.AssigneeRole : request.AssigneeRole;
            var who = request.AssigneeUserId is { } user
                ? await db.Set<User>().Where(u => u.Id == user).Select(u => u.DisplayName).FirstOrDefaultAsync(ct)
                : null;
            return item.Assign(request.AssigneeUserId, role, request.DepartmentId, currentUser.UserId, now,
                who is not null ? $"Assigned to {who}." : $"Moved to the {role} queue.");
        }, ct);
    }

    /// <summary>Takes an unassigned task from one's own role queue.</summary>
    public Task<Result> ClaimAsync(Guid id, CancellationToken ct) =>
        ChangeAsync(id, Needs.Work, (item, now) =>
        {
            if (item.AssigneeUserId is not null)
            {
                return Task.FromResult(Result.Failure(Error.Rule("task.assigned", "This task already has an owner.")));
            }

            return Task.FromResult(item.Assign(currentUser.UserId, item.AssigneeRole, null, currentUser.UserId, now, "Claimed from the queue."));
        }, ct);

    public Task<Result> StartAsync(Guid id, CancellationToken ct) =>
        ChangeAsync(id, Needs.Work, (item, now) => Task.FromResult(item.Start(currentUser.UserId, now)), ct);

    public Task<Result> BlockAsync(Guid id, string reason, CancellationToken ct) =>
        ChangeAsync(id, Needs.Work, (item, now) => Task.FromResult(item.Block(reason, currentUser.UserId, now)), ct);

    public Task<Result> CompleteAsync(Guid id, string? note, CancellationToken ct) =>
        ChangeAsync(id, Needs.Work, (item, now) => Task.FromResult(item.Complete(currentUser.UserId, now, note)), ct);

    public Task<Result> CancelAsync(Guid id, string reason, CancellationToken ct) =>
        ChangeAsync(id, Needs.Work, async (item, now) =>
            await CanCancelOrReopenAsync(item, ct) ? item.Cancel(reason, currentUser.UserId, now) : SystemOwned(), ct);

    public Task<Result> ReopenAsync(Guid id, ReopenTaskRequest request, CancellationToken ct) =>
        ChangeAsync(id, Needs.Work, async (item, now) =>
        {
            if (!await CanCancelOrReopenAsync(item, ct))
            {
                return SystemOwned();
            }

            if (request.DueAt is { } explicitDue && explicitDue < now.AddMinutes(-1))
            {
                return Error.Field("dueAt", "The due time cannot be in the past.");
            }

            var due = request.DueAt ?? await settings.DueAtAsync(item.TypeCode, item.FacilityId, now, ct);
            return item.Reopen(request.Reason, due, currentUser.UserId, now);
        }, ct);

    public async Task<Result<Guid>> CommentAsync(Guid id, string text, CancellationToken ct)
    {
        var reached = await ReachAsync(id, ct);
        if (reached.IsFailure)
        {
            return reached.Error!;
        }

        var comment = new WorkItemComment { WorkItemId = id, At = time.GetUtcNow(), ByUserId = currentUser.UserId, Text = text.Trim() };
        db.Add(comment);
        await db.SaveChangesAsync(ct);
        return comment.Id;
    }

    private enum Needs
    {
        /// <summary>The task is within the user's reach: theirs, their role's, or any for a supervisor.</summary>
        Visible,

        /// <summary>The user may act on it: a supervisor, the assignee, or a member of the queue of an unassigned task.</summary>
        Work,
    }

    private async Task<Result> ChangeAsync(Guid id, Needs needs, Func<WorkItem, DateTimeOffset, Task<Result>> change, CancellationToken ct)
    {
        var reached = await ReachAsync(id, ct);
        if (reached.IsFailure)
        {
            return reached.Error!;
        }

        var item = reached.Value;
        if (needs == Needs.Work && !await CanWorkAsync(item, ct))
        {
            return Error.Forbidden("task.not_yours", "This task is not yours or in your queue.");
        }

        var result = await change(item, time.GetUtcNow());
        if (result.IsFailure)
        {
            return result;
        }

        TasksRealtime.ChangedAfterCommit(outbox, item);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// The task an action is on, if the user may act on it at all: within their reach (not found otherwise, not even its
    /// existence) and, for a patient's task, with the patient's record open to them, as <see cref="TaskQueries.GetAsync"/>
    /// asks before showing the task.
    /// </summary>
    private async Task<Result<WorkItem>> ReachAsync(Guid id, CancellationToken ct)
    {
        var item = await db.Set<WorkItem>().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (item is null || !await CanSeeAsync(item, ct))
        {
            return Error.NotFound(nameof(WorkItem), id);
        }

        if (item.PatientId is { } patientId)
        {
            var access = await guard.EnsureCanOpenAsync(patientId, ct);
            if (access.IsFailure)
            {
                return access.Error!;
            }
        }

        return item;
    }

    /// <summary>Whether the user supervises tasks (<c>tasks.manage</c>).</summary>
    public async Task<bool> CanManageAsync(CancellationToken ct) =>
        currentUser.UserId is { } userId && await permissions.HasPermissionAsync(userId, TasksPermissions.Manage, ct);

    public bool InQueue(WorkItem item) =>
        item.AssigneeRole is { } role && currentUser.Roles.Contains(role, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the task is the user's, in a queue of theirs, or the user supervises.</summary>
    public async Task<bool> CanSeeAsync(WorkItem item, CancellationToken ct) =>
        (currentUser.UserId is { } me && item.AssigneeUserId == me) || InQueue(item) || await CanManageAsync(ct);

    /// <summary>Whether the user may work the task: holds <c>tasks.work</c> and is its assignee, a member of the queue it waits in unassigned, or a supervisor.</summary>
    public async Task<bool> CanWorkAsync(WorkItem item, CancellationToken ct) =>
        currentUser.UserId is { } me && await permissions.HasPermissionAsync(me, TasksPermissions.Work, ct)
        && (item.AssigneeUserId == me || (item.AssigneeUserId is null && InQueue(item)) || await CanManageAsync(ct));

    /// <summary>
    /// Whether the user may cancel or reopen the task: one who may work it and, for a task the system opened, only a
    /// supervisor. That one closes by itself when the work is recorded; cancelling it takes the step out of the visit's
    /// end-to-end record and stops its escalation, which is a supervisor's decision.
    /// </summary>
    public async Task<bool> CanCancelOrReopenAsync(WorkItem item, CancellationToken ct) =>
        await CanWorkAsync(item, ct) && (item.Origin == WorkItemOrigin.Manual || await CanManageAsync(ct));

    private static Result SystemOwned() => Error.Forbidden(
        "task.system_owned", "This task closes by itself when the work is recorded; only a supervisor can cancel or reopen it.");

    private async Task<Result> ValidateAssigneeAsync(Guid? userId, string? role, Guid? departmentId, Guid facilityId, CancellationToken ct)
    {
        if (userId is { } id
            && !await db.Set<User>().AnyAsync(u => u.Id == id && u.IsActive && u.Type == UserType.Staff
                                                   && (u.AllFacilities || u.Facilities.Any(f => f.FacilityId == facilityId)), ct))
        {
            return Error.Field("assigneeUserId", "Choose an active member of staff of this facility.");
        }

        if (!string.IsNullOrWhiteSpace(role) && !await db.Set<Role>().AnyAsync(r => r.Name == role && r.IsActive, ct))
        {
            return Error.Field("assigneeRole", "Choose a role that is in use.");
        }

        if (departmentId is { } department && !await db.Set<Department>().AnyAsync(d => d.Id == department, ct))
        {
            return Error.Field("departmentId", "Choose a department of this facility.");
        }

        return Result.Success();
    }
}
