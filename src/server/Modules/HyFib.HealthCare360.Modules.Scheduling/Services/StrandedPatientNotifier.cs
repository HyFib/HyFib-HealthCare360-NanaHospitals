using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Schedules;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.Extensions.Logging;
using static HyFib.HealthCare360.Modules.Scheduling.Services.StrandedLookup;

namespace HyFib.HealthCare360.Modules.Scheduling.Services;

/// <summary>What changed about a weekly session, for the audit trail.</summary>
internal enum SessionChange
{
    Added,
    Changed,
    Deleted,
}

/// <summary>
/// What left bookings without their doctor, for the audit trail: a leave or block, a change to a weekly session (added,
/// changed or deleted) or to an extra session (saved or withdrawn), or, for the staff's action on its list, the doctor's
/// extra sessions.
/// </summary>
internal sealed record StrandingCause(string EntityType, Guid EntityId, string Description)
{
    public static StrandingCause Of(ScheduleException exception, bool withdrawn = false) => new(
        nameof(ScheduleException), exception.Id,
        $"{exception.Type} {exception.FromDate:dd MMM yyyy} to {exception.ToDate:dd MMM yyyy}{(withdrawn ? ", withdrawn" : string.Empty)}");

    public static StrandingCause Of(DoctorSchedule schedule, SessionChange change = SessionChange.Changed) => new(
        nameof(DoctorSchedule), schedule.Id,
        $"session {change.ToString().ToLowerInvariant()}, {schedule.Weekday} {schedule.StartTime:HH\\:mm}–{schedule.EndTime:HH\\:mm}");

    /// <summary>The staff's action on the list of the bookings the doctor's extra sessions gave, left without a session.</summary>
    public static StrandingCause OfExtraSessions(Guid practitionerId) => new(nameof(Practitioner), practitionerId, "extra sessions withdrawn or cut");
}

