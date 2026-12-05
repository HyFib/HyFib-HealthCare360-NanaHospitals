using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Scheduling.Domain;

/// <summary>
/// A booking's doctor, branch, time, status and the weekly session it was taken from (null: an extra session's), as a
/// schedule change reads it.
/// </summary>
public readonly record struct BookedSlot(
    Guid PractitionerId,
    Guid FacilityId,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    AppointmentStatus Status,
    Guid? ScheduleId = null)
{
    /// <summary>Booked or confirmed: the patient still expects to be seen at that time.</summary>
    public bool IsOpen => Status is AppointmentStatus.Booked or AppointmentStatus.Confirmed;
}

/// <summary>A doctor's weekly sessions and dated leave, blocks and extra sessions as they are now (one doctor's or several).</summary>
/// <param name="Duty">The doctors' duty from HR (ROS-07), when read: a booking in their approved leave, or outside OPD duty on a rostered day, is stranded too.</param>
public sealed record Timetable(
    IReadOnlyCollection<DoctorSchedule> Sessions, IReadOnlyCollection<ScheduleException> Exceptions, IReadOnlyDictionary<Guid, DoctorDuty>? Duty = null)
{
    public static Timetable Empty { get; } = new([], []);

    /// <summary>Whether the timetable leaves the open booking without its doctor (<see cref="StrandedBookings"/>).</summary>
    public bool Strands(BookedSlot booking, HospitalCalendar calendar) =>
        StrandedBookings.OnLeave(booking, Exceptions, calendar) || StrandedBookings.Unscheduled(booking, Sessions, Exceptions, calendar)
        || StrandedBookings.OffDuty(booking, Duty?.GetValueOrDefault(booking.PractitionerId), calendar);
}

/// <summary>
/// The bookings a doctor's schedule leaves without the doctor ("stranded", PMS-01): open (booked or confirmed), and either
/// inside a leave or block of the doctor's (its dates and hours, at a branch it applies to), or without a session: no
/// weekly session of the doctor's at its branch, nor an extra session, covers its day and hours any more, whichever it was
/// taken from (a weekly session deleted, shortened, moved to another day, ended or turned off; an extra session withdrawn,
/// cut or moved; or a session that covered it for a while since). Read from the schedule as it is now, so a booking is
/// stranded no longer once the leave is withdrawn or shortened, a session covers it again, or the booking is moved or
/// cancelled. Nothing is moved to another doctor: the patient of each one still to come is told, once each time it becomes
/// stranded; the front office lists every one, its time passed or not, until it is rebooked or cancelled (<see cref="Of{T}"/>);
/// and the reminder job sends none a reminder while it is stranded (<see cref="ReminderPolicy"/>).
/// </summary>
public static class StrandedBookings
{
    /// <summary>Whether the doctor's duty from HR (ROS-07) leaves the open booking without them: in their approved leave, or outside OPD duty on a rostered day.</summary>
    public static bool OffDuty(BookedSlot booking, DoctorDuty? duty, HospitalCalendar calendar) =>
        booking.IsOpen && duty is not null && !duty.Allows(booking.FacilityId, calendar.DateOf(booking.StartsAt), booking.StartsAt, booking.EndsAt);

    /// <summary>Whether one of <paramref name="exceptions"/> (a leave or a block of the booking's doctor) takes the open booking away.</summary>
    public static bool OnLeave(BookedSlot booking, IEnumerable<ScheduleException> exceptions, HospitalCalendar calendar) =>
        booking.IsOpen && exceptions.Any(e => e.PractitionerId == booking.PractitionerId
                                              && e.Blocks(calendar.DateOf(booking.StartsAt), calendar.TimeOf(booking.StartsAt), calendar.TimeOf(booking.EndsAt), booking.FacilityId));

    /// <summary>
    /// Whether the open booking has no session any more: none of the doctor's weekly <paramref name="sessions"/> at its
    /// branch, nor an extra session among <paramref name="exceptions"/>, covers its day and hours. Whatever it was taken from,
    /// a weekly session or an extra session (<see cref="BookedSlot.ScheduleId"/> null), the patient expects the doctor then:
    /// a booking an extra session gave is stranded once that session is withdrawn or cut off it, as a weekly session's is.
    /// </summary>
    public static bool Unscheduled(BookedSlot booking, IEnumerable<DoctorSchedule> sessions, IEnumerable<ScheduleException> exceptions, HospitalCalendar calendar)
    {
        if (!booking.IsOpen)
        {
            return false;
        }

        var date = calendar.DateOf(booking.StartsAt);
        var start = calendar.TimeOf(booking.StartsAt);
        var end = calendar.TimeOf(booking.EndsAt);
        return !sessions.Any(s => s.PractitionerId == booking.PractitionerId && s.FacilityId == booking.FacilityId && s.AppliesOn(date)
                                  && s.StartTime <= start && end <= s.EndTime)
               && !exceptions.Any(e => e.PractitionerId == booking.PractitionerId && e.IsCompleteExtraSession && e.Covers(date)
                                       && e.AppliesTo(booking.FacilityId) && e.StartTime <= start && end <= e.EndTime);
    }

    /// <summary>
    /// Whether the patient of a stranded booking is still to be told: its time has not come. One whose time has passed stays on
    /// the front office's list, for a new appointment, but a message about it would come too late.
    /// </summary>
    public static bool StillToCome(BookedSlot booking, DateTimeOffset now) => booking.StartsAt > now;

    /// <summary>
    /// Every booking of <paramref name="bookings"/> that <paramref name="exception"/> takes away, its time passed or not, in
    /// the order of their times: those whose time has passed first, the oldest first, then those to come, the soonest first.
    /// </summary>
    public static IReadOnlyList<T> Of<T>(ScheduleException exception, IEnumerable<T> bookings, Func<T, BookedSlot> slot, HospitalCalendar calendar) =>
        [.. bookings.Where(b => OnLeave(slot(b), [exception], calendar)).OrderBy(b => slot(b).StartsAt)];
}
