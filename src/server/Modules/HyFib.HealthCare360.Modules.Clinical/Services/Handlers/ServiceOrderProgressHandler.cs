using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Clinical.Services.Handlers;

/// <summary>
/// A department that gives an order line's work over time reports how far it has got (the dialysis unit, as it gives the
/// sessions ordered; physiotherapy, from the first session given to the referral completed; the blood bank, from the first
/// unit issued to the last of those requested): the line goes In progress when the work begins and Completed when the last of
/// it is given. A line cancelled meanwhile stays cancelled, and a report that comes late, or twice, changes nothing. A line
/// moved is pushed to the EMRs open on the patient once the department's transaction commits
/// (<see cref="ClinicalOrderRealtime"/>).
/// </summary>
internal sealed class ServiceOrderProgressHandler(HospitalDbContext db, IOutbox outbox) :
    IDomainEventHandler<ServiceOrderStarted>,
    IDomainEventHandler<ServiceOrderCompleted>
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

    /// <summary>The order of the line, at whichever of the hospital's facilities it was placed.</summary>
    private Task<ClinicalOrder?> OrderAsync(Guid itemId, CancellationToken ct) =>
        db.Set<ClinicalOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Items.Any(i => i.Id == itemId), ct);
}
