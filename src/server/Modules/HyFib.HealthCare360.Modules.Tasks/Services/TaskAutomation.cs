using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Tasks.Services;

/// <summary>What an event of another module asks the task list to open.</summary>
internal sealed record AutomaticTask(
    Guid FacilityId,
    string TypeCode,
    string SourceModule,
    string SourceReference,
    Guid? PatientId,
    Guid? DepartmentId,
    Guid? AssigneeUserId = null,
    string? AssigneeRole = null,
    string? Description = null);

/// <summary>
/// How the event handlers open, close and cancel tasks (TSK-03). Everything happens in the unit of work of the event, so
/// a task and the record that caused it commit together. A task is identified by its kind and the source record, so an
/// event delivered twice opens nothing twice and closes nothing twice.
/// </summary>
internal sealed class TaskAutomation(HospitalDbContext db, TaskSettings settings, ICurrentUser user, IOutbox outbox, TimeProvider time)
{
    /// <summary>Opens the task unless one of this kind already exists for the record (open or closed); returns it when opened.</summary>
    public async Task<WorkItem?> OpenOnceAsync(AutomaticTask request, CancellationToken ct)
    {
        if (await FindAsync(request.TypeCode, request.SourceReference, ct) is not null)
        {
            return null;
        }

        var now = time.GetUtcNow();
        var item = new WorkItem
        {
            FacilityId = request.FacilityId,
            TypeCode = request.TypeCode,
            Title = TaskTypes.TitleOf(request.TypeCode),
            Description = request.Description,
            Priority = WorkItemPriority.Normal,
            Origin = WorkItemOrigin.System,
            AssigneeUserId = request.AssigneeUserId,
            AssigneeRole = request.AssigneeRole ?? await settings.QueueRoleAsync(request.TypeCode, request.FacilityId, ct),
            DepartmentId = request.DepartmentId,
            PatientId = request.PatientId,
            SourceModule = request.SourceModule,
            SourceReference = request.SourceReference,
            DueAt = await settings.DueAtAsync(request.TypeCode, request.FacilityId, now, ct),
        };
        item.RecordCreated(user.UserId, now, $"Opened by {request.SourceModule}.");
        db.Add(item);
        TasksRealtime.ChangedAfterCommit(outbox, item);
        return item;
    }

    /// <summary>
    /// Opens the task, or reopens the one of this kind for the record that closed before <paramref name="since"/>: the
    /// record's step began again, as a discharge initiated again after it was revoked. A reopened task gets a new due time
    /// and its escalation is cleared. A task still open, or closed at or after <paramref name="since"/>, is left as it is,
    /// so a late copy of the event changes nothing. Returns the task when it was opened or reopened.
    /// </summary>
    public async Task<WorkItem?> OpenOrReopenAsync(AutomaticTask request, DateTimeOffset since, string reason, CancellationToken ct)
    {
        if (await FindAsync(request.TypeCode, request.SourceReference, ct) is not { } existing)
        {
            return await OpenOnceAsync(request, ct);
        }

        if (existing.IsOpen || existing.CompletedAt is not { } closedAt || closedAt >= since)
        {
            return null;
        }

        var now = time.GetUtcNow();
        var due = await settings.DueAtAsync(existing.TypeCode, existing.FacilityId, now, ct);
        if (existing.Reopen(reason, due, user.UserId, now).IsFailure)
        {
            return null;
        }

        TasksRealtime.ChangedAfterCommit(outbox, existing);
        return existing;
    }

    /// <summary>Completes the open task of this kind for the record, if there is one.</summary>
    public async Task<bool> CompleteAsync(string typeCode, string sourceReference, string note, CancellationToken ct)
    {
        var item = await FindAsync(typeCode, sourceReference, ct);
        if (item is null || !item.IsOpen)
        {
            return false;
        }

        // A task someone blocked is resumed by the event that shows the work was done after all.
        if (item.Status == WorkItemStatus.Blocked)
        {
            item.Start(user.UserId, time.GetUtcNow());
        }

        if (item.Complete(user.UserId, time.GetUtcNow(), note).IsFailure)
        {
            return false;
        }

        TasksRealtime.ChangedAfterCommit(outbox, item);
        return true;
    }

    /// <summary>Cancels the open task of this kind for the record, if there is one (a step of the journey let go by an override).</summary>
    public async Task<bool> CancelAsync(string typeCode, string sourceReference, string reason, CancellationToken ct)
    {
        var item = await FindAsync(typeCode, sourceReference, ct);
        if (item is null || !item.IsOpen || item.Cancel(reason, user.UserId, time.GetUtcNow()).IsFailure)
        {
            return false;
        }

        TasksRealtime.ChangedAfterCommit(outbox, item);
        return true;
    }

    /// <summary>Cancels every open task opened for the record (a cancelled visit, a revoked discharge).</summary>
    public async Task<int> CancelOpenAsync(string sourceModule, string sourceReference, string reason, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var open = await db.Set<WorkItem>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(t => t.SourceModule == sourceModule && t.SourceReference == sourceReference
                        && (t.Status == WorkItemStatus.Open || t.Status == WorkItemStatus.InProgress || t.Status == WorkItemStatus.Blocked))
            .ToListAsync(ct);
        var cancelled = 0;
        foreach (var item in open.Concat(db.Set<WorkItem>().Local.Where(t => t.SourceModule == sourceModule && t.SourceReference == sourceReference && t.IsOpen)).Distinct())
        {
            if (item.Cancel(reason, user.UserId, now).IsSuccess)
            {
                TasksRealtime.ChangedAfterCommit(outbox, item);
                cancelled++;
            }
        }

        return cancelled;
    }

    /// <summary>The task of this kind for the record, tracked, whether it is open or closed; null when none was opened.</summary>
    public async Task<WorkItem?> FindAsync(string typeCode, string sourceReference, CancellationToken ct) =>
        db.Set<WorkItem>().Local.FirstOrDefault(t => t.TypeCode == typeCode && t.SourceReference == sourceReference)
        ?? await db.Set<WorkItem>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .FirstOrDefaultAsync(t => t.TypeCode == typeCode && t.SourceReference == sourceReference, ct);
}
