using HyFib.HealthCare360.Modules.Scheduling.Domain;
using static HyFib.HealthCare360.Modules.Scheduling.Tests.TestSchedules;

namespace HyFib.HealthCare360.Modules.Scheduling.Tests;

/// <summary>
/// The bookings a doctor's schedule leaves without the doctor ("stranded"): inside a leave or block, or without a session,
/// no weekly or extra session covering them any more, whichever they were taken from. The front office's list shows every
/// one of them, with no cap, its time passed or not, until each is rebooked or cancelled; the patients of those still to
/// come are told; and the reminder job sends none of them a reminder. All read the schedule as it is now, so a booking the
/// leave no longer covers, once withdrawn or shortened, or one a session covers again, is stranded no longer.
/// </summary>
public sealed class StrandedBookingsTests
{
    private static readonly DateTimeOffset Now = Ist(Monday.AddDays(-7), 9);

    private static readonly ScheduleException WeekOfLeave = Absence(ScheduleExceptionType.Leave, Monday, Monday.AddDays(5));

    private static readonly Guid MondayMorningId = Guid.CreateVersion7();

    [Fact]
    public void Every_booking_in_the_leave_is_stranded_however_many_there_are_in_the_order_of_their_times()
    {
        // Ten days of a busy doctor's clinic, 60 a day: more than the 500 the list used to stop at.
        var leave = Absence(ScheduleExceptionType.Leave, Monday, Monday.AddDays(9));
        var bookings = Enumerable.Range(0, 10)
            .SelectMany(day => Enumerable.Range(0, 60).Select(slot => Booking(Monday.AddDays(day), 8 + (slot / 6), slot % 6 * 10)))
            .Reverse()
            .ToList();

        var stranded = StrandedBookings.Of(leave, bookings, b => b, Calendar);

        stranded.Count.ShouldBe(600);
        stranded.Select(b => b.StartsAt).ShouldBeInOrder(SortDirection.Ascending);
    }

    [Theory]
    [InlineData(AppointmentStatus.Rescheduled)]
    [InlineData(AppointmentStatus.Cancelled)]
    [InlineData(AppointmentStatus.CheckedIn)]
    [InlineData(AppointmentStatus.NoShow)]
    public void A_booking_rebooked_cancelled_or_already_seen_is_stranded_no_longer(AppointmentStatus status)
    {
        StrandedBookings.OnLeave(Booking(Tuesday, 10, status: status), [WeekOfLeave], Calendar).ShouldBeFalse();
        StrandedBookings.OnLeave(Booking(Tuesday, 10, status: AppointmentStatus.Confirmed), [WeekOfLeave], Calendar).ShouldBeTrue();
    }

    /// <summary>
    /// The doctor off sick today: the morning's bookings nobody rebooked stay on the front office's list once their time has
    /// passed, the oldest first, until each is rebooked or cancelled; their patients are no longer told, a message coming too late.
    /// </summary>
    [Fact]
    public void A_booking_whose_time_has_passed_stays_listed_until_it_is_rebooked_or_cancelled_but_is_not_told()
    {
        var today = Absence(ScheduleExceptionType.Leave, Tuesday, Tuesday);
        var (nine, ten, noon) = (Booking(Tuesday, 9), Booking(Tuesday, 10), Booking(Tuesday, 12));
        var at = Ist(Tuesday, 11);

        StrandedBookings.Of(today, [noon, ten, nine], b => b, Calendar).ShouldBe([nine, ten, noon]);
        StrandedBookings.StillToCome(nine, at).ShouldBeFalse();
        StrandedBookings.StillToCome(ten, at).ShouldBeFalse();
        StrandedBookings.StillToCome(noon, at).ShouldBeTrue();
        StrandedBookings.OnLeave(ten with { Status = AppointmentStatus.Cancelled }, [today], Calendar).ShouldBeFalse("cancelled, it leaves the list");
    }

    [Fact]
    public void Leave_withdrawn_or_shortened_strands_the_bookings_it_no_longer_covers_no_longer()
    {
        var friday = Booking(Monday.AddDays(4), 10);
        var shortened = Absence(ScheduleExceptionType.Leave, Monday, Tuesday);

        StrandedBookings.OnLeave(friday, [WeekOfLeave], Calendar).ShouldBeTrue();
        StrandedBookings.OnLeave(friday, [shortened], Calendar).ShouldBeFalse("shortened to Monday and Tuesday");
        StrandedBookings.OnLeave(friday, [], Calendar).ShouldBeFalse("withdrawn");
        StrandedBookings.OnLeave(Booking(Tuesday, 10), [shortened], Calendar).ShouldBeTrue();
    }

    [Fact]
    public void A_block_takes_away_only_its_hours_at_its_branch_and_only_the_doctors_own_bookings()
    {
        var surgery = Absence(ScheduleExceptionType.Block, Monday, Monday, new TimeOnly(10, 0), new TimeOnly(11, 0), facility: Facility);

        StrandedBookings.OnLeave(Booking(Monday, 10, 30), [surgery], Calendar).ShouldBeTrue();
        StrandedBookings.OnLeave(Booking(Monday, 11), [surgery], Calendar).ShouldBeFalse("the block ends at 11:00");
        StrandedBookings.OnLeave(Booking(Monday, 10, 30, facility: OtherFacility), [surgery], Calendar).ShouldBeFalse("another branch");
        StrandedBookings.OnLeave(Booking(Monday, 10, 30, doctor: Guid.CreateVersion7()), [WeekOfLeave], Calendar).ShouldBeFalse("another doctor");
        StrandedBookings.OnLeave(Booking(Monday, 10, 30), [ExtraSession(Monday, new TimeOnly(10, 0), new TimeOnly(12, 0))], Calendar)
            .ShouldBeFalse("an extra session takes nothing away");
    }

