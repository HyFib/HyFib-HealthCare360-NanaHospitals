using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.VirtualCare.Services;

/// <summary>What a merge of two patient records does with each record of VirtualCare's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class VirtualCarePatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Moves<RpmAlert>(nameof(RpmAlert.PatientId), typeof(PatientsMergedHandler))
            .Moves<RpmDevice>(nameof(RpmDevice.PatientId), typeof(PatientsMergedHandler))
            .Moves<RpmEnrollment>(nameof(RpmEnrollment.PatientId), typeof(PatientsMergedHandler))
            .Moves<RpmReading>(nameof(RpmReading.PatientId), typeof(PatientsMergedHandler))
            .Moves<TelehealthSession>(nameof(TelehealthSession.PatientId), typeof(PatientsMergedHandler));
}
