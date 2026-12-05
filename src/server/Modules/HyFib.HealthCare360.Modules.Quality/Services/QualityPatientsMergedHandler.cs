using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Quality.Domain;
using HyFib.HealthCare360.Modules.Quality.Domain.Hai;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Quality.Services;

/// <summary>
/// The duplicate's infection surveillance and safety reports go to the record kept when two records are merged, in the
/// merge's transaction (review of 4 December 2026). Before, they stayed on the merged-away UHID: a catheter's device days
/// and a hospital-acquired infection were missing from the record kept, and an incident or a device report about the
/// patient pointed at a record no one opens. A report already sent (MvPI) keeps what it said of the patient.
/// </summary>
internal sealed class QualityPatientsMergedHandler(HospitalDbContext db) : IDomainEventHandler<PatientsMerged>
{
    public async Task HandleAsync(PatientsMerged merged, CancellationToken cancellationToken)
    {
        var ct = cancellationToken;
        var from = merged.SourcePatientId;
        var to = merged.TargetPatientId;

        (await db.Set<DeviceEpisode>().IgnoreQueryFilters().Where(e => e.PatientId == from).ToListAsync(ct)).ForEach(e => e.PatientId = to);
        (await db.Set<HaiCase>().IgnoreQueryFilters().Where(c => c.PatientId == from).ToListAsync(ct)).ForEach(c => c.PatientId = to);
        (await db.Set<Incident>().IgnoreQueryFilters().Where(i => i.PatientId == from).ToListAsync(ct)).ForEach(i => i.PatientId = to);
        (await db.Set<MvpiReport>().IgnoreQueryFilters().Where(r => r.PatientId == from).ToListAsync(ct)).ForEach(r => r.FollowMerge(from, to));
    }
}
