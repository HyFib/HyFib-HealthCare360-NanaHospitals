using System.Linq.Expressions;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Schedules;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Scheduling.Services;

/// <summary>
/// The database side of <see cref="StrandedBookings"/>: doctors' timetables as they are now, and the open bookings they
/// leave without the doctor, every one, never cut short. Leave is not facility-filtered (a doctor on leave is away from
/// every branch), and neither are the bookings and weekly sessions read here: a doctor's, at every branch.
/// </summary>
internal static class StrandedLookup
{
    /// <summary>The open bookings the leave or block takes away, inside its dates, their time passed or not, oldest first; an extra session takes none.</summary>
    public static async Task<IReadOnlyList<StrandedRow>> ByLeaveAsync(HospitalDbContext db, ScheduleException exception, CancellationToken ct)
    {
        if (!exception.RemovesSlots)
        {
            return [];
        }

        var calendar = HospitalCalendar.India;
        var from = calendar.StartOfDay(exception.FromDate);
        var to = calendar.StartOfDay(exception.ToDate.AddDays(1));
        var bookings = await OpenBookingsAsync(db, a => a.PractitionerId == exception.PractitionerId && a.StartsAt >= from && a.StartsAt < to, ct);
        return StrandedBookings.Of(exception, bookings, b => b.Slot, calendar);
    }

    /// <summary>
    /// Every open booking of the doctor's, at every branch, still to come at <paramref name="now"/>, that no session covers
    /// now (<see cref="StrandedBookings.Unscheduled"/>), whatever session it was taken from, oldest first. Every change to the
    /// doctor's schedule reads them, whichever session it changed, so a booking a session covered again after an earlier
    /// change, and then lost, is caught by the change that left it without one, and so is one an extra session gave. The
    /// timetable is read from the bookings' times alone, and only the stranded ones are read with their patients.
    /// </summary>
    public static async Task<IReadOnlyList<StrandedRow>> WithoutSessionToComeAsync(
        HospitalDbContext db, Guid practitionerId, DateTimeOffset now, CancellationToken ct)
    {
        var open = await db.Set<Appointment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(a => a.PractitionerId == practitionerId && a.StartsAt > now
                        && (a.Status == AppointmentStatus.Booked || a.Status == AppointmentStatus.Confirmed))
            .Select(a => new { a.Id, a.PractitionerId, a.FacilityId, a.StartsAt, a.EndsAt, a.Status, a.ScheduleId })
            .ToListAsync(ct);
        if (open.Count == 0)
        {
            return [];
        }

        var calendar = HospitalCalendar.India;
        var slots = open.Select(a => (a.Id, Slot: new BookedSlot(a.PractitionerId, a.FacilityId, a.StartsAt, a.EndsAt, a.Status, a.ScheduleId))).ToList();
        var timetable = await TimetableAsync(db, [practitionerId], slots.Select(b => b.Slot), null, ct);
        var ids = slots.Where(b => StrandedBookings.Unscheduled(b.Slot, timetable.Sessions, timetable.Exceptions, calendar)).Select(b => b.Id).ToList();
        return ids.Count == 0 ? [] : await OpenBookingsAsync(db, a => ids.Contains(a.Id), ct);
    }

    /// <summary>
    /// The open bookings taken from the weekly session that a change to the doctor's schedule left without a session while
    /// their time was still to come (marked <see cref="AppointmentReminder.SessionStranded"/>) and that no session covers now,
    /// their time passed since or not, oldest first: every change's, not only the last one's and not only one to this
    /// session, until each is rebooked or cancelled, or a session covers it again. A booking whose time had passed before it
    /// lost its session was not stranded by the change, and is not listed.
    /// </summary>
    public static async Task<IReadOnlyList<StrandedRow>> BySessionAsync(HospitalDbContext db, DoctorSchedule schedule, CancellationToken ct)
    {
        var marked = db.Set<AppointmentReminderSent>().Where(r => r.Kind == AppointmentReminder.SessionStranded);
        return await UnscheduledAsync(db, await OpenBookingsAsync(db, a => a.ScheduleId == schedule.Id && marked.Any(r => r.AppointmentId == a.Id), ct), ct);
    }

