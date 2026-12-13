using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>
/// Turns EMR dialysis orders into requests on the dialysis board (<see cref="DialysisOrder"/>) inside the ordering
/// transaction, so an order can never exist without its work item. Idempotent on the order line id. Cancelling the line
/// cancels the request and the sessions booked for it that have not started; a session running or given stands, with its charge.
/// </summary>
internal sealed class DialysisOrderHandler(HospitalDbContext db, TimeProvider time) :
    IDomainEventHandler<ServiceOrderPlaced>,
    IDomainEventHandler<ServiceOrderCancelled>
{
    public async Task HandleAsync(ServiceOrderPlaced domainEvent, CancellationToken cancellationToken)
    {
        // A new dialyzer is charged by the unit at its first use, not ordered (the EMR refuses it): there is nothing to book.
        if (domainEvent.Category != ServiceCategory.Dialysis
            || domainEvent.ServiceCode == DialysisServiceCodes.Dialyzer
            || await db.Set<DialysisOrder>().IgnoreQueryFilters().AnyAsync(o => o.OrderItemId == domainEvent.OrderItemId, cancellationToken))
        {
            return;
        }

        db.Add(NewOrder(domainEvent));
    }

    /// <summary>The order quantity is the number of sessions the doctor ordered.</summary>
    internal static DialysisOrder NewOrder(ServiceOrderPlaced domainEvent) => new()
    {
        FacilityId = domainEvent.FacilityId,
        PatientId = domainEvent.PatientId,
        VisitId = domainEvent.VisitId,
        AdmissionId = domainEvent.AdmissionId,
        OrderItemId = domainEvent.OrderItemId,
        OrderNumber = domainEvent.OrderNumber,
        ServiceItemId = domainEvent.ServiceItemId,
        ServiceName = domainEvent.ServiceName,
        SessionsOrdered = Math.Max(1, domainEvent.Quantity),
        OrderedByPractitionerId = domainEvent.OrderingPractitionerId,
        Priority = domainEvent.Priority,
        Notes = domainEvent.ClinicalNotes?.Trim() is { Length: > 0 } notes ? notes[..Math.Min(notes.Length, DialysisOrder.MaxNotes)] : null,
        OrderedAt = domainEvent.OrderedAt,
        Status = DialysisOrderStatus.Open,
    };

    public async Task HandleAsync(ServiceOrderCancelled domainEvent, CancellationToken cancellationToken)
    {
        // Locked before its sessions are read, as a booking for it is (DialysisOrderLocks): a session booked as the line is
        // cancelled is either read here and cancelled, or booked after the cancellation and refused. The EMR saves a
        // cancellation in a transaction, which holds the lock to its commit.
        if (db.Database.CurrentTransaction is not null)
        {
            await DialysisOrderLocks.LockForLineAsync(db, domainEvent.OrderItemId, cancellationToken);
        }

        var order = await db.Set<DialysisOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .FirstOrDefaultAsync(o => o.OrderItemId == domainEvent.OrderItemId, cancellationToken);
        var reason = $"Order cancelled: {domainEvent.Reason}";
        if (order is null || !order.Cancel(reason, time.GetUtcNow()))
        {
            return;
        }

        var booked = await db.Set<DialysisSession>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(s => s.OrderId == order.Id && s.Status == DialysisSessionStatus.Scheduled)
            .ToListAsync(cancellationToken);
        foreach (var session in booked)
        {
            session.Cancel(reason, patientDidNotCome: false);
        }
    }
}
