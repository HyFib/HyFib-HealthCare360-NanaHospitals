using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>
/// Turns EMR blood orders (BB-WB, BB-PRBC, BB-FFP, BB-PLT, BB-CRYO) into blood bank requests in the ordering
/// transaction; the order quantity is the number of units requested. A cross-match (BB-CROSSMATCH) asks for nothing: the
/// blood bank charges it for each unit it cross-matches for a request.
/// Cancelling the order ends the request and frees its reserved units: a request with blood already issued is closed, keeping
/// the units issued. The request tells the EMR when its first unit is issued and when the units requested are
/// (<see cref="BloodRequest.OnUnitIssued"/>), and when the blood bank cancels it or closes it with some of them issued.
/// <para>
/// While the blood bank is off for the order's facility, an order makes no request (MODULE-ROLLOUT-PLAN.md, section 3.4):
/// it is work for a department that is not looking, so the order is saved and printed, and the blood bank works from the
/// paper. Nothing is made for it when the blood bank is turned on. Cancelling an order keeps a request already made in
/// step, so it runs whatever the switch.
/// </para>
/// </summary>
internal sealed class BloodOrderHandler(HospitalDbContext db, INumberSeries numbers, IFeatureFlags features, TimeProvider time) :
    IDomainEventHandler<ServiceOrderPlaced>,
    IDomainEventHandler<ServiceOrderCancelled>
{
    public async Task HandleAsync(ServiceOrderPlaced domainEvent, CancellationToken cancellationToken)
    {
        if (ComponentRequested(domainEvent) is not { } component
            || !await features.IsEnabledAsync(FeatureKeys.BloodBank, domainEvent.FacilityId, cancellationToken)
            || await db.Set<BloodRequest>().IgnoreQueryFilters().AnyAsync(r => r.OrderItemId == domainEvent.OrderItemId, cancellationToken))
        {
            return;
        }

        var request = NewRequest(domainEvent, component);
        request.RequestNumber = await numbers.NextAsync(SpecialtyCareNumberSeries.BloodRequest, domainEvent.FacilityId, cancellationToken);
        db.Add(request);
    }

    /// <summary>
    /// The blood component an order asks the blood bank for, or null. A cross-match is charged by the blood bank for each unit
    /// it cross-matches, not ordered (the EMR refuses it, <see cref="BloodBankChargeOnlyServices"/>): it asks for no blood.
    /// </summary>
    internal static BloodComponentType? ComponentRequested(ServiceOrderPlaced order) =>
        order.Category == ServiceCategory.BloodBank && !BloodBankChargeOnlyServices.Reasons.ContainsKey(order.ServiceCode)
            ? BloodBankServiceCodes.ComponentFor(order.ServiceCode)
            : null;

    /// <summary>Stat orders become emergency requests (they alert issuers and allow authorised emergency release).</summary>
    internal static BloodRequest NewRequest(ServiceOrderPlaced domainEvent, BloodComponentType component) => new()
    {
        FacilityId = domainEvent.FacilityId,
        PatientId = domainEvent.PatientId,
        AdmissionId = domainEvent.AdmissionId,
        VisitId = domainEvent.VisitId,
        OrderItemId = domainEvent.OrderItemId,
        ComponentType = component,
        UnitsRequested = Math.Max(1, domainEvent.Quantity),
        Urgency = domainEvent.Priority switch
        {
            OrderPriority.Stat => BloodRequestUrgency.Emergency,
            OrderPriority.Urgent => BloodRequestUrgency.Urgent,
            _ => BloodRequestUrgency.Routine,
        },
        Indication = domainEvent.ClinicalNotes is { Length: > 0 } notes ? notes[..Math.Min(notes.Length, 1000)] : domainEvent.ServiceName,
        RequestedByPractitionerId = domainEvent.OrderingPractitionerId,
        Status = BloodRequestStatus.Pending,
    };

    public async Task HandleAsync(ServiceOrderCancelled domainEvent, CancellationToken cancellationToken)
    {
        var request = await db.Set<BloodRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .FirstOrDefaultAsync(r => r.OrderItemId == domainEvent.OrderItemId, cancellationToken);
        if (request is null)
        {
            return;
        }

        // Read again under the patient's lock, which an issue holds to its commit (BloodGroupingLocks): a unit issued as the
        // line is cancelled is either seen here, and stays on the request, or comes after the cancellation and is refused. The
        // EMR saves a cancellation in a transaction, which holds the lock to its commit.
        if (db.Database.CurrentTransaction is not null)
        {
            await BloodGroupingLocks.LockAsync(db, request.PatientId, cancellationToken);
            await db.Entry(request).ReloadAsync(cancellationToken);
        }

        if (!request.IsOpen)
        {
            return;
        }

        var now = time.GetUtcNow();
        var reason = $"Order cancelled: {domainEvent.Reason}";
        if (request.UnitsIssued > 0)
        {
            request.Close(reason, now);
        }
        else
        {
            request.Cancel(reason, now);
        }

        var reserved = await db.Set<BloodComponent>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(c => c.ReservedForRequestId == request.Id && c.Status == BloodUnitStatus.Reserved)
            .ToListAsync(cancellationToken);
        reserved.ForEach(c => c.ReleaseReservation(now));
    }
}
