using HyFib.HealthCare360.Modules.Privacy.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Privacy.Services;

/// <summary>What a merge of two patient records does with each record of Privacy's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class PrivacyPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Keeps<BreachAffectedPatient>(nameof(BreachAffectedPatient.PatientId),
                "Who a breach affected, as notified at the time: a record of the breach, not of the patient's care.")
            .Keeps<ErasureReplay>(nameof(ErasureReplay.PatientId),
                "An erasure to replay after a restore, for exactly the record it erased.")
            .Moves<ConsentArtefact>(nameof(ConsentArtefact.PatientId), typeof(PrivacyPatientsMergedHandler))
            .Moves<DataRequest>(nameof(DataRequest.PatientId), typeof(PrivacyPatientsMergedHandler))
            .Moves<GuardianConsent>(nameof(GuardianConsent.PatientId), typeof(PrivacyPatientsMergedHandler))
            .Moves<Nominee>(nameof(Nominee.PatientId), typeof(PrivacyPatientsMergedHandler));
}
