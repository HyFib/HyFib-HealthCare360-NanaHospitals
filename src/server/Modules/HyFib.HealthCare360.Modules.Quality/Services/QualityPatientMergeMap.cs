using HyFib.HealthCare360.Modules.Quality.Domain;
using HyFib.HealthCare360.Modules.Quality.Domain.Hai;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Quality.Services;

/// <summary>What a merge of two patient records does with each record of Quality's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class QualityPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Moves<DeviceEpisode>(nameof(DeviceEpisode.PatientId), typeof(QualityPatientsMergedHandler))
            .Moves<HaiCase>(nameof(HaiCase.PatientId), typeof(QualityPatientsMergedHandler))
            .Moves<Incident>(nameof(Incident.PatientId), typeof(QualityPatientsMergedHandler))
            .Moves<MvpiReport>(nameof(MvpiReport.PatientId), typeof(QualityPatientsMergedHandler));
}
