using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Inpatient.Services;

/// <summary>What a merge of two patient records does with each record of Inpatient's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class InpatientPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Moves<Admission>(nameof(Admission.PatientId), typeof(PatientsMergedHandler))
            .Moves<Bed>(nameof(Bed.ReservedForPatientId), typeof(PatientsMergedHandler))
            .Moves<CarePlanProblem>(nameof(CarePlanProblem.PatientId), typeof(PatientsMergedHandler))
            .Moves<ConsultantVisit>(nameof(ConsultantVisit.PatientId), typeof(PatientsMergedHandler))
            .Moves<EarlyWarningEscalation>(nameof(EarlyWarningEscalation.PatientId), typeof(PatientsMergedHandler))
            .Moves<IntakeOutputEntry>(nameof(IntakeOutputEntry.PatientId), typeof(PatientsMergedHandler))
            .Moves<MedicationAdministration>(nameof(MedicationAdministration.PatientId), typeof(PatientsMergedHandler))
            .Moves<MedicationOrder>(nameof(MedicationOrder.PatientId), typeof(PatientsMergedHandler))
            .Moves<NursingAssessment>(nameof(NursingAssessment.PatientId), typeof(PatientsMergedHandler))
            .Moves<NursingNote>(nameof(NursingNote.PatientId), typeof(PatientsMergedHandler))
            .Moves<NursingSafetyEvent>(nameof(NursingSafetyEvent.PatientId), typeof(PatientsMergedHandler))
            .Moves<RestraintCheck>(nameof(RestraintCheck.PatientId), typeof(PatientsMergedHandler))
            .Moves<RestraintEpisode>(nameof(RestraintEpisode.PatientId), typeof(PatientsMergedHandler))
            .Moves<ShiftHandover>(nameof(ShiftHandover.PatientId), typeof(PatientsMergedHandler))
            .Moves<TransferRequest>(nameof(TransferRequest.PatientId), typeof(PatientsMergedHandler));
}
