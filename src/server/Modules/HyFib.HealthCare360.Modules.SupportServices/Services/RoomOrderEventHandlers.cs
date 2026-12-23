using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.SupportServices.Services;

// Handlers run inside the raising module's unit of work (before commit): they only stage changes, never save, so the end
// of a stay is never held up by the canteen.

/// <summary>
/// A discharge (CAN-05): the food still on its way to the bed is cancelled, so the kitchen stops making it and nothing more
/// is charged to the stay. The next patient in the bed starts with no orders.
/// </summary>
internal sealed class RoomOrderPatientDischargedHandler(RoomOrderService orders) : IDomainEventHandler<PatientDischarged>
{
    public Task HandleAsync(PatientDischarged domainEvent, CancellationToken cancellationToken) =>
        orders.CancelForEndedStayAsync(domainEvent.AdmissionId, "The patient was discharged.", domainEvent.DischargedAt, cancellationToken);
}

/// <summary>A cancelled admission: the same, for a stay made in error or for a patient who never arrived.</summary>
internal sealed class RoomOrderAdmissionCancelledHandler(RoomOrderService orders) : IDomainEventHandler<AdmissionCancelled>
{
    public Task HandleAsync(AdmissionCancelled domainEvent, CancellationToken cancellationToken) =>
        orders.CancelForEndedStayAsync(domainEvent.AdmissionId, "The admission was cancelled.", domainEvent.CancelledAt, cancellationToken);
}
