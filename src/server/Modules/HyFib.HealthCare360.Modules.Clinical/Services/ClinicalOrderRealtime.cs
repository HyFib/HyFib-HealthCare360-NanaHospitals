using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Realtime;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>Outbox payload: lines of an order changed in a transaction other than the order endpoints' own (ids only).</summary>
public sealed record ClinicalOrderChanged(Guid FacilityId, Guid OrderId, Guid PatientId);

/// <summary>Outbox payload: an order placed in a transaction other than the order endpoints' own (ids only).</summary>
public sealed record ClinicalOrderPlaced(Guid FacilityId, Guid OrderId, Guid PatientId);

/// <summary>
/// Real-time refresh of the order lists open in the EMR, on the facility's topic (ids only: screens refetch with their own
/// permissions). The order endpoints publish after their own commit. A department that moves a line does so inside its own
/// transaction, in one of Clinical's event handlers; Diagnostics withdraws lines inside the transaction of a visit or stay
/// closing (<see cref="ClinicalOrderService.WithdrawLinesAsync"/>); and the health check-up desk orders a check-up's tests
/// with its booking and cancels them with it, in the booking's transaction or the visit's (<see cref="HealthCheckupService"/>).
/// Each of these is queued in the same unit of work and pushed once it commits: a screen never refetches the line before the
/// change is there to read, and a change rolled back is never told. Not <see cref="HospitalDbContext.AfterCommit"/>: the
/// handlers run inside SaveChanges, where, with no transaction begun by the caller, it would push at once, before the save
/// commits. A booking's are queued too, rather than sent once it commits as the order endpoints send theirs: a company's
/// batch would otherwise wait, after its commit, on up to 500 pushes to the facility's screens before it answered.
/// </summary>
public static class ClinicalOrderRealtime
{
    public const string PlacedEvent = "clinical.order.placed";
    public const string ChangedEvent = "clinical.order.changed";
    public const string PlacedOutboxType = "clinical.order.placed";
    public const string ChangedOutboxType = "clinical.order.changed";

    /// <summary>
    /// Queues the push of <paramref name="order"/>, placed in the caller's unit of work, sent after it commits: a health
    /// check-up's tests, ordered with the booking. An order is placed once, so it is queued once.
    /// </summary>
    public static void PlacedAfterCommit(IOutbox outbox, ClinicalOrder order) =>
        outbox.Enqueue(PlacedOutboxType, new ClinicalOrderPlaced(order.FacilityId, order.Id, order.PatientId), order.FacilityId,
            expiresIn: TimeSpan.FromMinutes(10));

    /// <summary>
    /// Queues the push of <paramref name="order"/>'s change in the caller's unit of work (sent after it commits), once per
    /// order however many of its lines the save moves: the tests of a lab report released together are announced one by
    /// one in the same save. A push already saved, by an earlier save of the same work, does not stand for this one.
    /// </summary>
    public static void ChangedAfterCommit(HospitalDbContext db, IOutbox outbox, ClinicalOrder order)
    {
        var queued = db.ChangeTracker.Entries<OutboxMessage>().Any(m => m.State == EntityState.Added
                                                                        && m.Entity.Type == ChangedOutboxType
                                                                        && m.Entity.Read<ClinicalOrderChanged>().OrderId == order.Id);
        if (!queued)
        {
            outbox.Enqueue(ChangedOutboxType, new ClinicalOrderChanged(order.FacilityId, order.Id, order.PatientId), order.FacilityId,
                expiresIn: TimeSpan.FromMinutes(10));
        }
    }
}

/// <summary>Publishes the orders placed in a unit of work once it has committed, as the order endpoints publish theirs.</summary>
internal sealed class ClinicalOrderPlacedHandler(IRealtimePublisher realtime) : IOutboxHandler
{
    public string Type => ClinicalOrderRealtime.PlacedOutboxType;

    public OutboxLane Lane => OutboxLane.Local;

    public Task HandleAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var placed = message.Read<ClinicalOrderPlaced>();
        return realtime.ToFacilityAsync(placed.FacilityId, ClinicalOrderRealtime.PlacedEvent,
            new { id = placed.OrderId, patientId = placed.PatientId }, cancellationToken);
    }
}

/// <summary>Publishes the order changes queued in a unit of work once it has committed, as the order endpoints publish theirs.</summary>
internal sealed class ClinicalOrderChangedHandler(IRealtimePublisher realtime) : IOutboxHandler
{
    public string Type => ClinicalOrderRealtime.ChangedOutboxType;

    public OutboxLane Lane => OutboxLane.Local;

    public Task HandleAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var change = message.Read<ClinicalOrderChanged>();
        return realtime.ToFacilityAsync(change.FacilityId, ClinicalOrderRealtime.ChangedEvent,
            new { id = change.OrderId, patientId = change.PatientId }, cancellationToken);
    }
}
