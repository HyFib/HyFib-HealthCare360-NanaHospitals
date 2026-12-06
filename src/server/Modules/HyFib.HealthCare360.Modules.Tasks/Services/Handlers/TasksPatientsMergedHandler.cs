using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Tasks.Services.Handlers;

/// <summary>
/// The duplicate's tasks go to the record kept when two patient records are merged, in the merge's transaction, as its
/// visits do (Patients moves them): an open task is then worked under the UHID staff open, and a closed one stays with
/// the patient whose visit it timed. A task names the patient by id only (its title is its type's), so nothing else
/// changes; the merge itself is the Patients module's record of what happened.
/// </summary>
internal sealed class TasksPatientsMergedHandler(HospitalDbContext db) : IDomainEventHandler<PatientsMerged>
{
    public async Task HandleAsync(PatientsMerged merged, CancellationToken cancellationToken)
    {
        var from = merged.SourcePatientId;
        var to = merged.TargetPatientId;

        (await db.Set<WorkItem>().IgnoreQueryFilters().Where(t => t.PatientId == from).ToListAsync(cancellationToken))
            .ForEach(t => t.PatientId = to);
    }
}
