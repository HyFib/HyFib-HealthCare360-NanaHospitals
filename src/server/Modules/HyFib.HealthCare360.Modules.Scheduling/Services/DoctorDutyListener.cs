using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Scheduling.Services;

/// <summary>
/// HR's change to doctors' duty (ROS-07: leave approved or cancelled, a roster published or changed after), inside its
/// transaction once saved: under each doctor's lock, which bookings and the reminder job take too, the doctor's open bookings
/// still to come on the days changed that their duty leaves without them are told at once, as a leave's are
/// (<see cref="StrandedPatientNotifier.RefreshAsync"/>), and the notices of any it gives back are forgotten, so their reminders
/// resume. Nothing is moved or cancelled: the patient rebooks, or the desk does.
/// </summary>
internal sealed class DoctorDutyListener(HospitalDbContext db, StrandedPatientNotifier stranded, IDoctorDutySource duties, TimeProvider time) : IDoctorDutyListener
{
    public async Task DutyChangedAsync(IReadOnlyCollection<DoctorDutyChange> changes, string cause, string entityType, Guid entityId, CancellationToken cancellationToken)
    {
        if (changes.Count == 0)
        {
            return;
        }

        var doctors = changes.Select(c => c.PractitionerId).Distinct().Order().ToList();
        await AdvisoryLocks.AcquireAsync(db, doctors.Select(AdvisoryLocks.DoctorKey), cancellationToken);
        var why = new StrandingCause(entityType, entityId, cause);
        var now = time.GetUtcNow();
        foreach (var doctor in doctors)
        {
            var mine = changes.Where(c => c.PractitionerId == doctor).ToList();
            var offDuty = await StrandedLookup.OffDutyAsync(db, duties, doctor, mine.Min(c => c.From), mine.Max(c => c.To), now, cancellationToken);
            await stranded.RefreshAsync(doctor, offDuty, why, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
