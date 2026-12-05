using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>What a merge of two patient records does with each record of Pharmacy's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class PharmacyPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Moves<AdrReport>(nameof(AdrReport.PatientId), typeof(PatientsMergedHandler))
            .Moves<ControlledDrugRegisterEntry>(nameof(ControlledDrugRegisterEntry.PatientId), typeof(PatientsMergedHandler))
            .Moves<IpIssue>(nameof(IpIssue.PatientId), typeof(PatientsMergedHandler))
            .Moves<PharmacyQueueEntry>(nameof(PharmacyQueueEntry.PatientId), typeof(PatientsMergedHandler))
            .Moves<PharmacySale>(nameof(PharmacySale.PatientId), typeof(PatientsMergedHandler))
            .Moves<PharmacySaleReturn>(nameof(PharmacySaleReturn.PatientId), typeof(PatientsMergedHandler))
            .Moves<RefillRequest>(nameof(RefillRequest.PatientId), typeof(PatientsMergedHandler))
            .Moves<WardIndent>(nameof(WardIndent.PatientId), typeof(PatientsMergedHandler))
            .Moves<WardReturn>(nameof(WardReturn.PatientId), typeof(PatientsMergedHandler));
}
