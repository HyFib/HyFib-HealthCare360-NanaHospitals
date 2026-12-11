using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// The terminal's overtime keys (HR-04): OT-In (state 4) and OT-Out (state 5) read into overtime windows, the other keys read as
/// punches always were, and an overtime that runs past its day's punch window keeping the punch that ends it.
/// </summary>
public sealed class OvertimeWindowsTests
{
    private static readonly DateOnly Day = new(2026, 9, 21);

    /// <summary>09:00–17:30: its punch window is 05:00 to 23:30.</summary>
    private static readonly ShiftTimes General = new(new TimeOnly(9, 0), new TimeOnly(17, 30), 30, 10, 240, 420, 30);

    /// <summary>07:00–14:00: its punch window is 03:00 to 20:00.</summary>
    private static readonly ShiftTimes Morning = new(new TimeOnly(7, 0), new TimeOnly(14, 0), 0, 10, 210, 360, 30);

    private static DateTime At(int hour, int minute, int day = 0) => Day.AddDays(day).ToDateTime(new TimeOnly(hour, minute));

    private static DayPunch Punch(int hour, int minute, int day = 0) => new(At(hour, minute, day), PunchKind.Regular);

    private static DayPunch OtIn(int hour, int minute, int day = 0) => new(At(hour, minute, day), PunchKind.OvertimeStart);

    private static DayPunch OtOut(int hour, int minute, int day = 0) => new(At(hour, minute, day), PunchKind.OvertimeEnd);

    private static OvertimeWindow Window(DateTime start, DateTime? end) => new(start, end);

    /// <summary>A window an orphan OT-Out closed: its start is the punch before it, not a press of OT-In.</summary>
    private static OvertimeWindow Inferred(DateTime start, DateTime end) => new(start, end, StartInferred: true);

    private static IReadOnlyDictionary<DateOnly, IReadOnlyList<DayPunch>> Attach(IReadOnlyList<AttendanceDayPlan> days, params DayPunch[] punches) =>
        OvertimeWindows.AttachOpenEnds(PunchAllocator.Allocate(days, punches, p => p.At));

    [Theory]
    [InlineData(4, PunchKind.OvertimeStart)]
    [InlineData(5, PunchKind.OvertimeEnd)]
    [InlineData(0, PunchKind.Regular)]
    [InlineData(1, PunchKind.Regular)]
    [InlineData(2, PunchKind.Regular)]
    [InlineData(3, PunchKind.Regular)]
    [InlineData(255, PunchKind.Regular)]
    [InlineData(null, PunchKind.Regular)]
    public void Only_the_overtime_keys_have_a_meaning_of_their_own(int? statusCode, PunchKind kind) =>
        OvertimeWindows.KindOf(statusCode).ShouldBe(kind);

    [Fact]
    public void An_ot_in_and_an_ot_out_are_one_window_across_midnight()
    {
        var (regular, windows) = OvertimeWindows.Pair([OtIn(21, 0), OtOut(1, 0, day: 1)]);

        regular.ShouldBeEmpty();
        windows.ShouldBe([Window(At(21, 0), At(1, 0, day: 1))]);
        windows[0].Minutes.ShouldBe(240);
        windows[0].IsClosed.ShouldBeTrue();
    }

    [Fact]
    public void Punches_are_read_in_time_order_whatever_order_they_come_in()
    {
        var (regular, windows) = OvertimeWindows.Pair([OtOut(1, 0, day: 1), Punch(16, 0), OtIn(21, 0), Punch(8, 0)]);

        regular.ShouldBe([At(8, 0), At(16, 0)]);
        windows.ShouldBe([Window(At(21, 0), At(1, 0, day: 1))]);
    }

    [Fact]
    public void A_second_ot_in_within_ten_minutes_is_the_key_pressed_again()
    {
        var (_, windows) = OvertimeWindows.Pair([OtIn(16, 2), OtIn(16, 9), OtOut(20, 10)]);

        windows.ShouldBe([Window(At(16, 2), At(20, 10))]);
    }

    [Fact]
    public void Presses_each_within_ten_minutes_of_the_one_before_are_one_press()
    {
        var (_, windows) = OvertimeWindows.Pair([OtIn(16, 0), OtIn(16, 8), OtIn(16, 16), OtOut(20, 0)]);

        windows.ShouldBe([Window(At(16, 0), At(20, 0))]);
    }

