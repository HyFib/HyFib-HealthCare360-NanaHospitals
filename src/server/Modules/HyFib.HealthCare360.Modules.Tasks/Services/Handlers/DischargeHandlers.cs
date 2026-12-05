using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Tasks.Services.Handlers;

/// <summary>
/// A discharge in progress as a task (TSK-03): initiating the discharge opens "Complete the discharge" for the ward's
/// nurses; the discharge, its revoking or the admission's cancellation closes it. Keyed by the admission.
/// </summary>
internal sealed class DischargeInitiatedTaskHandler(HospitalDbContext db, TaskAutomation tasks) : IDomainEventHandler<DischargeInitiated>
{
    public async Task HandleAsync(DischargeInitiated e, CancellationToken ct)
    {
        var admission = await db.Set<Admission>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(a => a.Id == e.AdmissionId, ct);
        if (admission is null)
        {
            return;
        }

        await tasks.OpenOnceAsync(new AutomaticTask(
            admission.FacilityId, TaskTypes.IpDischarge, TaskTypes.AdmissionSource, JourneySteps.Reference(admission.Id), admission.PatientId, admission.DepartmentId,
            Description: $"Admission {admission.AdmissionNumber}"), ct);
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
