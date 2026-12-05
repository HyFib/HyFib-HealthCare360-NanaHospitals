using HyFib.HealthCare360.Modules.Tasks.Domain;

namespace HyFib.HealthCare360.Modules.Tasks.Features.Tasks;

public sealed record TaskListItem(
    Guid Id,
    string TypeCode,
    string Title,
    WorkItemPriority Priority,
    WorkItemStatus Status,
    Guid? AssigneeUserId,
    string? AssigneeName,
    string? AssigneeRole,
    Guid? DepartmentId,
    Guid? PatientId,
    string? Uhid,
    string? PatientName,
    string? SourceModule,
    string? SourceReference,
    DateTimeOffset OpenedAt,
    DateTimeOffset? DueAt,
    bool IsOverdue,
    int EscalationLevel);

public sealed record TaskHistoryItem(WorkItemAction Action, DateTimeOffset At, Guid? ByUserId, string? ByName, WorkItemStatus Status, string? Detail);

public sealed record TaskCommentItem(Guid Id, DateTimeOffset At, Guid? ByUserId, string? ByName, string Text);

public sealed record TaskDetail(
    TaskListItem Task,
    string? Description,
    string? BlockedReason,
    string? CancelReason,
    WorkItemOrigin Origin,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    double? WaitMinutes,
    double? TurnaroundMinutes,
    bool CanWork,
    bool CanManage,
    bool CanCancel,
    bool CanReopen,
    IReadOnlyList<TaskHistoryItem> History,
    IReadOnlyList<TaskCommentItem> Comments,
    uint Version);

/// <summary>The counts behind the badge on the Tasks menu.</summary>
public sealed record TaskSummary(int MineOpen, int MineOverdue, int QueueOpen);

public sealed record TaskTypeItem(string Code, string Title, string? DefaultRole, int SlaMinutes);

public sealed record JourneyStep(
    Guid Id,
    string TypeCode,
    string Title,
    WorkItemStatus Status,
    string? AssigneeRole,
    string? AssigneeName,
    DateTimeOffset OpenedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? DueAt,
    double? WaitMinutes,
    double? TurnaroundMinutes,
    bool Late);

/// <summary>Every task of one source record (a visit), in order, with the wait and turnaround of each step.</summary>
public sealed record SourceJourney(
    string SourceModule,
    string SourceReference,
    Guid? PatientId,
    string? Uhid,
    string? PatientName,
    DateTimeOffset? FirstOpenedAt,
    DateTimeOffset? LastCompletedAt,
    double? TotalMinutes,
    IReadOnlyList<JourneyStep> Steps);

public sealed record TatRow(string TypeCode, string Title, int Count, double AverageMinutes, double MedianMinutes, double P90Minutes, double AverageWaitMinutes, int Late);

public sealed record TatSummary(DateOnly From, DateOnly To, IReadOnlyList<TatRow> Types);

public sealed record CreateTaskRequest(
    string Title,
    string? Description,
    WorkItemPriority Priority,
    Guid? AssigneeUserId,
    string? AssigneeRole,
    Guid? DepartmentId,
    Guid? PatientId,
    DateTimeOffset? DueAt);

public sealed record AssignTaskRequest(Guid? AssigneeUserId, string? AssigneeRole, Guid? DepartmentId);

public sealed record BlockTaskRequest(string Reason);

public sealed record CompleteTaskRequest(string? Note);

public sealed record CancelTaskRequest(string Reason);

public sealed record ReopenTaskRequest(string Reason, DateTimeOffset? DueAt);

public sealed record CommentTaskRequest(string Text);

public sealed class CreateTaskRequestValidator : AbstractValidator<CreateTaskRequest>
{
    public CreateTaskRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().SafeText(WorkItem.TitleMaxLength);
        RuleFor(x => x.Description).SafeText(WorkItem.DescriptionMaxLength);
        RuleFor(x => x.Priority).IsInEnum();
        RuleFor(x => x.AssigneeRole).SafeText(64);
    }
}

public sealed class AssignTaskRequestValidator : AbstractValidator<AssignTaskRequest>
{
    public AssignTaskRequestValidator()
    {
        RuleFor(x => x.AssigneeRole).SafeText(64);
        RuleFor(x => x).Must(x => x.AssigneeUserId is not null || !string.IsNullOrWhiteSpace(x.AssigneeRole))
            .WithName("assignee").WithMessage("Choose a person or a role queue.");
    }
}

public sealed class BlockTaskRequestValidator : AbstractValidator<BlockTaskRequest>
{
    public BlockTaskRequestValidator() => RuleFor(x => x.Reason).NotEmpty().SafeText(WorkItem.ReasonMaxLength);
}

public sealed class CompleteTaskRequestValidator : AbstractValidator<CompleteTaskRequest>
{
    public CompleteTaskRequestValidator() => RuleFor(x => x.Note).SafeText(WorkItem.ReasonMaxLength);
}

public sealed class CancelTaskRequestValidator : AbstractValidator<CancelTaskRequest>
{
    public CancelTaskRequestValidator() => RuleFor(x => x.Reason).NotEmpty().SafeText(WorkItem.ReasonMaxLength);
}

public sealed class ReopenTaskRequestValidator : AbstractValidator<ReopenTaskRequest>
{
    public ReopenTaskRequestValidator() => RuleFor(x => x.Reason).NotEmpty().SafeText(WorkItem.ReasonMaxLength);
}

public sealed class CommentTaskRequestValidator : AbstractValidator<CommentTaskRequest>
{
    public CommentTaskRequestValidator() => RuleFor(x => x.Text).NotEmpty().SafeText(WorkItem.DescriptionMaxLength);
}
