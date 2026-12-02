using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Scheduling.Services;

/// <summary>
/// Ends a patient's bookings when the patient is marked deceased (Patients raises <see cref="PatientDeceased"/> in the same
/// transaction: a death certificate, an expired discharge, or the record's own mark approved). Left open, their reminders
/// and waitlist offers went to the family's phone, and the desk saw them as patients still to come.
/// <list type="bullet">
/// <item>Every booking still open (booked or confirmed) from the time of death on, or from now when that time is not known,
/// is cancelled by the system (<see cref="CancellationReason.Other"/>, <see cref="CancelledReason"/>), with no message to the
/// family. A prepayment on one is refunded as on any cancelled booking (Billing), and a video consultation's session ends
/// (VirtualCare). An open booking from before the death is left for the desk to close as it happened.</item>
/// <item>Every open waitlist request is cancelled.</item>
/// </list>
/// The freed slots are not offered to the waitlist here: they are free to book like any other. Taking the mark back (a
/// certificate on the wrong patient) restores nothing; the desk books again. Messages that were already queued are stopped
/// where they would go (<see cref="AppointmentNotifier"/> sends nothing for a deceased patient), and the reminder job and
/// waitlist offers leave the patient out.
/// </summary>
internal sealed class PatientDeceasedHandler(HospitalDbContext db, IAuditLogger audit, TimeProvider time) : IDomainEventHandler<PatientDeceased>
{
    public const string BookingsEndedAction = "scheduling.bookings_ended_at_death";

    /// <summary>The reason the cancelled bookings carry, which the desk and the family read.</summary>
    internal const string CancelledReason = "Cancelled when the patient's death was recorded.";

    public async Task HandleAsync(PatientDeceased deceased, CancellationToken cancellationToken)
    {
        var ct = cancellationToken;
        var now = time.GetUtcNow();
        if (db.Database.CurrentTransaction is not null)
        {
            // Bookings for the patient taken at this moment wait for the death to be saved, and then find the patient deceased.
            await AdvisoryLocks.AcquireAsync(db, [AdvisoryLocks.PatientKey(deceased.PatientId)], ct);
        }

        var from = deceased.DiedAt is { } diedAt && diedAt < now ? diedAt : now;
        var bookings = await db.Set<Appointment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(a => a.PatientId == deceased.PatientId && a.StartsAt >= from
                        && (a.Status == AppointmentStatus.Booked || a.Status == AppointmentStatus.Confirmed))
            .ToListAsync(ct);
        var cancelled = new List<Guid>();
        foreach (var booking in bookings)
        {
            if (booking.Cancel(CancellationReason.Other, CancelledReason, CancellationSource.System, null, now).IsSuccess)
            {
                cancelled.Add(booking.Id);
            }
        }

        var requests = await db.Set<WaitlistEntry>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(w => w.PatientId == deceased.PatientId && (w.Status == WaitlistStatus.Waiting || w.Status == WaitlistStatus.Offered))
            .ToListAsync(ct);
        var closed = new List<Guid>();
        foreach (var request in requests)
        {
            if (request.Cancel(now).IsSuccess)
            {
                closed.Add(request.Id);
            }
        }

        if (cancelled.Count + closed.Count == 0)
        {
            return;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, BookingsEndedAction,
            $"The patient's death was recorded: {cancelled.Count} appointment(s) cancelled and {closed.Count} waitlist request(s) closed")
        {
            PatientId = deceased.PatientId,
            EntityType = nameof(Patient),
            EntityId = deceased.PatientId.ToString(),
            Details = new { appointments = cancelled, waitlistRequests = closed },
        });
    }
}
