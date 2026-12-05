using System.Linq.Expressions;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Inpatient.Services;

// Handlers run inside the raising module's unit of work (before commit): they only stage changes, never save, and never
// throw for data they do not recognise, so an in-patient concern can never block a pharmacy or registration transaction.

/// <summary>Signed in-patient e-prescriptions become lines on the medication chart.</summary>
internal sealed class PrescriptionSignedHandler(MarService mar) : IDomainEventHandler<PrescriptionSigned>
{
    public Task HandleAsync(PrescriptionSigned domainEvent, CancellationToken cancellationToken) => mar.ChartPrescriptionAsync(domainEvent, cancellationToken);
}

/// <summary>A cancelled prescription stops its chart lines and cancels doses not yet due.</summary>
internal sealed class PrescriptionCancelledHandler(MarService mar) : IDomainEventHandler<PrescriptionCancelled>
{
    public Task HandleAsync(PrescriptionCancelled domainEvent, CancellationToken cancellationToken) => mar.StopPrescriptionAsync(domainEvent, cancellationToken);
}

/// <summary>A completed discharge stops the stay's chart lines and cancels its doses from the discharge on.</summary>
internal sealed class DischargeStopsMedicationsHandler(MarService mar) : IDomainEventHandler<PatientDischarged>
{
    public Task HandleAsync(PatientDischarged domainEvent, CancellationToken cancellationToken) => mar.StopForDischargeAsync(domainEvent, cancellationToken);
}

/// <summary>
/// A stay that ends (a completed discharge, however it ended, or a cancelled admission) leaves nothing waiting on the ward
/// for a patient who has gone: an early-warning escalation nobody answered is closed, and a transfer still waiting for the
/// receiving ward is cancelled, the bed it held released.
/// </summary>
internal sealed class StayEndedHandler(EarlyWarningService earlyWarning, TransferService transfers)
    : IDomainEventHandler<PatientDischarged>, IDomainEventHandler<AdmissionCancelled>
{
    public async Task HandleAsync(PatientDischarged domainEvent, CancellationToken cancellationToken)
    {
        var reason = domainEvent.DischargeType == nameof(DischargeType.Expired) ? "the patient died" : $"the patient was discharged ({domainEvent.DischargeType})";
        await earlyWarning.CloseForStayEndAsync(domainEvent.AdmissionId, reason, cancellationToken);
        await transfers.CancelForStayEndAsync(domainEvent.AdmissionId, reason, cancellationToken);
    }

    public async Task HandleAsync(AdmissionCancelled domainEvent, CancellationToken cancellationToken)
    {
        const string reason = "the admission was cancelled";
        await earlyWarning.CloseForStayEndAsync(domainEvent.AdmissionId, reason, cancellationToken);
        await transfers.CancelForStayEndAsync(domainEvent.AdmissionId, reason, cancellationToken);
    }
}

/// <summary>Medication issued by the IP pharmacy is scheduled on the MAR (PH-03 MAR feed).</summary>
internal sealed class MedicationDispensedHandler(MarService mar) : IDomainEventHandler<MedicationDispensed>
{
    public Task HandleAsync(MedicationDispensed domainEvent, CancellationToken cancellationToken) => mar.ChartDispenseAsync(domainEvent, cancellationToken);
}

/// <summary>
/// Duplicate UHIDs merged by the MRD: this module re-points its own records to the surviving patient in the same
/// transaction as the merge, across facilities (the facility filter is ignored on purpose).
/// </summary>
internal sealed class PatientsMergedHandler(HospitalDbContext db) : IDomainEventHandler<PatientsMerged>
{
    public async Task HandleAsync(PatientsMerged domainEvent, CancellationToken cancellationToken)
    {
        var from = domainEvent.SourcePatientId;
        var to = domainEvent.TargetPatientId;
        await RepointAsync<Admission>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<NursingNote>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<ShiftHandover>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<IntakeOutputEntry>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<NursingAssessment>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        // Falls, pressure injuries and the like: the patient's safety history follows them (review of 4 December 2026).
        await RepointAsync<NursingSafetyEvent>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<MedicationOrder>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<MedicationAdministration>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<ConsultantVisit>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<EarlyWarningEscalation>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<TransferRequest>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<RestraintEpisode>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<RestraintCheck>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<CarePlanProblem>(x => x.PatientId == from, x => x.PatientId = to, cancellationToken);
        await RepointAsync<Bed>(x => x.ReservedForPatientId == from, x => x.ReservedForPatientId = to, cancellationToken);
    }

    private async Task RepointAsync<T>(Expression<Func<T, bool>> predicate, Action<T> repoint, CancellationToken ct)
        where T : class
    {
        var rows = await db.Set<T>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(predicate).ToListAsync(ct);
        rows.ForEach(repoint);
    }
}

/// <summary>Vital signs marked entered in error close the escalation they raised, so it holds no discharge.</summary>
internal sealed class VitalSignsEnteredInErrorHandler(EarlyWarningService earlyWarning) : IDomainEventHandler<VitalSignsEnteredInError>
{
    public Task HandleAsync(VitalSignsEnteredInError domainEvent, CancellationToken cancellationToken) =>
        earlyWarning.CloseForVitalsEnteredInErrorAsync(domainEvent, cancellationToken);
}

/// <summary>Vital signs whose early warning score (NEWS2, PEWS or MEWS) calls for a doctor raise an early-warning escalation for a patient in a bed.</summary>
internal sealed class VitalSignsRecordedHandler(EarlyWarningService earlyWarning) : IDomainEventHandler<VitalSignsRecorded>
{
    public Task HandleAsync(VitalSignsRecorded domainEvent, CancellationToken cancellationToken) => earlyWarning.RaiseAsync(domainEvent, cancellationToken);
}