/// <summary>
/// A doctor's leave or block, or a change to the doctor's sessions, that leaves bookings without the doctor
/// (<see cref="StrandedBookings"/>): the patients of those still to come are told by SMS and WhatsApp that the doctor is
/// not available, with a link to choose another time on the portal (<c>appointment.doctor_unavailable</c>, through the
/// outbox and the message templates), and on the staff's action for any not told then. Nothing is moved or cancelled: the
/// patient rebooks, or the desk does it on the bookings list.
/// <para>
/// Each booking's patient is told once each time it becomes stranded: the notice is claimed in the reminder table
/// (<see cref="AppointmentReminder.DoctorUnavailable"/>, one per booking), for every booking in one statement, in the
/// transaction that saves the change, and the messages are queued by the outbox, a batch of bookings at a time
/// (<see cref="StrandedNoticeHandler"/>), so saving a long leave of a busy doctor stays quick. A leave's or block's patients
/// are told at once. Every change to the doctor's schedule, whichever session it changed, also finds every booking of the
/// doctor's still to come that no session covers now, whatever session it was taken from (<see cref="RefreshAsync"/>), and
/// their patients are told after <see cref="SessionChangeWait"/>: a change of hours is saved as a session ended and a new
/// one added, and a booking the new one covers is stranded no longer by then, so its patient is not told for nothing.
/// Saving the leave again tells nobody twice. Once a booking is stranded no longer (the leave shortened, edited or
/// withdrawn off it, a session covering it again) its notice goes: its reminders resume, and a later stranding tells the
/// patient again.
/// </para>
/// <para>
/// The front office's list shows every booking stranded, page by page, its time passed or not, until each is rebooked or
/// cancelled: who was told and when, or when they are to be, each booking's own messages by channel and how they fared,
/// and who could not be told and why. A booking no session covers is marked (<see cref="AppointmentReminder.SessionStranded"/>)
/// and listed under the weekly session it was taken from, or, taken from an extra session, under the doctor's extra
/// sessions; the sessions with such bookings are listed too (<see cref="SessionsAsync"/>), a deleted one's included, so the
/// front office reaches each list. SMS in India goes only on a template registered on the DLT portal (TRAI's TCCCPR 2018):
/// when the SMS provider needs the DLT template id and the template has none, the SMS is not queued (it would only fail)
/// and the patient is told on WhatsApp alone; the list says so.
/// </para>
/// </summary>
public sealed class StrandedPatientNotifier(
    HospitalDbContext db,
    AppointmentNotifier notifier,
    ISettingsService settings,
    IOutbox outbox,
    IAuditLogger audit,
    PatientAccessGuard guard,
    TimeProvider time,
    ILogger<StrandedPatientNotifier> logger,
    IDoctorDutySource duties)
{
    public const string Template = "appointment.doctor_unavailable";

    /// <summary>The audit action of telling the patients a schedule change strands.</summary>
    public const string NotifiedAction = "scheduling.leave.patients_notified";

    /// <summary>How many bookings one outbox message tells: well within the time the outbox gives a delivery.</summary>
    internal const int TellBatch = 50;

    /// <summary>
    /// How long the patients of bookings a change to the doctor's sessions leaves without a session wait before they are
    /// told. Sessions cannot overlap, so a change of hours from a given day is saved as the session ended and a new one
    /// added: a booking the new session covers is stranded no longer once it is saved, its notice goes before its messages,
    /// and its patient is not told to choose another time for nothing.
    /// </summary>
    public static readonly TimeSpan SessionChangeWait = TimeSpan.FromMinutes(10);

    /// <summary>The savepoint each booking's telling runs in, inside the outbox's transaction.</summary>
    private const string BookingSavepoint = "stranded_notice";

    /// <summary>SMS providers that send without a DLT template id: the training simulator, and Twilio, which sends from abroad.</summary>
    private static readonly string[] NoDltNeeded = ["simulator", "twilio"];

    private static readonly string NoticeKind = AppointmentReminder.DoctorUnavailable.ToString();

    private static readonly string MarkKind = AppointmentReminder.SessionStranded.ToString();

    /// <summary>
    /// The sessions of this branch with bookings that a change to the doctor's schedule left without a session and that no
    /// session covers now (<see cref="StrandedLookup.MarkedWithoutSessionAsync"/>): each weekly session, changed or deleted,
    /// the bookings taken from it; and, for each doctor, the bookings their extra sessions at this branch gave, withdrawn or
    /// cut since (no weekly session). Each with how many, and how many patients are still to be told by message: the front
    /// office opens each one's list from here, a deleted session's too. A session leaves this list once each of its bookings
    /// is rebooked or cancelled, or a session covers it again.
    /// </summary>
    public async Task<IReadOnlyList<StrandedSession>> SessionsAsync(CancellationToken ct)
    {
        var stranded = await StrandedLookup.MarkedWithoutSessionAsync(db, ct);
        if (stranded.Count == 0)
        {
            return [];
        }

        // Weekly sessions are read with the facility filter on: another branch's sessions, and so their bookings, are left
        // out. An extra session belongs to one branch, and its bookings to the same one. A deleted session is listed with its
        // doctor's name, the doctor's record removed since or not (each source says the filter it reads without).
        var scheduleIds = stranded.Where(s => s.Slot.ScheduleId is not null).Select(s => s.Slot.ScheduleId!.Value).Distinct().ToList();
        var sessions = await (
                from s in db.Set<DoctorSchedule>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AsNoTracking()
                where scheduleIds.Contains(s.Id)
                join p in db.Set<Practitioner>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]) on s.PractitionerId equals p.Id into practitioners
                from p in practitioners.DefaultIfEmpty()
                select new { Session = s, PractitionerName = p != null ? p.DisplayName : null })
            .ToListAsync(ct);
        var branch = db.CurrentFacilityId;
        var extra = stranded.Where(s => s.Slot.ScheduleId is null && (branch is null || s.Slot.FacilityId == branch)).ToList();
        var ours = stranded.Where(s => s.Slot.ScheduleId is { } id && sessions.Exists(x => x.Session.Id == id)).Concat(extra).ToList();
        if (ours.Count == 0)
        {
            return [];
        }

        var doctorIds = extra.Select(s => s.Slot.PractitionerId).Distinct().ToList();
        var doctors = await db.Set<Practitioner>().AsNoTracking()
            .Where(p => doctorIds.Contains(p.Id))
            .Select(p => new { p.Id, p.DisplayName })
            .ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        var status = await StatusAsync([.. ours.Select(s => s.Affected)], ct);
        var now = time.GetUtcNow();
        int Waiting(IEnumerable<StrandedRow> bookings) =>
            bookings.Count(s => StrandedBookings.StillToCome(s.Slot, now) && status[s.Affected.Id].Tellable);

        var weekly = sessions.Select(x =>
        {
            var bookings = ours.Where(s => s.Slot.ScheduleId == x.Session.Id).ToList();
            return (Doctor: x.PractitionerName ?? "Doctor", Extra: false, Row: new StrandedSession(
                x.Session.Id, x.Session.PractitionerId, x.PractitionerName ?? "Doctor", x.Session.Weekday, x.Session.StartTime, x.Session.EndTime,
                x.Session.IsDeleted, x.Session.IsActive, bookings.Count, Waiting(bookings)));
        });
        var extraSessions = extra.GroupBy(s => s.Slot.PractitionerId).Select(g =>
        {
            var name = doctors.GetValueOrDefault(g.Key) ?? "Doctor";
            return (Doctor: name, Extra: true, Row: new StrandedSession(
                null, g.Key, name, null, null, null, Deleted: false, IsActive: false, g.Count(), Waiting(g)));
        });
        return
        [
            .. weekly.Concat(extraSessions)
                .OrderBy(x => x.Doctor, StringComparer.CurrentCulture).ThenBy(x => x.Extra).ThenBy(x => x.Row.Weekday).ThenBy(x => x.Row.StartTime)
                .Select(x => x.Row),
        ];
    }

    /// <summary>A page of the bookings the leave or block strands, and whether each patient was told about theirs.</summary>
    public async Task<Result<StrandedPatients>> ListAsync(Guid exceptionId, PageRequest page, CancellationToken ct)
    {
        var exception = await FindAsync(exceptionId, ct);
        if (exception.IsFailure)
        {
            return exception.Error!;
        }

        return await DescribeAsync(new ListOf(ExceptionId: exception.Value.Id), await ByLeaveAsync(db, exception.Value, ct), page, ct);
    }

    /// <summary>A page of the bookings taken from the weekly session that a change to the doctor's schedule left without a session.</summary>
    public async Task<Result<StrandedPatients>> ListForSessionAsync(Guid scheduleId, PageRequest page, CancellationToken ct)
    {
        var schedule = await FindSessionAsync(scheduleId, ct);
        if (schedule is null)
        {
            return Error.NotFound(nameof(DoctorSchedule), scheduleId);
        }

        return await DescribeAsync(new ListOf(ScheduleId: schedule.Id), await BySessionAsync(db, schedule, ct), page, ct);
    }

    /// <summary>
    /// A page of the bookings the doctor's extra sessions at this branch gave that a change (the extra session withdrawn, cut
    /// or moved) left without a session; an unknown doctor's list is empty.
    /// </summary>
    public async Task<Result<StrandedPatients>> ListForExtraSessionsAsync(Guid practitionerId, PageRequest page, CancellationToken ct) =>
        await DescribeAsync(new ListOf(PractitionerId: practitionerId), await ExtraSessionsAsync(practitionerId, ct), page, ct);

    /// <summary>
    /// Tells every patient the leave or block strands, still to come and neither told nor to be told yet about their booking,
    /// that the doctor is not available, with the link to rebook (the patients a message could not reach when it was saved);
    /// a page of the list comes back, with the notices claimed and their messages on their way.
    /// </summary>
    public async Task<Result<StrandedPatients>> NotifyAsync(Guid exceptionId, PageRequest page, CancellationToken ct)
    {
        var found = await FindAsync(exceptionId, ct);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var exception = found.Value;
        var stranded = await TellAsync(exception.PractitionerId, () => ByLeaveAsync(db, exception, ct), StrandingCause.Of(exception), ct);
        return await DescribeAsync(new ListOf(ExceptionId: exception.Id), stranded, page, ct);
    }

    /// <summary>As <see cref="NotifyAsync"/>, for the bookings taken from the weekly session that are left without a session.</summary>
    public async Task<Result<StrandedPatients>> NotifyForSessionAsync(Guid scheduleId, PageRequest page, CancellationToken ct)
    {
        var schedule = await FindSessionAsync(scheduleId, ct);
        if (schedule is null)
        {
            return Error.NotFound(nameof(DoctorSchedule), scheduleId);
        }

        var stranded = await TellAsync(schedule.PractitionerId, () => BySessionAsync(db, schedule, ct), StrandingCause.Of(schedule), ct);
        return await DescribeAsync(new ListOf(ScheduleId: schedule.Id), stranded, page, ct);
    }

    /// <summary>As <see cref="NotifyAsync"/>, for the bookings the doctor's extra sessions at this branch gave, left without a session.</summary>
    public async Task<Result<StrandedPatients>> NotifyForExtraSessionsAsync(Guid practitionerId, PageRequest page, CancellationToken ct)
    {
        var stranded = await TellAsync(practitionerId, () => ExtraSessionsAsync(practitionerId, ct), StrandingCause.OfExtraSessions(practitionerId), ct);
        return await DescribeAsync(new ListOf(PractitionerId: practitionerId), stranded, page, ct);
    }

    /// <summary>
    /// Brings the doctor's notices and marks in line with their schedule as it is now, after a change to it
    /// (<see cref="ScheduleService"/>), in its transaction and under the doctor's lock; the caller saves and commits.
    /// <list type="number">
    /// <item>A booking of the doctor's stranded no longer (the leave shortened, edited or withdrawn off it, a session covering
    /// it again) loses its notice and its mark, so its reminders resume and a later stranding tells the patient again.</item>
    /// <item>Every open booking of the doctor's still to come that no session covers now, whatever session it was taken from
    /// and whichever session the change was to, is marked (<see cref="AppointmentReminder.SessionStranded"/>), so it is listed
    /// and gets no reminder; its patient, if they can be told and were not, is told after <see cref="SessionChangeWait"/>,
    /// unless a session covers it again by then.</item>
    /// <item>Each booking of <paramref name="onLeave"/> (the leave's or block's), still to come, whose patient can be told and
    /// was not, is told at once.</item>
    /// </list>
    /// </summary>
    internal async Task<Refreshed> RefreshAsync(Guid practitionerId, IReadOnlyList<StrandedRow> onLeave, StrandingCause cause, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Refresh the notices inside the transaction that saves the schedule: they are claimed with it.");
        }

        var now = time.GetUtcNow();
        var noticed = (await (
                    from r in db.Set<AppointmentReminderSent>()
                    join a in db.Set<Appointment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on r.AppointmentId equals a.Id
                    where (r.Kind == AppointmentReminder.DoctorUnavailable || r.Kind == AppointmentReminder.SessionStranded)
                          && a.PractitionerId == practitionerId && a.StartsAt > now
                          && (a.Status == AppointmentStatus.Booked || a.Status == AppointmentStatus.Confirmed)
                    select new { a.Id, a.PractitionerId, a.FacilityId, a.StartsAt, a.EndsAt, a.Status, a.ScheduleId })
                .ToListAsync(ct))
            .DistinctBy(a => a.Id)
            .ToList();
        if (noticed.Count > 0)
        {
            // Stranded no longer: the leave shortened, edited or withdrawn off the booking, or a session covers it again.
            var stillStranded = await StrandedAmongAsync(
                db, [.. noticed.Select(a => (a.Id, new BookedSlot(a.PractitionerId, a.FacilityId, a.StartsAt, a.EndsAt, a.Status, a.ScheduleId)))], duties, ct);
            var noLonger = noticed.Select(a => a.Id).Where(id => !stillStranded.Contains(id)).ToArray();
            if (noLonger.Length > 0)
            {
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"DELETE FROM scheduling.appointment_reminders WHERE kind IN ({NoticeKind}, {MarkKind}) AND appointment_id = ANY({noLonger})", ct);
            }
        }

        var withoutSession = await WithoutSessionToComeAsync(db, practitionerId, now, ct);
        var newlyMarked = await MarkAsync(withoutSession, now, ct);
        var toldAtOnce = await ClaimAsync(onLeave, cause, practitionerId, now, wait: null, ct);
        var toldAfterWait = await ClaimAsync(withoutSession, cause, practitionerId, now, SessionChangeWait, ct);
        DateTimeOffset? tellAt = toldAfterWait > 0 ? now + SessionChangeWait : toldAtOnce > 0 ? now : null;
        return new Refreshed(withoutSession, newlyMarked, toldAtOnce + toldAfterWait, tellAt);
    }

    /// <summary>
    /// Marks, in one statement, each booking of <paramref name="stranded"/> still to come as left without a session, whether
    /// its patient can be told or not, so it is listed (under its weekly session, or the doctor's extra sessions) after a
    /// later change too. A booking marked by an earlier change keeps that mark. The bookings marked now.
    /// </summary>
    private async Task<IReadOnlySet<Guid>> MarkAsync(IReadOnlyList<StrandedRow> stranded, DateTimeOffset now, CancellationToken ct)
    {
        var ids = stranded.Where(s => StrandedBookings.StillToCome(s.Slot, now)).Select(s => s.Affected.Id).ToArray();
        if (ids.Length == 0)
        {
            return new HashSet<Guid>();
        }

        return (await db.Database.SqlQuery<Guid>($"""
                INSERT INTO scheduling.appointment_reminders (appointment_id, kind, sent_at)
                SELECT id, {MarkKind}, {now} FROM unnest({ids}) AS id
                ON CONFLICT (appointment_id, kind) DO NOTHING
                RETURNING appointment_id AS "Value"
                """).ToListAsync(ct))
            .ToHashSet();
    }

    /// <summary>
    /// The outbox's step (<see cref="StrandedNoticeHandler"/>): queues the messages of the bookings whose notices were claimed,
    /// one booking at a time, in the outbox's transaction. A booking whose notice is gone (stranded no longer) or whose
    /// messages are queued already (an earlier try) is passed over; one whose patient has no contact any more loses its
    /// notice, so the desk is asked to call; one cancelled or moved meanwhile, or whose time came, too, as a message would
    /// come too late. A notice keeps its messages' log ids only once they are queued (<see cref="SendOneAsync"/>), so a
    /// delivery that fails on the way leaves the booking waiting for the retry, which tells the patient once. Each booking
    /// is told on its own: one that fails (its patient's record cannot be read, say) is logged and left waiting, not told,
    /// and the others go on; the step then fails, so the outbox saves the others' messages and tries the message again
    /// later, for the ones left.
    /// </summary>
    internal async Task SendAsync(IReadOnlyList<Guid> appointmentIds, CancellationToken ct)
    {
        var appointments = await db.Set<Appointment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(a => appointmentIds.Contains(a.Id))
            .ToListAsync(ct);
        if (appointments.Count == 0)
        {
            return;
        }

        // Under the doctors' locks, which a change to their schedule takes: a booking whose leave is being withdrawn at this
        // moment loses its notice to that change first, and is not told.
        await AdvisoryLocks.AcquireSharedAsync(db, appointments.Select(a => AdvisoryLocks.DoctorKey(a.PractitionerId)), ct);
        var ids = appointments.Select(a => a.Id).ToList();
        var waiting = (await db.Set<AppointmentReminderSent>().AsNoTracking()
                .Where(r => r.Kind == AppointmentReminder.DoctorUnavailable && ids.Contains(r.AppointmentId) && r.NotificationLogIds == null)
                .Select(r => r.AppointmentId)
                .ToListAsync(ct))
            .ToHashSet();
        var due = appointments.Where(a => waiting.Contains(a.Id)).OrderBy(a => a.StartsAt).ToList();
        var sms = await SmsRoutesAsync([.. due.Select(a => a.FacilityId).Distinct()], ct);
        var now = time.GetUtcNow();
        var failed = new List<Exception>();
        foreach (var appointment in due)
        {
            try
            {
                await OnItsOwnAsync(() => SendOrForgetAsync(appointment, sms, now, ct), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "The patient of appointment {AppointmentId} could not be told that the doctor is not available; the outbox tries again", appointment.Id);
                failed.Add(ex);
            }
        }

        if (failed.Count > 0)
        {
            throw new InvalidOperationException(
                $"{failed.Count} of {due.Count} patient(s) could not be told that the doctor is not available and are tried again: {failed[0].Message}", failed[0]);
        }
    }

    /// <summary>One booking's telling: its messages queued, or its notice forgotten when a message would come too late.</summary>
    private async Task SendOrForgetAsync(Appointment appointment, IReadOnlyDictionary<Guid, SmsRoute> sms, DateTimeOffset now, CancellationToken ct)
    {
        if (!appointment.IsOpen || appointment.StartsAt <= now)
        {
            await ForgetAsync(appointment.Id, ct);
            return;
        }

        NotificationChannel[] channels = sms.GetValueOrDefault(appointment.FacilityId, SmsRoute.Ready).Sends
            ? [NotificationChannel.Sms, NotificationChannel.WhatsApp]
            : [NotificationChannel.WhatsApp];
        await SendOneAsync(appointment, channels, ct);
    }

    /// <summary>
    /// Runs one booking's step in a savepoint of the outbox's transaction: a statement that fails for it is undone alone, and
    /// the transaction stays usable for the other bookings and for the outcome.
    /// </summary>
    private async Task OnItsOwnAsync(Func<Task> step, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not { } transaction)
        {
            await step();
            return;
        }

        await transaction.CreateSavepointAsync(BookingSavepoint, ct);
        try
        {
            await step();
        }
        catch
        {
            await transaction.RollbackToSavepointAsync(BookingSavepoint, CancellationToken.None);
            throw;
        }

        await transaction.ReleaseSavepointAsync(BookingSavepoint, ct);
    }

    /// <summary>
    /// Queues the booking's messages, then keeps their log ids on its notice, with when they were queued, in one statement that
    /// only a notice still waiting for them takes. The messages of a notice another delivery stored first, or of one gone
    /// meanwhile (stranded no longer), are let go unsent; so are those of a try that fails on the way, whatever fails: the
    /// outbox saves a failed delivery's changes with its outcome, and the notice is left waiting for the retry, which tells
    /// the patient once.
    /// </summary>
    private async Task SendOneAsync(Appointment appointment, IReadOnlyList<NotificationChannel> channels, CancellationToken ct)
    {
        var before = QueuedMessages();
        try
        {
            var logIds = await notifier.DoctorUnavailableAsync(appointment, channels, ct);
            if (logIds is null)
            {
                await ForgetAsync(appointment.Id, ct);
                return;
            }

            var stored = await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE scheduling.appointment_reminders SET notification_log_ids = {logIds.ToArray()}, sent_at = {time.GetUtcNow()} WHERE appointment_id = {appointment.Id} AND kind = {NoticeKind} AND notification_log_ids IS NULL",
                ct);
            if (stored == 0)
            {
                LetGo(before);
            }
        }
        catch
        {
            LetGo(before);
            throw;
        }
    }

    /// <summary>The messages waiting in the unit of work to be saved: their logs and their outbox rows.</summary>
    private HashSet<object> QueuedMessages() =>
        db.ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Added && e.Entity is NotificationLog or OutboxMessage)
            .Select(e => e.Entity)
            .ToHashSet(ReferenceEqualityComparer.Instance);

    /// <summary>Lets go, unsaved, the messages queued since <paramref name="before"/> was read: they are never sent.</summary>
    private void LetGo(HashSet<object> before)
    {
        foreach (var queued in db.ChangeTracker.Entries()
                     .Where(e => e.State == EntityState.Added && e.Entity is NotificationLog or OutboxMessage && !before.Contains(e.Entity))
                     .ToList())
        {
            queued.State = EntityState.Detached;
        }
    }

    /// <summary>
    /// Why the patient cannot be told by message, for the staff who then call them; null when they were told or can be.
    /// A hidden record gets no reason that names the category.
    /// </summary>
    public static string? NotToldReason(bool alreadyTold, bool hasContact, bool hasPhone, bool hiddenFromNumber)
    {
        if (alreadyTold || !hasContact)
        {
            return null;
        }

        if (!hasPhone)
        {
            return "No mobile number on record: call or write to the patient";
        }

        return hiddenFromNumber ? "Not sent by message: call the patient" : null;
    }

    /// <summary>The staff's action: under the doctor's lock, the bookings stranded now, their notices claimed at once where they can be.</summary>
    private async Task<IReadOnlyList<StrandedRow>> TellAsync(
        Guid practitionerId, Func<Task<IReadOnlyList<StrandedRow>>> strandedNow, StrandingCause cause, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdvisoryLocks.AcquireSharedAsync(db, [AdvisoryLocks.DoctorKey(practitionerId)], ct);
        var stranded = await strandedNow();
        await ClaimAsync(stranded, cause, practitionerId, time.GetUtcNow(), wait: null, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return stranded;
    }

    /// <summary>
    /// Claims, in one statement, the notice of each booking of <paramref name="stranded"/> still to come whose patient can be
    /// told by message and is neither told nor to be told yet, and queues the telling to the outbox in batches, due after
    /// <paramref name="wait"/> (none: at once); the caller saves and commits. A notice is claimed with the time its patient is
    /// to be told, kept as the time they were once the messages are queued. A booking another save claims at the same moment
    /// is claimed once. Audited, with the bookings named. How many were claimed.
    /// </summary>
    private async Task<int> ClaimAsync(
        IReadOnlyList<StrandedRow> stranded, StrandingCause cause, Guid practitionerId, DateTimeOffset now, TimeSpan? wait, CancellationToken ct)
    {
        var toCome = stranded.Where(s => StrandedBookings.StillToCome(s.Slot, now)).Select(s => s.Affected).ToList();
        if (toCome.Count == 0)
        {
            return 0;
        }

        var status = await StatusAsync(toCome, ct);
        var tellable = toCome.Where(s => status[s.Id].Tellable).Select(s => s.Id).ToArray();
        if (tellable.Length == 0)
        {
            return 0;
        }

        var tellAt = now + (wait ?? TimeSpan.Zero);
        var claimed = (await db.Database.SqlQuery<Guid>($"""
                INSERT INTO scheduling.appointment_reminders (appointment_id, kind, sent_at)
                SELECT id, {NoticeKind}, {tellAt} FROM unnest({tellable}) AS id
                ON CONFLICT (appointment_id, kind) DO NOTHING
                RETURNING appointment_id AS "Value"
                """).ToListAsync(ct))
            .ToHashSet();
        if (claimed.Count == 0)
        {
            return 0;
        }

        foreach (var batch in claimed.Chunk(TellBatch))
        {
            outbox.Enqueue(StrandedNoticeHandler.MessageType, new StrandedNoticeBatch([.. batch]), delay: wait);
        }

        var told = toCome.Where(s => claimed.Contains(s.Id)).Select(s => s.Number).ToList();
        var when = wait is null
            ? string.Empty
            : $" in {wait.Value.TotalMinutes:0} minutes, unless a session covers their booking again by then,";
        audit.Add(new AuditEntry(AuditCategories.Data, NotifiedAction,
            Fit($"Telling {told.Count} patient(s){when} that the doctor is not available ({cause.Description}): {string.Join(", ", told)}", 1000))
        {
            EntityType = cause.EntityType,
            EntityId = cause.EntityId.ToString(),
            Details = new { appointments = told, practitionerId, tellAt },
        });
        return claimed.Count;
    }

    /// <summary>
    /// Forgets a notice nothing could be sent for: the patient shows as not told, for the desk. One whose messages another
    /// delivery queued meanwhile stays.
    /// </summary>
    private Task ForgetAsync(Guid appointmentId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM scheduling.appointment_reminders WHERE appointment_id = {appointmentId} AND kind = {NoticeKind} AND notification_log_ids IS NULL", ct);

    /// <summary>
    /// The leave or block, of every branch or of this one. Another branch's block or leave is not this branch's to list or to
    /// tell from (404), as changing it is refused (<see cref="ScheduleService"/>); a leave of every branch lists the
    /// doctor's bookings at every branch, the doctor being away from all of them.
    /// </summary>
    private async Task<Result<ScheduleException>> FindAsync(Guid exceptionId, CancellationToken ct)
    {
        var exception = await db.Set<ScheduleException>().AsNoTracking().FirstOrDefaultAsync(e => e.Id == exceptionId, ct);
        if (exception is null || (exception.FacilityId is { } branch && db.CurrentFacilityId is { } current && branch != current))
        {
            return Error.NotFound("Leave or block", exceptionId);
        }

        return exception.RemovesSlots
            ? exception
            : Error.Rule("schedule.not_leave", "Only a leave or a block takes bookings away; an extra session strands none.");
    }

    /// <summary>
    /// The weekly session of this branch, deleted or not: a deleted session's bookings stay listed until each is handled.
    /// Only the soft-delete filter is lifted; another branch's session is not found, as for changing or deleting it.
    /// </summary>
    private Task<DoctorSchedule?> FindSessionAsync(Guid scheduleId, CancellationToken ct) =>
        db.Set<DoctorSchedule>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AsNoTracking().FirstOrDefaultAsync(s => s.Id == scheduleId, ct);

    /// <summary>The bookings the doctor's extra sessions gave at this branch (every branch for a user of none), left without a session.</summary>
    private async Task<IReadOnlyList<StrandedRow>> ExtraSessionsAsync(Guid practitionerId, CancellationToken ct)
    {
        var branch = db.CurrentFacilityId;
        return [.. (await ByExtraSessionsAsync(db, practitionerId, ct)).Where(s => branch is null || s.Slot.FacilityId == branch)];
    }

    /// <summary>
    /// For each booking: when its patient was told about it (the messages queued) or is to be (the notice claimed, its messages
    /// still to go), the messages queued, and why they cannot be told by message. Read for every booking, not just a page, as
    /// the count still to tell covers them all.
    /// </summary>
    private async Task<Dictionary<Guid, BookingNotice>> StatusAsync(IReadOnlyList<AffectedAppointment> bookings, CancellationToken ct)
    {
        var appointmentIds = bookings.Select(s => s.Id).ToList();
        var notices = await db.Set<AppointmentReminderSent>().AsNoTracking()
            .Where(r => r.Kind == AppointmentReminder.DoctorUnavailable && appointmentIds.Contains(r.AppointmentId))
            .Select(r => new { r.AppointmentId, r.SentAt, r.NotificationLogIds })
            .ToDictionaryAsync(r => r.AppointmentId, ct);
        var patientIds = bookings.Select(s => s.PatientId).Distinct().ToList();
        var patients = await db.Set<Patient>().AsNoTracking()
            .Where(p => patientIds.Contains(p.Id))
            .Select(p => new { p.Id, HasPhone = p.Phone != null, Protected = p.SensitiveCategories != SensitiveCategory.None })
            .ToDictionaryAsync(p => p.Id, ct);

        // The message names the doctor, whose speciality can reveal the care (a psychiatrist, say), so a record in a
        // protected category on a number another patient shares is not messaged (SharedNumbers): the desk calls instead.
        var hidden = new HashSet<Guid>();
        foreach (var patient in patients.Values.Where(p => p.Protected && p.HasPhone))
        {
            if (await SharedNumbers.HiddenFromNumberAsync(db, patient.Id, ct))
            {
                hidden.Add(patient.Id);
            }
        }

        return bookings.ToDictionary(s => s.Id, s =>
        {
            var notice = notices.GetValueOrDefault(s.Id);
            var patient = patients.GetValueOrDefault(s.PatientId);
            var queued = notice?.NotificationLogIds is not null;
            return new BookingNotice(
                queued ? notice!.SentAt : null, notice is not null && !queued ? notice.SentAt : null, notice?.NotificationLogIds,
                NotToldReason(notice is not null, patient is not null, patient?.HasPhone ?? false, hidden.Contains(s.PatientId)));
        });
    }

    private async Task<StrandedPatients> DescribeAsync(ListOf list, IReadOnlyList<StrandedRow> stranded, PageRequest page, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var status = await StatusAsync([.. stranded.Select(s => s.Affected)], ct);
        var shown = stranded.Skip(page.Skip).Take(page.Take).ToList();

        // Each booking's own messages, by the ids its notice keeps: a patient with two bookings stranded sees each one's alone.
        var logIds = shown.SelectMany(s => status[s.Affected.Id].LogIds ?? []).ToList();
        var logs = logIds.Count == 0
            ? new Dictionary<Guid, StrandedNotice>()
            : await db.Set<NotificationLog>().AsNoTracking()
                .Where(l => logIds.Contains(l.Id))
                .Select(l => new { l.Id, l.Channel, l.Status, l.Error })
                .ToDictionaryAsync(l => l.Id, l => new StrandedNotice(l.Channel, l.Status, l.Error), ct);

        var patients = shown.Select(s =>
        {
            var notice = status[s.Affected.Id];
            var passed = !StrandedBookings.StillToCome(s.Slot, now);
            var sent = (notice.LogIds ?? []).Where(logs.ContainsKey).Select(id => logs[id]).OrderBy(l => l.Channel).ToList();
            var a = s.Affected;
            return new StrandedPatient(
                a.Id, a.Number, a.PatientId, a.PatientName, a.PhoneMasked, a.StartsAt, a.Status, notice.ToldAt, sent,
                passed ? null : notice.NotToldReason, passed, passed ? null : notice.TellAt);
        }).ToList();

        // A restricted (VIP) patient the user may not open is named by initials, as the appointment lists name them (FO-3).
        var masked = await AppointmentPrivacy.ForUserAsync(
            guard, patients, p => p.PatientId, (p, why) => p with { PatientName = AppointmentPrivacy.Name(p.PatientName, why) }, ct);

        var sms = await SmsRoutesAsync([.. stranded.Select(s => s.Slot.FacilityId).Distinct()], ct);
        var blocked = sms.Values.FirstOrDefault(r => !r.Sends);
        var waiting = stranded.Count(s => StrandedBookings.StillToCome(s.Slot, now) && status[s.Affected.Id].Tellable);
        return new StrandedPatients(
            list.ExceptionId, list.ScheduleId, blocked is null, blocked?.Note, masked, page.Page, page.Take, stranded.Count, waiting, list.PractitionerId);
    }

    /// <summary>
    /// The bookings a schedule change strands, as the user who made it may see them: a restricted (VIP) patient they may not
    /// open is named by initials (FO-3), as in the lists of stranded patients.
    /// </summary>
    internal Task<IReadOnlyList<AffectedAppointment>> ForUserAsync(IReadOnlyList<AffectedAppointment> affected, CancellationToken ct) =>
        AppointmentPrivacy.ForUserAsync(
            guard, affected, a => a.PatientId, (a, why) => a with { PatientName = AppointmentPrivacy.Name(a.PatientName, why) }, ct);

    /// <summary>Whose list it is: a leave's or block's, a weekly session's, or the doctor's extra sessions'.</summary>
    private readonly record struct ListOf(Guid? ExceptionId = null, Guid? ScheduleId = null, Guid? PractitionerId = null);

    /// <summary>
    /// When the booking's patient was told (the messages queued; null: not yet), when they are to be (the notice claimed, its
    /// messages still to go: after a session change's wait, or the outbox's next try), the messages queued for it, and why
    /// they cannot be told by message.
    /// </summary>
    private sealed record BookingNotice(DateTimeOffset? ToldAt, DateTimeOffset? TellAt, List<Guid>? LogIds, string? NotToldReason)
    {
        /// <summary>Neither told nor to be told, and can be told by message: the staff's action, or a change, tells them.</summary>
        public bool Tellable => ToldAt is null && TellAt is null && NotToldReason is null;
    }

    private sealed record SmsRoute(bool Sends, string? Note)
    {
        public static readonly SmsRoute Ready = new(true, null);
    }

    /// <summary>Per facility: whether the SMS goes, by the provider and the template's DLT id.</summary>
    private async Task<Dictionary<Guid, SmsRoute>> SmsRoutesAsync(IReadOnlyList<Guid> facilities, CancellationToken ct)
    {
        if (facilities.Count == 0)
        {
            return new Dictionary<Guid, SmsRoute>();
        }

        var provider = await SmsProviderAsync(ct);
        var templates = await db.Set<NotificationTemplate>().AsNoTracking()
            .Where(t => t.Key == Template && t.Channel == NotificationChannel.Sms && t.IsActive && t.Language == "en")
            .Select(t => new { t.FacilityId, t.DltTemplateId })
            .ToListAsync(ct);
        return facilities.ToDictionary(f => f, f =>
        {
            // The facility's own template comes first, as the renderer picks it.
            var template = templates.FirstOrDefault(t => t.FacilityId == f) ?? templates.FirstOrDefault(t => t.FacilityId == null);
            if (template is null)
            {
                return new SmsRoute(false, "There is no active SMS template for this message (Administration › Message templates), so patients are told on WhatsApp only.");
            }

            return provider is null || NoDltNeeded.Contains(provider) || !string.IsNullOrWhiteSpace(template.DltTemplateId)
                ? SmsRoute.Ready
                : new SmsRoute(false,
                    $"The SMS template {Template} has no DLT template id, which SMS in India needs, so patients are told on WhatsApp only. "
                    + "Register its text on the DLT portal and enter the id (Administration › Message templates).");
        });
    }

    private async Task<string?> SmsProviderAsync(CancellationToken ct)
    {
        if (await settings.GetAsync<JsonElement?>("integrations.sms", cancellationToken: ct) is not { ValueKind: JsonValueKind.Object } value)
        {
            return null;
        }

        var enabled = value.TryGetProperty("enabled", out var on) && on.ValueKind == JsonValueKind.True;
        return enabled && value.TryGetProperty("provider", out var provider) && provider.ValueKind == JsonValueKind.String
            ? provider.GetString()?.Trim().ToLowerInvariant()
            : null;
    }

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}

/// <summary>
/// What a change to a doctor's schedule did to the doctor's bookings (<see cref="StrandedPatientNotifier.RefreshAsync"/>):
/// those no session covers now, still to come, those of them it was the first to find (marked now), and how many patients
/// it is to tell, and when (null: nobody).
/// </summary>
internal sealed record Refreshed(IReadOnlyList<StrandedLookup.StrandedRow> WithoutSession, IReadOnlySet<Guid> NewlyMarked, int ToTell, DateTimeOffset? TellAt);

/// <summary>Outbox payload: bookings whose notices were claimed, whose patients are to be told the doctor is not available.</summary>
public sealed record StrandedNoticeBatch(IReadOnlyList<Guid> AppointmentIds);

/// <summary>
/// Delivers <c>scheduling.stranded-notice</c> (<see cref="StrandedPatientNotifier.SendAsync"/>): the messages to the patients
/// of a batch of stranded bookings, read as they are then. Work in the database, on the local lane: the SMS and WhatsApp
/// messages it queues go to the internet each as a message of its own.
/// </summary>
internal sealed class StrandedNoticeHandler(StrandedPatientNotifier stranded) : IOutboxHandler
{
    public const string MessageType = "scheduling.stranded-notice";

    public string Type => MessageType;

    public OutboxLane Lane => OutboxLane.Local;

    public Task HandleAsync(OutboxMessage message, CancellationToken cancellationToken) =>
        stranded.SendAsync(message.Read<StrandedNoticeBatch>().AppointmentIds, cancellationToken);
}
