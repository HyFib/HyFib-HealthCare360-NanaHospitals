using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Mtp;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Physiotherapy;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>What a merge of two patient records does with each record of SpecialtyCare's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class SpecialtyCarePatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Moves<AdmissionRecord>(nameof(AdmissionRecord.PatientId), typeof(PatientMergeHandler))
            .Moves<AnaesthesiaRecord>(nameof(AnaesthesiaRecord.PatientId), typeof(PatientMergeHandler))
            .Moves<BloodIssue>(nameof(BloodIssue.PatientId), typeof(PatientMergeHandler))
            .Moves<BloodRequest>(nameof(BloodRequest.PatientId), typeof(PatientMergeHandler))
            .Moves<CrossMatch>(nameof(CrossMatch.PatientId), typeof(PatientMergeHandler))
            .Moves<DialysisOrder>(nameof(DialysisOrder.PatientId), typeof(PatientMergeHandler))
            .Moves<DialysisPatientProfile>(nameof(DialysisPatientProfile.PatientId), typeof(PatientMergeHandler))
            .Moves<DialysisSession>(nameof(DialysisSession.PatientId), typeof(PatientMergeHandler))
            .Moves<Dialyzer>(nameof(Dialyzer.PatientId), typeof(PatientMergeHandler))
            .Moves<Donation>(nameof(Donation.ReplacementForPatientId), typeof(PatientMergeHandler))
            .Moves<MtpCase>(nameof(MtpCase.PatientId), typeof(PatientMergeHandler))
            .Moves<OperationNote>(nameof(OperationNote.PatientId), typeof(PatientMergeHandler))
            .Moves<PhysioAssessment>(nameof(PhysioAssessment.PatientId), typeof(PatientMergeHandler))
            .Moves<PhysioReferral>(nameof(PhysioReferral.PatientId), typeof(PatientMergeHandler))
            .Moves<PhysioSession>(nameof(PhysioSession.PatientId), typeof(PatientMergeHandler))
            .Moves<RecoveryRecord>(nameof(RecoveryRecord.PatientId), typeof(PatientMergeHandler))
            .Moves<SurgeryBooking>(nameof(SurgeryBooking.PatientId), typeof(PatientMergeHandler))
            .Moves<SurgeryMaterial>(nameof(SurgeryMaterial.PatientId), typeof(PatientMergeHandler))
            .Moves<Transfusion>(nameof(Transfusion.PatientId), typeof(PatientMergeHandler))
            .Moves<TransfusionReaction>(nameof(TransfusionReaction.PatientId), typeof(PatientMergeHandler))
            .Moves<TreatmentPlan>(nameof(TreatmentPlan.PatientId), typeof(PatientMergeHandler));
}
