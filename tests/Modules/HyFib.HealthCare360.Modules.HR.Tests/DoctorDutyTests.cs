using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// ROS-07: what HR gives Scheduling of a doctor's time. A shift is its hours on its day (a night runs into the next morning);
/// approved leave is its days, a half day the morning to 13:00 or the afternoon from it (IST is UTC+05:30).
/// </summary>
public sealed class DoctorDutyTests
{
    private static readonly DateOnly Day = new(2026, 12, 7);

    private static DateTimeOffset Ist(DateOnly date, int hour, int minute = 0) => new(date.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromMinutes(330));

    [Fact]
    public void A_day_shift_is_its_hours_on_its_day()
    {
        var duty = DoctorDutySource.Interval(Day, new TimeOnly(9, 0), new TimeOnly(17, 30));

        (duty.Start, duty.End).ShouldBe((Ist(Day, 9), Ist(Day, 17, 30)));
    }

    [Fact]
    public void A_night_shift_runs_into_the_next_morning()
    {
        var duty = DoctorDutySource.Interval(Day, new TimeOnly(21, 0), new TimeOnly(7, 0));

        (duty.Start, duty.End).ShouldBe((Ist(Day, 21), Ist(Day.AddDays(1), 7)));
        duty.Covers(Ist(Day.AddDays(1), 2), Ist(Day.AddDays(1), 2, 15)).ShouldBeTrue();
    }

    [Fact]
    public void Leave_of_whole_days_runs_from_the_first_midnight_to_the_midnight_after_the_last()
    {
        var leave = DoctorDutySource.LeaveInterval(Leave(Day, LeaveSession.FirstHalf, Day.AddDays(1), LeaveSession.SecondHalf))!.Value;

        (leave.Start, leave.End).ShouldBe((Ist(Day, 0), Ist(Day.AddDays(2), 0)));
    }

    [Fact]
    public void A_half_day_is_the_morning_or_the_afternoon()
    {
        var morning = DoctorDutySource.LeaveInterval(Leave(Day, LeaveSession.FirstHalf, Day, LeaveSession.FirstHalf))!.Value;
        var afternoon = DoctorDutySource.LeaveInterval(Leave(Day, LeaveSession.SecondHalf, Day, LeaveSession.SecondHalf))!.Value;

        (morning.Start, morning.End).ShouldBe((Ist(Day, 0), Ist(Day, 13)));
        (afternoon.Start, afternoon.End).ShouldBe((Ist(Day, 13), Ist(Day.AddDays(1), 0)));
        afternoon.Overlaps(Ist(Day, 10), Ist(Day, 10, 15)).ShouldBeFalse();
    }

    [Fact]
    public void Leave_that_covers_no_time_is_none()
    {
        DoctorDutySource.LeaveInterval(Leave(Day, LeaveSession.SecondHalf, Day, LeaveSession.FirstHalf)).ShouldBeNull();
    }

    private static LeaveRequest Leave(DateOnly from, LeaveSession fromSession, DateOnly to, LeaveSession toSession) =>
        new() { FromDate = from, FromSession = fromSession, ToDate = to, ToSession = toSession, Status = ApprovalStatus.Approved };
}