    /// <summary>
    /// The doctor's Monday morning session deleted, or cut to end at 11:00: the bookings taken from it that no session covers
    /// any more are stranded, as a leave's are, and their patients told and listed the same way.
    /// </summary>
    [Fact]
    public void A_session_deleted_or_shortened_strands_the_bookings_no_session_covers_any_more()
    {
        var session = Session(new TimeOnly(9, 0), new TimeOnly(13, 0));
        var shortened = Session(new TimeOnly(9, 0), new TimeOnly(11, 0));
        var (early, late) = (Booking(Monday, 9, schedule: MondayMorningId), Booking(Monday, 12, schedule: MondayMorningId));

        StrandedBookings.Unscheduled(late, [session], [], Calendar).ShouldBeFalse("the session covers it");
        StrandedBookings.Unscheduled(late, [], [], Calendar).ShouldBeTrue("the session deleted");
        StrandedBookings.Unscheduled(late, [shortened], [], Calendar).ShouldBeTrue("the session now ends at 11:00");
        StrandedBookings.Unscheduled(early, [shortened], [], Calendar).ShouldBeFalse("still inside the shortened session");
    }

    [Fact]
    public void A_booking_another_session_or_an_extra_session_covers_still_has_its_doctor()
    {
        var booking = Booking(Monday, 12, schedule: MondayMorningId);
        var afternoonFromNoon = Session(new TimeOnly(12, 0), new TimeOnly(16, 0));
        var atAnotherBranch = Session(new TimeOnly(12, 0), new TimeOnly(16, 0), facility: OtherFacility);
        var ended = Session(new TimeOnly(9, 0), new TimeOnly(13, 0));
        ended.EffectiveTo = Monday.AddDays(-1);

        StrandedBookings.Unscheduled(booking, [afternoonFromNoon], [], Calendar).ShouldBeFalse("the doctor's session from noon covers it");
        StrandedBookings.Unscheduled(booking, [atAnotherBranch], [], Calendar).ShouldBeTrue("the doctor is at another branch then");
        StrandedBookings.Unscheduled(booking, [ended], [], Calendar).ShouldBeTrue("the session ended the day before");
        StrandedBookings.Unscheduled(booking, [], [ExtraSession(Monday, new TimeOnly(11, 0), new TimeOnly(13, 0))], Calendar)
            .ShouldBeFalse("an extra session that day covers it");
    }

    /// <summary>
    /// A booking an extra session gave (no weekly session) has its doctor while that extra session, or any other session,
    /// covers it; withdrawn or cut off it, the booking is stranded as a weekly session's would be. One not open never is.
    /// </summary>
    [Fact]
    public void A_booking_from_an_extra_session_is_left_without_a_session_once_no_session_covers_it()
    {
        var fromExtra = Booking(Monday, 12);
        var extra = ExtraSession(Monday, new TimeOnly(11, 0), new TimeOnly(13, 0));
        var cut = ExtraSession(Monday, new TimeOnly(11, 0), new TimeOnly(12, 0));

        StrandedBookings.Unscheduled(fromExtra, [], [extra], Calendar).ShouldBeFalse("its extra session covers it");
        StrandedBookings.Unscheduled(fromExtra, [], [], Calendar).ShouldBeTrue("the extra session withdrawn");
        StrandedBookings.Unscheduled(fromExtra, [], [cut], Calendar).ShouldBeTrue("the extra session now ends at noon");
        StrandedBookings.Unscheduled(fromExtra, [Session(new TimeOnly(12, 0), new TimeOnly(16, 0))], [], Calendar)
            .ShouldBeFalse("a weekly session of the doctor's covers it");
        StrandedBookings.Unscheduled(fromExtra with { Status = AppointmentStatus.Cancelled }, [], [], Calendar).ShouldBeFalse("cancelled");
        StrandedBookings.Unscheduled(Booking(Monday, 12, status: AppointmentStatus.Cancelled, schedule: MondayMorningId), [], [], Calendar).ShouldBeFalse();
    }

    [Fact]
    public void The_timetable_strands_a_booking_inside_a_leave_or_without_a_session()
    {
        var session = Session(new TimeOnly(9, 0), new TimeOnly(13, 0));
        var booking = Booking(Monday, 10, schedule: session.Id);

        new Timetable([session], []).Strands(booking, Calendar).ShouldBeFalse();
        new Timetable([session], [WeekOfLeave]).Strands(booking, Calendar).ShouldBeTrue("on leave");
        new Timetable([], []).Strands(booking, Calendar).ShouldBeTrue("no session");
        Timetable.Empty.Strands(Booking(Monday, 10), Calendar).ShouldBeTrue("an extra session's booking, its extra session gone");
        new Timetable([], [ExtraSession(Monday, new TimeOnly(9, 0), new TimeOnly(11, 0))]).Strands(Booking(Monday, 10), Calendar)
            .ShouldBeFalse("an extra session's booking that the extra session still covers");
    }

    private static BookedSlot Booking(
        DateOnly day, int hour, int minute = 0, AppointmentStatus status = AppointmentStatus.Booked, Guid? facility = null, Guid? doctor = null, Guid? schedule = null) =>
        new(doctor ?? Doctor, facility ?? Facility, Ist(day, hour, minute), Ist(day, hour, minute).AddMinutes(15), status, schedule);
}
