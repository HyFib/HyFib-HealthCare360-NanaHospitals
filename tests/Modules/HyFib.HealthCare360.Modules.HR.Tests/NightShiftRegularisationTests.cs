using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// A missed out-punch corrected with the out-time only: the day's shift decides which morning it is. A night shift's 07:00
/// out-punch is the next morning's, inside the night's window, so the corrected night is worked, not absent.
/// </summary>
public sealed class NightShiftRegularisationTests
{
    private static readonly ShiftTimes Night = new(new TimeOnly(21, 0), new TimeOnly(7, 0), 30, 10, 240, 510, 30);
    private static readonly ShiftTimes Morning = new(new TimeOnly(7, 0), new TimeOnly(14, 0), 15, 10, 180, 360, 30);
    private static readonly DateOnly Day = new(2026, 11, 10);

    private static AttendanceRegularisation Approved(TimeOnly? inTime, TimeOnly? outTime) => new()
    {
        Date = Day,
        Kind = RegularisationKind.MissedPunch,
        RequestedIn = inTime,
        RequestedOut = outTime,
        Status = ApprovalStatus.Approved,
    };

    private static DateTime At(DateOnly date, int hour, int minute = 0) => date.ToDateTime(new TimeOnly(hour, minute));

    [Fact]
    public void A_night_shifts_missed_out_punch_is_on_the_next_morning() =>
        Approved(null, new TimeOnly(7, 0)).RequestedPunches(Night).ShouldBe([At(Day.AddDays(1), 7)]);

    [Fact]
    public void A_night_shifts_out_time_before_midnight_stays_on_the_day() =>
        Approved(null, new TimeOnly(23, 30)).RequestedPunches(Night).ShouldBe([At(Day, 23, 30)]);

    [Fact]
    public void A_day_shifts_out_time_stays_on_the_day() =>
        Approved(null, new TimeOnly(14, 0)).RequestedPunches(Morning).ShouldBe([At(Day, 14)]);

    [Fact]
    public void Without_a_shift_the_out_time_is_on_the_day() =>
        Approved(null, new TimeOnly(7, 0)).RequestedPunches(null).ShouldBe([At(Day, 7)]);

    [Fact]
    public void With_an_in_time_an_out_time_at_or_before_it_is_on_the_next_day_as_before() =>
        Approved(new TimeOnly(21, 0), new TimeOnly(7, 0)).RequestedPunches(Night).ShouldBe([At(Day, 21), At(Day.AddDays(1), 7)]);

    [Fact]
    public void The_corrected_night_is_worked()
    {
        // The terminal has the 21:00 in-punch; the 07:00 out-punch the next morning was missed and corrected with the out-time
        // only. Both fall in the night's window (17:00 to 13:00 the next day): ten hours less the 30-minute break is 570 minutes,
        // a full day (510).
        List<AttendanceDayPlan> plans = [new(Day.AddDays(-1), null), new(Day, Night), new(Day.AddDays(1), null)];
        var punches = Approved(null, new TimeOnly(7, 0)).RequestedPunches(Night).Append(At(Day, 21));

        var allocated = PunchAllocator.Allocate(plans, punches);
        var outcome = AttendanceCalculator.Calculate(new AttendanceDayInput(Day, DayKind.Working, Night, allocated[Day], IsRegularised: true));

        (outcome.Status, outcome.WorkedMinutes, outcome.PresentDays, outcome.AbsentDays).ShouldBe((AttendanceStatus.Present, 570, 1m, 0m));
    }
}
