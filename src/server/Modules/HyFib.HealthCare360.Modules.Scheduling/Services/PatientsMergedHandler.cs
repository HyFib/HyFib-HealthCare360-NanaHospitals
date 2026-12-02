using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Scheduling.Services;

/// <summary>
/// Moves the duplicate's appointments and waitlist requests to the record kept when duplicate patient records are merged
/// (Patients raises <see cref="PatientsMerged"/> inside the merge transaction), across all facilities. Left on the duplicate,
/// its bookings could not be checked in (<c>patient.merged</c>), a prepaid one vanished from the portal, and its reminders
/// and waitlist offers went on as if the duplicate were a patient.
/// <para>
/// The module's rules hold for the patient the merge makes one:
/// <list type="bullet">
/// <item>A patient never holds two bookings at the same time (<see cref="BookingRules.EnsureNoOverlap"/>). A booking of the
/// duplicate still to come (booked or confirmed) that overlaps one the record kept holds is a duplicate booking: one of the
/// two is cancelled (<see cref="CancellationReason.Duplicate"/>, by the system, with no message, since the patient keeps
/// the other). The one paid online is kept when only one of them is; otherwise the duplicate's goes. A prepayment on the
/// cancelled one is refunded as on any cancelled booking (Billing), and its freed seat is a seat like any other.</item>
/// <item>A patient waits once for a doctor (<c>waitlist.duplicate</c>): an open request of the duplicate for a doctor the
/// record kept already waits for is cancelled.</item>
/// <item>Everything else moves as it is: a booking keeps its time, seat, payment, reminders and visit; history (completed,
/// cancelled, rescheduled, no-show, closed requests) moves too, so the record kept shows the whole of it.</item>
/// </list>
/// Both records' booking locks are taken first (<see cref="AdvisoryLocks.PatientKey"/>), in the merge's transaction: a booking
/// for either at that moment waits for the merge, and then finds the duplicate merged. One audit entry names what moved and
/// what was cancelled (<see cref="BookingsMovedAction"/>).
/// </para>
/// </summary>
internal sealed class PatientsMergedHandler(HospitalDbContext db, IAuditLogger audit, TimeProvider time) : IDomainEventHandler<PatientsMerged>
{
    public const string BookingsMovedAction = "scheduling.bookings_moved";

    /// <summary>The words a booking cancelled by a merge carries (300 characters at most, as every cancellation reason).</summary>
    internal const string CancelledReason = "Duplicate booking: the patient's two records were merged, and the patient keeps their other booking at this time.";

    public async Task HandleAsync(PatientsMerged merged, CancellationToken cancellationToken)
    {
        var ct = cancellationToken;
        var source = merged.SourcePatientId;
        var target = merged.TargetPatientId;
        if (db.Database.CurrentTransaction is not null)
        {
            await AdvisoryLocks.AcquireAsync(db, [AdvisoryLocks.PatientKey(source), AdvisoryLocks.PatientKey(target)], ct);
        }

        var now = time.GetUtcNow();
        var bookings = await db.Set<Appointment>().IgnoreQueryFilters().Where(a => a.PatientId == source).ToListAsync(ct);
        var keptOpen = await db.Set<Appointment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(a => a.PatientId == target && (a.Status == AppointmentStatus.Booked || a.Status == AppointmentStatus.Confirmed))
            .ToListAsync(ct);

        // Moved first, so a booking cancelled below is the record kept's when other modules hear of it (Billing's refund).
        foreach (var booking in bookings)
        {
            booking.PatientId = target;
        }

        var cancelled = new List<Guid>();
        foreach (var booking in bookings.Where(b => b.IsOpen && !b.IsDeleted).OrderBy(b => b.StartsAt))
        {
            var clash = keptOpen.FirstOrDefault(k => k.IsOpen && k.StartsAt < booking.EndsAt && booking.StartsAt < k.EndsAt);
            if (clash is null)
            {
                keptOpen.Add(booking);
                continue;
            }

            // Only one of the two is paid online: that one stays, so the patient is not refunded and charged again.
            var keepDuplicates = booking.PaymentStatus == AppointmentPaymentStatus.PaidOnline && clash.PaymentStatus != AppointmentPaymentStatus.PaidOnline;
            var loser = keepDuplicates ? clash : booking;
            if (loser.Cancel(CancellationReason.Duplicate, CancelledReason, CancellationSource.System, null, now).IsSuccess)
            {
                cancelled.Add(loser.Id);
            }

            if (keepDuplicates)
            {
                keptOpen.Remove(clash);
                keptOpen.Add(booking);
            }
        }

        var requests = await db.Set<WaitlistEntry>().IgnoreQueryFilters().Where(w => w.PatientId == source).ToListAsync(ct);
        var waitedFor = (await db.Set<WaitlistEntry>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(w => w.PatientId == target && (w.Status == WaitlistStatus.Waiting || w.Status == WaitlistStatus.Offered))
                .Select(w => w.PractitionerId)
                .ToListAsync(ct))
            .ToHashSet();
        var closedRequests = new List<Guid>();
        foreach (var request in requests.OrderBy(w => w.CreatedAt))
        {
            if (request.IsOpen && !request.IsDeleted && !waitedFor.Add(request.PractitionerId) && request.Cancel(now).IsSuccess)
            {
                closedRequests.Add(request.Id);
            }

            request.PatientId = target;
        }

        if (bookings.Count + requests.Count == 0)
        {
            return;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, BookingsMovedAction,
            $"Merge moved {bookings.Count} appointment(s) and {requests.Count} waitlist request(s) to the surviving record; "
            + $"{cancelled.Count} duplicate booking(s) and {closedRequests.Count} duplicate waitlist request(s) were cancelled")
        {
            PatientId = target,
            EntityType = nameof(Patient),
            EntityId = source.ToString(),
            Details = new
            {
                sourcePatientId = source,
                targetPatientId = target,
                appointments = bookings.Select(b => b.Id).Order().ToList(),
                cancelledAppointments = cancelled,
                waitlistRequests = requests.Select(w => w.Id).Order().ToList(),
                cancelledWaitlistRequests = closedRequests,
            },
        });
    }
}