    [Fact]
    public void A_later_ot_in_closes_the_open_window_and_opens_another()
    {
        var (_, windows) = OvertimeWindows.Pair([OtIn(16, 0), OtIn(18, 0), OtOut(20, 0)]);

        windows.ShouldBe([Window(At(16, 0), At(18, 0)), Window(At(18, 0), At(20, 0))]);
    }

    [Fact]
    public void An_orphan_ot_out_closes_a_window_from_the_punch_before_it()
    {
        // Stayed on after the out-punch and pressed OT-Out going home.
        var (regular, windows) = OvertimeWindows.Pair([Punch(8, 55), Punch(17, 35), OtOut(19, 30)]);

        regular.ShouldBe([At(8, 55), At(17, 35)]);
        windows.ShouldBe([Inferred(At(17, 35), At(19, 30))]);
        windows[0].StartInferred.ShouldBeTrue();
    }

    [Fact]
    public void An_orphan_ot_out_after_a_closed_window_begins_at_that_windows_end()
    {
        var (_, windows) = OvertimeWindows.Pair([OtIn(16, 0), OtOut(18, 0), OtOut(19, 0)]);

        windows.ShouldBe([Window(At(16, 0), At(18, 0)), Inferred(At(18, 0), At(19, 0))]);
    }

    [Fact]
    public void An_ot_out_as_the_days_first_punch_has_nothing_to_close_and_is_a_regular_punch()
    {
        var (regular, windows) = OvertimeWindows.Pair([OtOut(7, 0), OtOut(7, 4), Punch(15, 0)]);

        regular.ShouldBe([At(7, 0), At(15, 0)]);
        windows.ShouldBeEmpty();
    }

    [Fact]
    public void An_ot_out_pressed_again_within_ten_minutes_is_ignored()
    {
        var (regular, windows) = OvertimeWindows.Pair([OtIn(16, 2), OtOut(20, 10), OtOut(20, 14)]);

        regular.ShouldBeEmpty();
        windows.ShouldBe([Window(At(16, 2), At(20, 10))]);
    }

    [Fact]
    public void A_regular_punch_closes_the_open_window_and_is_a_regular_punch_too()
    {
        // Back from the camp, the in key pressed by habit (or the return time corrected).
        var (regular, windows) = OvertimeWindows.Pair([Punch(7, 55), OtIn(16, 2), Punch(20, 10)]);

        regular.ShouldBe([At(7, 55), At(20, 10)]);
        windows.ShouldBe([Window(At(16, 2), At(20, 10))]);
    }

    [Fact]
    public void An_ot_in_with_nothing_after_it_is_unclosed_and_worth_no_minutes()
    {
        var (regular, windows) = OvertimeWindows.Pair([Punch(7, 55), OtIn(16, 2)]);

        regular.ShouldBe([At(7, 55)]);
        windows.ShouldBe([Window(At(16, 2), null)]);
        windows[0].IsClosed.ShouldBeFalse();
        windows[0].Minutes.ShouldBe(0);
    }

    [Fact]
    public void Regular_punches_pressed_twice_are_both_kept_as_they_always_were()
    {
        var (regular, windows) = OvertimeWindows.Pair([Punch(8, 0), Punch(8, 3), Punch(17, 35)]);

        regular.ShouldBe([At(8, 0), At(8, 3), At(17, 35)]);
        windows.ShouldBeEmpty();
    }

    [Fact]
    public void At_the_same_moment_a_window_is_closed_before_the_next_opens()
    {
        // OT-Out at 21:00 ends the first window, the OT-In at 21:00 begins the next, however the punches are listed.
        var (_, windows) = OvertimeWindows.Pair([OtIn(21, 0), OtOut(21, 0), OtIn(18, 0)]);

        windows.ShouldBe([Window(At(18, 0), At(21, 0)), Window(At(21, 0), null)]);
    }

    [Fact]
    public void An_ot_out_outside_every_window_ends_the_overtime_begun_the_evening_before()
    {
        // 01:30 is after the first day's window (to 23:30) and before the next day's (from 05:00).
        var days = Attach([new(Day, General), new(Day.AddDays(1), General)], Punch(8, 55), Punch(17, 35), OtIn(21, 0), OtOut(1, 30, day: 1));

        days[Day].ShouldBe([Punch(8, 55), Punch(17, 35), OtIn(21, 0), OtOut(1, 30, day: 1)]);
        days[Day.AddDays(1)].ShouldBeEmpty();
    }