    /// <summary>
    /// As <see cref="BySessionAsync"/>, for the bookings the doctor's extra sessions gave (no weekly session), at every
    /// branch: those a change to the doctor's schedule (the extra session withdrawn, cut or moved) left without a session.
    /// </summary>
    public static async Task<IReadOnlyList<StrandedRow>> ByExtraSessionsAsync(HospitalDbContext db, Guid practitionerId, CancellationToken ct)
    {
        var marked = db.Set<AppointmentReminderSent>().Where(r => r.Kind == AppointmentReminder.SessionStranded);
        return await UnscheduledAsync(
            db, await OpenBookingsAsync(db, a => a.PractitionerId == practitionerId && a.ScheduleId == null && marked.Any(r => r.AppointmentId == a.Id), ct), ct);
    }

    /// <summary>
    /// As <see cref="BySessionAsync"/>, for every session at once, weekly or extra, at every branch: the bookings that changes
    /// to their doctors' schedules left without a session and that no session covers now, for the list of sessions with
    /// bookings to handle.
    /// </summary>
    public static async Task<IReadOnlyList<StrandedRow>> MarkedWithoutSessionAsync(HospitalDbContext db, CancellationToken ct)
    {
        var marked = db.Set<AppointmentReminderSent>().Where(r => r.Kind == AppointmentReminder.SessionStranded);
        return await UnscheduledAsync(db, await OpenBookingsAsync(db, a => marked.Any(r => r.AppointmentId == a.Id), ct), ct);
    }

    /// <summary>Those of <paramref name="bookings"/> that their doctors' sessions, weekly or extra, no longer cover.</summary>
    private static async Task<IReadOnlyList<StrandedRow>> UnscheduledAsync(HospitalDbContext db, List<StrandedRow> bookings, CancellationToken ct)
    {
        if (bookings.Count == 0)
        {
            return [];
        }

        var calendar = HospitalCalendar.India;
        var timetable = await TimetableAsync(db, [.. bookings.Select(b => b.Slot.PractitionerId).Distinct()], bookings.Select(b => b.Slot), null, ct);
        return [.. bookings.Where(b => StrandedBookings.Unscheduled(b.Slot, timetable.Sessions, timetable.Exceptions, calendar))];
    }

    /// <summary>
    /// The open bookings starting after <paramref name="from"/> and up to <paramref name="to"/> that their doctors' timetables
    /// leave without the doctor now: the ones the reminder job leaves out of its batch.
    /// </summary>
    public static async Task<HashSet<Guid>> StrandedBetweenAsync(HospitalDbContext db, DateTimeOffset from, DateTimeOffset to, IDoctorDutySource duty, CancellationToken ct)
    {
        var bookings = await db.Set<Appointment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(a => (a.Status == AppointmentStatus.Booked || a.Status == AppointmentStatus.Confirmed) && a.StartsAt > from && a.StartsAt <= to)
            .Select(a => new { a.Id, a.PractitionerId, a.FacilityId, a.StartsAt, a.EndsAt, a.Status, a.ScheduleId })
            .ToListAsync(ct);
        return await StrandedAmongAsync(
            db, [.. bookings.Select(a => (a.Id, new BookedSlot(a.PractitionerId, a.FacilityId, a.StartsAt, a.EndsAt, a.Status, a.ScheduleId)))], duty, ct);
    }

    /// <summary>Those of <paramref name="bookings"/> their doctors' timetables, and their duty from HR, leave without the doctor now.</summary>
    public static async Task<HashSet<Guid>> StrandedAmongAsync(
        HospitalDbContext db, IReadOnlyCollection<(Guid Id, BookedSlot Slot)> bookings, IDoctorDutySource duty, CancellationToken ct)
    {
        if (bookings.Count == 0)
        {
            return [];
        }

        var calendar = HospitalCalendar.India;
        var timetable = await TimetableAsync(db, [.. bookings.Select(b => b.Slot.PractitionerId).Distinct()], bookings.Select(b => b.Slot), duty, ct);
        return [.. bookings.Where(b => timetable.Strands(b.Slot, calendar)).Select(b => b.Id)];
    }

    /// <summary>
    /// Whether the doctor is away for <paramref name="slot"/>, a booking's time just freed: inside a leave or block of theirs,
    /// or no session covers it any more. Such a slot has nobody to offer it to.
    /// </summary>
    public static async Task<bool> WithoutDoctorAsync(HospitalDbContext db, BookedSlot slot, IDoctorDutySource duty, CancellationToken ct)
    {
        var timetable = await TimetableAsync(db, [slot.PractitionerId], [slot], duty, ct);
        return timetable.Strands(slot, HospitalCalendar.India);
    }

