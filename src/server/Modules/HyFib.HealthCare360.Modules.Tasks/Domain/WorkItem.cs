namespace HyFib.HealthCare360.Modules.Tasks.Domain;

public enum WorkItemStatus
{
    Open = 0,
    InProgress,
    Blocked,
    Done,
    Cancelled,
}

public enum WorkItemPriority
{
    Normal = 0,
    High,
    Urgent,
    Low,
}

/// <summary>Whether staff made the task or an event of another module opened it.</summary>
public enum WorkItemOrigin
{
    Manual = 0,
    System,
}

/// <summary>What a history line records.</summary>
public enum WorkItemAction
{
    Created = 0,
    Assigned,
    Started,
    Blocked,
    Resumed,
    Completed,
    Cancelled,
    Reopened,
    Escalated,
}

/// <summary>One line of a task's history: who changed it, when, and what.</summary>
public sealed class WorkItemHistory : Entity
{
    public Guid WorkItemId { get; set; }
    public WorkItemAction Action { get; set; }
    public DateTimeOffset At { get; set; }

    /// <summary>The user who made the change; null when the system did (an event, the escalation job).</summary>
    public Guid? ByUserId { get; set; }

    public WorkItemStatus Status { get; set; }
    public string? Detail { get; set; }
}

/// <summary>A note on a task.</summary>
public sealed class WorkItemComment : Entity
{
    public Guid WorkItemId { get; set; }
    public DateTimeOffset At { get; set; }
    public Guid? ByUserId { get; set; }
    public string Text { get; set; } = string.Empty;
}

/// <summary>
/// A piece of work somebody must do (task assignment and tracking, TSK-01..): opened by staff or by an event of another
/// module, owned by a person or by the queue of a role, timed against its SLA and escalated when it runs late.
/// Every change adds a history line. Automatic tasks carry the (type, source reference) they were opened for, which is
/// unique, so a replayed event opens nothing twice.
/// </summary>
public sealed class WorkItem : AuditableEntity, IFacilityScoped
{
    public const int TitleMaxLength = 200;
    public const int DescriptionMaxLength = 2000;
    public const int ReasonMaxLength = 500;

    public Guid FacilityId { get; set; }
    public string TypeCode { get; set; } = TaskTypes.Manual;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public WorkItemPriority Priority { get; set; }
    public WorkItemStatus Status { get; set; }
    public WorkItemOrigin Origin { get; set; }

    /// <summary>The person who owns it now; null while it waits in its role's queue.</summary>
    public Guid? AssigneeUserId { get; set; }

    /// <summary>The role whose queue it is in (a role name), so everyone holding the role may pick it up.</summary>
    public string? AssigneeRole { get; set; }

    public Guid? DepartmentId { get; set; }
    public Guid? PatientId { get; set; }

    /// <summary>The module and the record that caused the task ("patients.visit", the visit id).</summary>
    public string? SourceModule { get; set; }

    public string? SourceReference { get; set; }

    /// <summary>When the task became work to do: the start of its wait.</summary>
    public DateTimeOffset OpenedAt { get; set; }

    public DateTimeOffset? DueAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? BlockedReason { get; set; }
    public string? CancelReason { get; set; }

    /// <summary>0 not escalated, 1 the assignee or queue and the supervisors were told, 2 the administrator too.</summary>
    public int EscalationLevel { get; set; }

    public DateTimeOffset? EscalatedAt { get; set; }

    public List<WorkItemHistory> History { get; set; } = [];

    public bool IsOpen => Status is WorkItemStatus.Open or WorkItemStatus.InProgress or WorkItemStatus.Blocked;

    public bool IsOverdue(DateTimeOffset now) => IsOpen && DueAt is { } due && due < now;

    /// <summary>Records the opening of the task (call once, after the fields are set).</summary>
    public void RecordCreated(Guid? by, DateTimeOffset now, string? detail = null)
    {
        Status = WorkItemStatus.Open;
        OpenedAt = now;
        AddHistory(WorkItemAction.Created, by, now, detail);
    }

    public Result Assign(Guid? userId, string? role, Guid? departmentId, Guid? by, DateTimeOffset now, string? detail = null)
    {
        if (!IsOpen)
        {
            return Closed();
        }

        if (userId is null && string.IsNullOrWhiteSpace(role))
        {
            return Error.Field("assignee", "Choose a person or a role queue.");
        }

        AssigneeUserId = userId;
        AssigneeRole = string.IsNullOrWhiteSpace(role) ? AssigneeRole : role.Trim();
        DepartmentId = departmentId ?? DepartmentId;
        AddHistory(WorkItemAction.Assigned, by, now, detail);
        return Result.Success();
    }

