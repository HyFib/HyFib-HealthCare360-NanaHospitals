using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Realtime;

namespace HyFib.HealthCare360.Modules.Tasks.Services;

/// <summary>Outbox payload: a task changed (ids, status and who it is for; never the patient).</summary>
public sealed record TaskChanged(Guid FacilityId, Guid TaskId, string Status, Guid? AssigneeUserId, string? AssigneeRole);

/// <summary>Who may follow a facility's tasks topic (checked by <see cref="RealtimeTopicAuthorizer"/>).</summary>
internal static class TasksRealtimeTopics
{
    public const string Prefix = "tasks";

    public static string Facility(Guid facilityId) => $"{Prefix}:{facilityId:D}";

    public static void Register(IServiceCollection services) =>
        services.AddRealtimeTopic(new RealtimeTopicPolicy(Prefix, RealtimeTopicScope.Facility, [TasksPermissions.Read]));
}

/// <summary>
/// Real-time refresh of task screens (TSK-07). A change is queued in the unit of work that made it and pushed once that
/// commits, to the assignee's own topic and to the facility's tasks topic, where screens of a role's queue pick out the
/// changes that name their role. Clients refetch with their own permissions.
/// </summary>
public static class TasksRealtime
{
    public const string ChangedEvent = "tasks.changed";
    public const string ChangedOutboxType = "tasks.changed";

    public static void ChangedAfterCommit(IOutbox outbox, WorkItem item) =>
        outbox.Enqueue(ChangedOutboxType, new TaskChanged(item.FacilityId, item.Id, item.Status.ToString(), item.AssigneeUserId, item.AssigneeRole),
            item.FacilityId, expiresIn: TimeSpan.FromMinutes(10));
}

/// <summary>Publishes the task changes queued in a unit of work once it has committed.</summary>
internal sealed class TaskChangedHandler(IRealtimePublisher realtime) : IOutboxHandler
{
    public string Type => TasksRealtime.ChangedOutboxType;

    public OutboxLane Lane => OutboxLane.Local;

    public async Task HandleAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var change = message.Read<TaskChanged>();
        var payload = new { taskId = change.TaskId, status = change.Status, assigneeUserId = change.AssigneeUserId, role = change.AssigneeRole };
        if (change.AssigneeUserId is { } userId)
        {
            await realtime.ToUserAsync(userId, TasksRealtime.ChangedEvent, payload, cancellationToken);
        }

        await realtime.PublishAsync(TasksRealtimeTopics.Facility(change.FacilityId), TasksRealtime.ChangedEvent, payload, cancellationToken);
    }
}