    [Fact]
    public void An_ot_out_in_the_next_days_window_goes_back_to_the_day_the_overtime_began()
    {
        // The next day is a week off: its window is its calendar day, so 01:30 falls in it, as its first punch.
        var days = Attach([new(Day, General), new(Day.AddDays(1), null)], Punch(8, 55), Punch(17, 35), OtIn(21, 0), OtOut(1, 30, day: 1));

        days[Day].ShouldBe([Punch(8, 55), Punch(17, 35), OtIn(21, 0), OtOut(1, 30, day: 1)]);
        days[Day.AddDays(1)].ShouldBeEmpty();
    }

    [Fact]
    public void The_next_mornings_in_punch_is_never_taken_and_the_overtime_stays_unclosed()
    {
        var days = Attach(
            [new(Day, General), new(Day.AddDays(1), General)],
            Punch(8, 55), Punch(17, 35), OtIn(21, 0), Punch(8, 58, day: 1), Punch(17, 31, day: 1));

        days[Day].ShouldBe([Punch(8, 55), Punch(17, 35), OtIn(21, 0)]);
        days[Day.AddDays(1)].ShouldBe([Punch(8, 58, day: 1), Punch(17, 31, day: 1)]);
        OvertimeWindows.Pair(days[Day]).Windows.ShouldBe([Window(At(21, 0), null)]);
    }

    [Fact]
    public void An_end_more_than_sixteen_hours_after_the_ot_in_is_not_its_end()
    {
        // 23:45 is outside both days' windows; 15 h 45 after an OT-In it ends it, 17 h 45 after one it does not.
        List<AttendanceDayPlan> plans = [new(Day, General), new(Day.AddDays(1), General)];

        var within = Attach(plans, OtIn(8, 0), OtOut(23, 45));
        var beyond = Attach(plans, OtIn(6, 0), OtOut(23, 45));

        within[Day].ShouldBe([OtIn(8, 0), OtOut(23, 45)]);
        beyond[Day].ShouldBe([OtIn(6, 0)]);
        beyond[Day.AddDays(1)].ShouldBeEmpty();
    }

    [Fact]
    public void An_ot_in_outside_every_window_belongs_to_the_day_of_its_date()
    {
        // A call-in at 21:00 after a morning shift whose window ended at 20:00, back at 01:30; and one at 01:00 the next night,
        // before that day's window opens at 03:00, which is that day's overtime.
        var days = Attach(
            [new(Day, Morning), new(Day.AddDays(1), Morning)],
            Punch(6, 55), Punch(14, 5), OtIn(21, 0), OtOut(1, 30, day: 1), OtIn(2, 10, day: 1), OtOut(2, 50, day: 1), Punch(6, 58, day: 1), Punch(14, 2, day: 1));

        days[Day].ShouldBe([Punch(6, 55), Punch(14, 5), OtIn(21, 0), OtOut(1, 30, day: 1)]);
        days[Day.AddDays(1)].ShouldBe([OtIn(2, 10, day: 1), OtOut(2, 50, day: 1), Punch(6, 58, day: 1), Punch(14, 2, day: 1)]);
    }

    [Fact]
    public void Another_days_ot_in_begins_that_days_overtime_and_is_not_taken()
    {
        var days = Attach([new(Day, General), new(Day.AddDays(1), null)], OtIn(21, 0), OtIn(10, 0, day: 1), OtOut(11, 0, day: 1));

        days[Day].ShouldBe([OtIn(21, 0)]);
        days[Day.AddDays(1)].ShouldBe([OtIn(10, 0, day: 1), OtOut(11, 0, day: 1)]);
    }

    [Fact]
    public void Days_whose_overtime_closes_among_their_own_punches_keep_them_as_allocated()
    {
        List<AttendanceDayPlan> plans = [new(Day, General), new(Day.AddDays(1), General)];
        DayPunch[] punches = [Punch(8, 55), OtIn(17, 35), OtOut(20, 10), Punch(8, 58, day: 1), Punch(17, 31, day: 1)];

        var days = Attach(plans, punches);

        days[Day].ShouldBe([Punch(8, 55), OtIn(17, 35), OtOut(20, 10)]);
        days[Day.AddDays(1)].ShouldBe([Punch(8, 58, day: 1), Punch(17, 31, day: 1)]);
    }
}
