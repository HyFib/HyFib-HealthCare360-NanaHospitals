using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Tasks.Services.Handlers;

/// <summary>
/// A discharge in progress as a task (TSK-03): initiating the discharge opens "Complete the discharge" for the ward's
/// nurses; the discharge, its revoking or the admission's cancellation closes it. Keyed by the admission, so it is one
/// task per admission: a discharge revoked and initiated again reopens it, back in the nurses' queue with a new due time.
/// </summary>
internal sealed class DischargeInitiatedTaskHandler(HospitalDbContext db, TaskAutomation tasks) : IDomainEventHandler<DischargeInitiated>
{
    public const string InitiatedAgain = "The discharge was initiated again.";

    public async Task HandleAsync(DischargeInitiated e, CancellationToken ct)
    {
        // Only while the discharge is under way: a late copy of an initiation since revoked, or of a discharge since
        // completed, opens nothing.
        var admission = await db.Set<Admission>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(a => a.Id == e.AdmissionId, ct);
        if (admission is not { Status: AdmissionStatus.DischargeInitiated })
        {
            return;
        }

        await tasks.OpenOrReopenAsync(new AutomaticTask(
            admission.FacilityId, TaskTypes.IpDischarge, TaskTypes.AdmissionSource, JourneySteps.Reference(admission.Id), admission.PatientId, admission.DepartmentId,
            Description: $"Admission {admission.AdmissionNumber}"), e.InitiatedAt, InitiatedAgain, ct);
    }
}

internal sealed class PatientDischargedTaskHandler(TaskAutomation tasks) : IDomainEventHandler<PatientDischarged>
{
    public Task HandleAsync(PatientDischarged e, CancellationToken ct) =>
        tasks.CompleteAsync(TaskTypes.IpDischarge, JourneySteps.Reference(e.AdmissionId), "The patient was discharged.", ct);
}

internal sealed class DischargeRevokedTaskHandler(TaskAutomation tasks) : IDomainEventHandler<DischargeRevoked>
{
    public Task HandleAsync(DischargeRevoked e, CancellationToken ct) =>
        tasks.CancelOpenAsync(TaskTypes.AdmissionSource, JourneySteps.Reference(e.AdmissionId), "The discharge was revoked.", ct);
}

internal sealed class AdmissionCancelledTaskHandler(TaskAutomation tasks) : IDomainEventHandler<AdmissionCancelled>
{
    public Task HandleAsync(AdmissionCancelled e, CancellationToken ct) =>
        tasks.CancelOpenAsync(TaskTypes.AdmissionSource, JourneySteps.Reference(e.AdmissionId), "The admission was cancelled.", ct);
}
