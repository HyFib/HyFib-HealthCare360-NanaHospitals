using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Modules.Tasks.Services.Handlers;

namespace HyFib.HealthCare360.Modules.Tasks.Services;

/// <summary>What a merge of two patient records does with each record of Tasks' that names a patient (<see cref="IPatientMergeMap"/>).</summary>
internal sealed class TasksPatientMergeMap : IPatientMergeMap
{
    public void Describe(PatientMergeMap map) =>
        map.Moves<WorkItem>(nameof(WorkItem.PatientId), typeof(TasksPatientsMergedHandler));
}