    /// <summary>
    /// The <paramref name="doctors"/>' timetables as they are now, over the days of <paramref name="bookings"/>: their weekly
    /// sessions at every branch, and their leave, blocks and extra sessions on those days; with <paramref name="duty"/>, their
    /// duty from HR on those days too (ROS-07).
    /// </summary>
    public static async Task<Timetable> TimetableAsync(
        HospitalDbContext db, IReadOnlyCollection<Guid> doctors, IEnumerable<BookedSlot> bookings, IDoctorDutySource? duty, CancellationToken ct)
    {
        var calendar = HospitalCalendar.India;
        var days = bookings.Select(b => calendar.DateOf(b.StartsAt)).ToList();
        if (days.Count == 0 || doctors.Count == 0)
        {
            return Timetable.Empty;
        }

        var (first, last) = (days.Min(), days.Max());
        var sessions = await db.Set<DoctorSchedule>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(s => doctors.Contains(s.PractitionerId) && s.IsActive)
            .ToListAsync(ct);
        var exceptions = await db.Set<ScheduleException>().AsNoTracking()
            .Where(e => doctors.Contains(e.PractitionerId) && e.FromDate <= last && e.ToDate >= first)
            .ToListAsync(ct);
        return new Timetable(sessions, exceptions, duty is null ? null : await duty.DutyAsync(doctors, first, last, ct));
    }

    /// <summary>
    /// The doctor's open bookings still to come at <paramref name="now"/>, on the local days <paramref name="from"/> to
    /// <paramref name="to"/>, that their duty from HR (ROS-07) leaves without them: in their approved leave, or outside OPD duty
    /// on a day a published roster has them in it. Oldest first, every one.
    /// </summary>
    public static async Task<IReadOnlyList<StrandedRow>> OffDutyAsync(
        HospitalDbContext db, IDoctorDutySource duty, Guid practitionerId, DateOnly from, DateOnly to, DateTimeOffset now, CancellationToken ct)
    {
        var calendar = HospitalCalendar.India;
        var start = calendar.StartOfDay(from);
        var end = calendar.StartOfDay(to.AddDays(1));
        var bookings = await OpenBookingsAsync(db, a => a.PractitionerId == practitionerId && a.StartsAt >= start && a.StartsAt < end && a.StartsAt > now, ct);
        if (bookings.Count == 0)
        {
            return [];
        }

        var duties = await duty.DutyAsync([practitionerId], from, to, ct);
        var doctor = duties.GetValueOrDefault(practitionerId);
        return [.. bookings.Where(b => StrandedBookings.OffDuty(b.Slot, doctor, calendar))];
    }

    /// <summary>The open bookings <paramref name="filter"/> picks, at every branch, with their patients, oldest first, every one.</summary>
    public static async Task<List<StrandedRow>> OpenBookingsAsync(HospitalDbContext db, Expression<Func<Appointment, bool>> filter, CancellationToken ct)
    {
        var rows = await (
                from a in db.Set<Appointment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().Where(filter)
                join p in db.Set<Patient>() on a.PatientId equals p.Id
                where a.Status == AppointmentStatus.Booked || a.Status == AppointmentStatus.Confirmed
                orderby a.StartsAt
                select new { a.Id, a.Number, a.PatientId, a.PractitionerId, p.FullName, p.Phone, a.StartsAt, a.EndsAt, a.Status, a.FacilityId, a.ScheduleId })
            .ToListAsync(ct);

        return [.. rows.Select(r => new StrandedRow(
            new BookedSlot(r.PractitionerId, r.FacilityId, r.StartsAt, r.EndsAt, r.Status, r.ScheduleId),
            new AffectedAppointment(r.Id, r.Number, r.PatientId, r.FullName, Phone.Mask(r.Phone), r.StartsAt, r.Status)))];
    }

    /// <summary>A stranded booking: its slot, as the timetable reads it, and the booking as the desk sees it.</summary>
    internal sealed record StrandedRow(BookedSlot Slot, AffectedAppointment Affected);
}
