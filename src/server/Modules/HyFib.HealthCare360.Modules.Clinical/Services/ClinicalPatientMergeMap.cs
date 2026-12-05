using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Domain.Idsp;
using HyFib.HealthCare360.Modules.Clinical.Domain.Stewardship;
using HyFib.HealthCare360.Modules.Clinical.Services.Handlers;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>What a merge of two patient records does with each record of Clinical's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class ClinicalPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Moves<Allergy>(nameof(Allergy.PatientId), typeof(PatientsMergedHandler))
            .Moves<AntimicrobialApproval>(nameof(AntimicrobialApproval.PatientId), typeof(PatientsMergedHandler))
            .Moves<BirthRecord>(nameof(BirthRecord.BabyPatientId), typeof(PatientsMergedHandler))
            .Moves<BirthRecord>(nameof(BirthRecord.MotherPatientId), typeof(PatientsMergedHandler))
            .Moves<ClinicalNote>(nameof(ClinicalNote.PatientId), typeof(PatientsMergedHandler))
            .Moves<ClinicalOrder>(nameof(ClinicalOrder.PatientId), typeof(PatientsMergedHandler))
            .Moves<ControlledDrugRegisterEntry>(nameof(ControlledDrugRegisterEntry.PatientId), typeof(PatientsMergedHandler))
            .Moves<DeathRecord>(nameof(DeathRecord.PatientId), typeof(PatientsMergedHandler))
            .Moves<Diagnosis>(nameof(Diagnosis.PatientId), typeof(PatientsMergedHandler))
            .Moves<DischargeSummary>(nameof(DischargeSummary.PatientId), typeof(PatientsMergedHandler))
            .Moves<DoctorHandover>(nameof(DoctorHandover.PatientId), typeof(PatientsMergedHandler))
            .Moves<EmergencyCase>(nameof(EmergencyCase.PatientId), typeof(PatientsMergedHandler))
            .Moves<Encounter>(nameof(Encounter.PatientId), typeof(PatientsMergedHandler))
            .Moves<EncounterCoding>(nameof(EncounterCoding.PatientId), typeof(PatientsMergedHandler))
            .Moves<Immunization>(nameof(Immunization.PatientId), typeof(PatientsMergedHandler))
            .Moves<MedicalRecord>(nameof(MedicalRecord.PatientId), typeof(PatientsMergedHandler))
            .Moves<MlcRecord>(nameof(MlcRecord.PatientId), typeof(PatientsMergedHandler))
            .Moves<NoKnownAllergiesStatement>(nameof(NoKnownAllergiesStatement.PatientId), typeof(PatientsMergedHandler))
            .Moves<NoMedicinesPrescribed>(nameof(NoMedicinesPrescribed.PatientId), typeof(PatientsMergedHandler))
            .Moves<NotifiableCase>(nameof(NotifiableCase.PatientId), typeof(PatientsMergedHandler))
            .Moves<PackageBooking>(nameof(PackageBooking.PatientId), typeof(PatientsMergedHandler))
            .Moves<PatientAlert>(nameof(PatientAlert.PatientId), typeof(PatientsMergedHandler))
            .Moves<Prescription>(nameof(Prescription.PatientId), typeof(PatientsMergedHandler))
            .Moves<ProcedureRecord>(nameof(ProcedureRecord.PatientId), typeof(PatientsMergedHandler))
            .Moves<RecordRequest>(nameof(RecordRequest.PatientId), typeof(PatientsMergedHandler))
            .Moves<ResultReview>(nameof(ResultReview.PatientId), typeof(PatientsMergedHandler))
            .Moves<VitalSigns>(nameof(VitalSigns.PatientId), typeof(PatientsMergedHandler))
            .Moves<VitalsNotTaken>(nameof(VitalsNotTaken.PatientId), typeof(PatientsMergedHandler))
            .Moves<WoundCertificate>(nameof(WoundCertificate.PatientId), typeof(PatientsMergedHandler));
}