    /// <summary>The person starts the work; a blocked task is resumed. The starter becomes the assignee when nobody owned it.</summary>
    public Result Start(Guid? by, DateTimeOffset now)
    {
        switch (Status)
        {
            case WorkItemStatus.Open:
                StartedAt ??= now;
                Status = WorkItemStatus.InProgress;
                AssigneeUserId ??= by;
                AddHistory(WorkItemAction.Started, by, now);
                return Result.Success();
            case WorkItemStatus.Blocked:
                Status = WorkItemStatus.InProgress;
                BlockedReason = null;
                AddHistory(WorkItemAction.Resumed, by, now);
                return Result.Success();
            case WorkItemStatus.InProgress:
                return Error.Rule("task.already_started", "This task is already in progress.");
            default:
                return Closed();
        }
    }

    public Result Block(string reason, Guid? by, DateTimeOffset now)
    {
        if (Status is not (WorkItemStatus.Open or WorkItemStatus.InProgress))
        {
            return Status == WorkItemStatus.Blocked ? Error.Rule("task.already_blocked", "This task is already blocked.") : Closed();
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Error.Field("reason", "Say what the task is waiting for.");
        }

        Status = WorkItemStatus.Blocked;
        BlockedReason = reason.Trim();
        AddHistory(WorkItemAction.Blocked, by, now, BlockedReason);
        return Result.Success();
    }

    public Result Complete(Guid? by, DateTimeOffset now, string? note = null)
    {
        if (Status == WorkItemStatus.Blocked)
        {
            return Error.Rule("task.blocked", "Resume the blocked task before completing it.");
        }

        if (Status is not (WorkItemStatus.Open or WorkItemStatus.InProgress))
        {
            return Closed();
        }

        Status = WorkItemStatus.Done;
        CompletedAt = now;
        BlockedReason = null;
        AddHistory(WorkItemAction.Completed, by, now, note);
        return Result.Success();
    }

    public Result Cancel(string reason, Guid? by, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            return Closed();
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Error.Field("reason", "Say why the task is cancelled.");
        }

        Status = WorkItemStatus.Cancelled;
        CancelReason = reason.Trim();
        CompletedAt = now;
        BlockedReason = null;
        AddHistory(WorkItemAction.Cancelled, by, now, CancelReason);
        return Result.Success();
    }

    /// <summary>Opens a finished or cancelled task again, with a new due time; the wait starts afresh and the escalation is cleared.</summary>
    public Result Reopen(string reason, DateTimeOffset? newDueAt, Guid? by, DateTimeOffset now)
    {
        if (IsOpen)
        {
            return Error.Rule("task.not_closed", "Only a completed or cancelled task can be reopened.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Error.Field("reason", "Say why the task is reopened.");
        }

        Status = WorkItemStatus.Open;
        CompletedAt = null;
        CancelReason = null;
        StartedAt = null;
        OpenedAt = now;
        DueAt = newDueAt;
        EscalationLevel = 0;
        EscalatedAt = null;
        AddHistory(WorkItemAction.Reopened, by, now, reason.Trim());
        return Result.Success();
    }

    /// <summary>Raises the escalation to <paramref name="level"/>; never lowers it, so a repeated run changes nothing.</summary>
    public bool Escalate(int level, DateTimeOffset now)
    {
        if (!IsOpen || level <= EscalationLevel)
        {
            return false;
        }

        EscalationLevel = level;
        EscalatedAt = now;
        AddHistory(WorkItemAction.Escalated, null, now, $"Escalated to level {level}.");
        return true;
    }

    /// <summary>Minutes the task waited before work began (or, for a task closed by an event, until it closed).</summary>
    public double? WaitMinutes => (StartedAt ?? CompletedAt) is { } until ? Math.Max(0, (until - OpenedAt).TotalMinutes) : null;

    /// <summary>Minutes from the task opening to its completion.</summary>
    public double? TurnaroundMinutes => Status == WorkItemStatus.Done && CompletedAt is { } done ? Math.Max(0, (done - OpenedAt).TotalMinutes) : null;

    private void AddHistory(WorkItemAction action, Guid? by, DateTimeOffset now, string? detail = null) =>
        History.Add(new WorkItemHistory
        {
            WorkItemId = Id,
            Action = action,
            At = now,
            ByUserId = by,
            Status = Status,
            Detail = string.IsNullOrWhiteSpace(detail) ? null : detail.Trim(),
        });

    private static Error Closed() => Error.Rule("task.closed", "This task is already closed.");
}
