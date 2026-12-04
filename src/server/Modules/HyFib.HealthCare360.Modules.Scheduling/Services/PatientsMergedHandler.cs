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
/// duplicate still to come (booked or confirmed) that overlaps one the record kept holds (booked, confirmed, checked in or
/// with the doctor, as the booking rule counts them) is a duplicate booking: one of the two is cancelled
/// (<see cref="CancellationReason.Duplicate"/>, by the system, with no message, since the patient keeps the other). The one
/// paid online is kept when only one of them is, unless the record kept's is checked in or with the doctor; otherwise the
/// duplicate's goes. A prepayment on the
/// cancelled one is refunded as on any cancelled booking (Billing), and its freed seat is a seat like any other.</item>
/// <item>A patient waits once for a doctor (<c>waitlist.duplicate</c>): of two open requests for one doctor, the one a slot
/// was offered on stays over one still waiting; otherwise the duplicate's is cancelled.</item>
/// <item>A record kept whose patient has died keeps nothing to come: the duplicate's open bookings and requests are cancelled
/// as at the death (<see cref="PatientDeceasedHandler"/>).</item>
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

        // The kept record's bookings that hold a seat, as the booking rule counts them: one checked in or with the doctor
        // clashes too, and is never the one cancelled.
        var keptOpen = await db.Set<Appointment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(Appointment.HoldsSeatExpression)
            .Where(a => a.PatientId == target)
            .ToListAsync(ct);
        var keptDied = await db.Set<Patient>().IgnoreQueryFilters().Where(p => p.Id == target).Select(p => p.IsDeceased).FirstOrDefaultAsync(ct);

        // Moved first, so a booking cancelled below is the record kept's when other modules hear of it (Billing's refund).
        foreach (var booking in bookings)
        {
            booking.PatientId = target;
        }

        var cancelled = new List<Guid>();
        foreach (var booking in bookings.Where(b => b.IsOpen && !b.IsDeleted).OrderBy(b => b.StartsAt))
        {
            // A record kept whose patient has died keeps no booking to come: the duplicate's go, as at the death (FO-4).
            if (keptDied)
            {
                if (booking.Cancel(CancellationReason.Other, PatientDeceasedHandler.CancelledReason, CancellationSource.System, null, now).IsSuccess)
                {
                    cancelled.Add(booking.Id);
                }

                continue;
            }

            var clash = keptOpen.FirstOrDefault(k => k.Status != AppointmentStatus.Cancelled && k.StartsAt < booking.EndsAt && booking.StartsAt < k.EndsAt);
            if (clash is null)
            {
                keptOpen.Add(booking);
                continue;
            }

            // Only one of the two is paid online: that one stays, so the patient is not refunded and charged again. A kept
            // booking already checked in or with the doctor always stays.
            var keepDuplicates = clash.IsOpen
                                 && booking.PaymentStatus == AppointmentPaymentStatus.PaidOnline && clash.PaymentStatus != AppointmentPaymentStatus.PaidOnline;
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
        var keptWaiting = await db.Set<WaitlistEntry>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(w => w.PatientId == target && (w.Status == WaitlistStatus.Waiting || w.Status == WaitlistStatus.Offered))
            .ToListAsync(ct);
        var closedRequests = new List<Guid>();
        foreach (var request in requests.OrderBy(w => w.CreatedAt))
        {
            request.PatientId = target;
            if (!request.IsOpen || request.IsDeleted)
            {
                continue;
            }

            var other = keptWaiting.FirstOrDefault(w => w.IsOpen && w.PractitionerId == request.PractitionerId);
            if (keptDied || other is not null)
            {
                // The patient waits once for a doctor. A slot already offered on the duplicate's request is the one kept,
                // over a request still waiting; otherwise the duplicate's goes. A patient who has died waits for nobody.
                var loser = !keptDied && request.Status == WaitlistStatus.Offered && other!.Status == WaitlistStatus.Waiting ? other : request;
                if (loser.Cancel(now).IsSuccess)
                {
                    closedRequests.Add(loser.Id);
                }

                if (ReferenceEquals(loser, other))
                {
                    keptWaiting.Add(request);
                }

                continue;
            }

            keptWaiting.Add(request);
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
