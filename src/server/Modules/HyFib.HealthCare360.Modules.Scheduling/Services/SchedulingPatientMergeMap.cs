using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Scheduling.Services;

/// <summary>What a merge of two patient records does with each record of Scheduling's that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class SchedulingPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map
            .Moves<Appointment>(nameof(Appointment.PatientId), typeof(PatientsMergedHandler))
            .Moves<WaitlistEntry>(nameof(WaitlistEntry.PatientId), typeof(PatientsMergedHandler));
}
