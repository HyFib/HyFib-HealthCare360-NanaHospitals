using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Clinical.Services.Handlers;

/// <summary>
/// A department that gives an order line's work over time reports how far it has got (the dialysis unit, as it gives the
/// sessions ordered; physiotherapy, from the first session given to the referral completed; the blood bank, from the first
/// unit issued to the last of those requested): the line goes In progress when the work begins and Completed when the last of
/// it is given. A department that ends the work before any is given (a referral, a blood request or a surgery cancelled; a
/// laboratory test or an imaging or cardiology study cancelled before its result) has the line cancelled, with its reason. A line
/// closed meanwhile stays as it is, and a report that comes late, or twice, changes nothing.
/// </summary>
internal sealed class ServiceOrderProgressHandler(HospitalDbContext db, TimeProvider time) :
    IDomainEventHandler<ServiceOrderStarted>,
    IDomainEventHandler<ServiceOrderCompleted>,
    IDomainEventHandler<ServiceOrderWithdrawn>
{
    public async Task HandleAsync(ServiceOrderStarted domainEvent, CancellationToken cancellationToken)
    {
        var order = await OrderAsync(domainEvent.OrderItemId, cancellationToken);
        if (order?.Items.FirstOrDefault(i => i.Id == domainEvent.OrderItemId) is { Status: OrderItemStatus.Ordered })
        {
            order.UpdateItemStatus(domainEvent.OrderItemId, OrderItemStatus.InProgress, domainEvent.StartedAt);
        }
    }

    public async Task HandleAsync(ServiceOrderCompleted domainEvent, CancellationToken cancellationToken)
    {
        var order = await OrderAsync(domainEvent.OrderItemId, cancellationToken);
        if (order?.Items.FirstOrDefault(i => i.Id == domainEvent.OrderItemId) is { IsOpen: true })
        {
            order.UpdateItemStatus(domainEvent.OrderItemId, OrderItemStatus.Completed, domainEvent.CompletedAt, domainEvent.Reference);
        }
    }

    public async Task HandleAsync(ServiceOrderWithdrawn domainEvent, CancellationToken cancellationToken)
    {
        var order = await OrderAsync(domainEvent.OrderItemId, cancellationToken);
        if (order?.Items.FirstOrDefault(i => i.Id == domainEvent.OrderItemId) is { IsOpen: true })
        {
            // A department's reason may be longer than the one a line keeps.
            var reason = domainEvent.Reason;
            order.WithdrawItem(domainEvent.OrderItemId,
                reason.Length <= ClinicalOrderService.MaxCancelReason ? reason : reason[..ClinicalOrderService.MaxCancelReason], time.GetUtcNow());
        }
    }

    /// <summary>The order of the line, at whichever of the hospital's facilities it was placed.</summary>
    private Task<ClinicalOrder?> OrderAsync(Guid itemId, CancellationToken ct) =>
        db.Set<ClinicalOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Items.Any(i => i.Id == itemId), ct);
}
