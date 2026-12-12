using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Clinical.Services.Handlers;

/// <summary>
/// A department that gives an order line's work over time reports how far it has got (the dialysis unit, as it gives the
/// sessions ordered; physiotherapy, from the first session given to the referral completed; the blood bank, from the first
/// unit issued to the last of those requested): the line goes In progress when the work begins and Completed when the last of
/// it is given. A department that ends the work before any is given (a referral, a blood request or a surgery cancelled; a
/// laboratory test or an imaging or cardiology study cancelled before its result) has the line cancelled, with its reason. A line
/// closed meanwhile stays as it is, and a report that comes late, or twice, changes nothing. A line moved is pushed to the EMRs
/// open on the patient once the department's transaction commits (<see cref="ClinicalOrderRealtime"/>).
/// </summary>
internal sealed class ServiceOrderProgressHandler(HospitalDbContext db, IOutbox outbox, TimeProvider time) :
    IDomainEventHandler<ServiceOrderStarted>,
    IDomainEventHandler<ServiceOrderCompleted>,
    IDomainEventHandler<ServiceOrderWithdrawn>
{
    public async Task HandleAsync(ServiceOrderStarted domainEvent, CancellationToken cancellationToken)
    {
        var order = await OrderAsync(domainEvent.OrderItemId, cancellationToken);
        if (order?.Items.FirstOrDefault(i => i.Id == domainEvent.OrderItemId) is { Status: OrderItemStatus.Ordered }
            && order.UpdateItemStatus(domainEvent.OrderItemId, OrderItemStatus.InProgress, domainEvent.StartedAt).IsSuccess)
        {
            ClinicalOrderRealtime.ChangedAfterCommit(db, outbox, order);
        }
    }

    public async Task HandleAsync(ServiceOrderCompleted domainEvent, CancellationToken cancellationToken)
    {
        var order = await OrderAsync(domainEvent.OrderItemId, cancellationToken);
        if (order?.Items.FirstOrDefault(i => i.Id == domainEvent.OrderItemId) is { IsOpen: true }
            && order.UpdateItemStatus(domainEvent.OrderItemId, OrderItemStatus.Completed, domainEvent.CompletedAt, domainEvent.Reference).IsSuccess)
        {
            ClinicalOrderRealtime.ChangedAfterCommit(db, outbox, order);
        }
    }

    public async Task HandleAsync(ServiceOrderWithdrawn domainEvent, CancellationToken cancellationToken)
    {
        // A department's reason may be longer than the one a line keeps.
        var reason = domainEvent.Reason;
        var kept = reason.Length <= ClinicalOrderService.MaxCancelReason ? reason : reason[..ClinicalOrderService.MaxCancelReason];
        var order = await OrderAsync(domainEvent.OrderItemId, cancellationToken);
        if (order?.Items.FirstOrDefault(i => i.Id == domainEvent.OrderItemId) is { IsOpen: true }
            && order.WithdrawItem(domainEvent.OrderItemId, kept, time.GetUtcNow()).IsSuccess)
        {
            ClinicalOrderRealtime.ChangedAfterCommit(db, outbox, order);
        }
    }

    /// <summary>The order of the line, at whichever of the hospital's facilities it was placed.</summary>
    private Task<ClinicalOrder?> OrderAsync(Guid itemId, CancellationToken ct) =>
        db.Set<ClinicalOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Items.Any(i => i.Id == itemId), ct);
}
