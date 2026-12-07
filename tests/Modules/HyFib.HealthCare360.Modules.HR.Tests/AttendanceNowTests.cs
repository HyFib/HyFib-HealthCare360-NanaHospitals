using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

public sealed class AttendanceNowTests
{
    private static readonly DateOnly Today = new(2026, 12, 5);

    private static readonly ShiftChoice Morning = new(Guid.NewGuid(), new(new TimeOnly(7, 0), new TimeOnly(14, 0), 0, 10, 210, 360, 30));
    private static readonly ShiftChoice Night = new(Guid.NewGuid(), new(new TimeOnly(21, 0), new TimeOnly(7, 0), 30, 10, 270, 540, 30));

    private static readonly Dictionary<DateOnly, decimal> NoLeave = [];
    private static readonly HashSet<DateOnly> NoOnDuty = [];

    private static DateTime At(int day, int hour, int minute) => Today.AddDays(day).ToDateTime(new TimeOnly(hour, minute));

    private static PlannedDay Day(int day, ShiftChoice? shift, DayKind kind = DayKind.Working, bool detected = false) =>
        new(Today.AddDays(day), kind, shift, detected);

    /// <summary>Yesterday, today and tomorrow on the same shift.</summary>
    private static List<PlannedDay> Days(ShiftChoice? shift) => [Day(-1, shift), Day(0, shift), Day(1, shift)];

    /// <summary>The board from punches pressed on keys with no meaning of their own (every key but the two overtime keys).</summary>
    private static LiveAttendance Now(DateTime now, IReadOnlyList<PlannedDay> plans, params DateTime[] punches) =>
        AttendanceNow.At(now, plans, punches.Select(Punch), NoLeave, NoOnDuty);

    /// <summary>The board from punches whose keys are known (the overtime keys among them).</summary>
    private static LiveAttendance Keyed(DateTime now, IReadOnlyList<PlannedDay> plans, params DayPunch[] punches) =>
        AttendanceNow.At(now, plans, punches, NoLeave, NoOnDuty);

    private static DayPunch Punch(DateTime at) => new(at, PunchKind.Regular);

    private static DayPunch OtIn(DateTime at) => new(at, PunchKind.OvertimeStart);

    private static DayPunch OtOut(DateTime at) => new(at, PunchKind.OvertimeEnd);

    [Fact]
    public void Overtime_on_the_premises_is_in_until_the_ot_out_and_then_left()
    {
        // Stayed on after the morning shift: in at 06:55, OT-In at 14:05, OT-Out at 18:00 going home.
        Keyed(At(0, 16, 0), Days(Morning), Punch(At(0, 6, 55)), OtIn(At(0, 14, 5))).Status.ShouldBe(LiveStatus.In);

        var left = Keyed(At(0, 18, 30), Days(Morning), Punch(At(0, 6, 55)), OtIn(At(0, 14, 5)), OtOut(At(0, 18, 0)));
        left.Status.ShouldBe(LiveStatus.Left);
        (left.LastPunch, left.PunchCount, left.EarlyExitMinutes).ShouldBe((At(0, 18, 0), 3, 0));

        // Read without their keys, the same punches say the opposite: the reason the board reads the keys.
        Now(At(0, 18, 30), Days(Morning), At(0, 6, 55), At(0, 14, 5), At(0, 18, 0)).Status.ShouldBe(LiveStatus.In);
    }

    [Fact]
    public void A_call_in_after_the_days_duty_is_in_and_stays_on_its_day_past_midnight()
    {
        DayPunch[] calledIn = [Punch(At(0, 6, 55)), Punch(At(0, 14, 5)), OtIn(At(0, 21, 0))];

        Keyed(At(0, 22, 0), Days(Morning), calledIn).ShouldSatisfyAllConditions(
            live => live.Status.ShouldBe(LiveStatus.In),
            live => live.Date.ShouldBe(Today));
        Keyed(At(1, 1, 0), Days(Morning), calledIn).ShouldSatisfyAllConditions(
            live => live.Status.ShouldBe(LiveStatus.In),
            live => live.Date.ShouldBe(Today));

        // Back at 01:30: the call-in is over, and tomorrow's morning shift is expected.
        var after = Keyed(At(1, 2, 0), Days(Morning), [.. calledIn, OtOut(At(1, 1, 30))]);
        (after.Date, after.Status).ShouldBe((Today.AddDays(1), LiveStatus.Expected));
    }

    [Fact]
    public void An_ot_out_with_no_ot_in_after_the_out_punch_has_left()
    {
        var live = Keyed(At(0, 18, 30), Days(Morning), Punch(At(0, 6, 55)), Punch(At(0, 14, 5)), OtOut(At(0, 18, 0)));

        live.Status.ShouldBe(LiveStatus.Left);
    }

    [Fact]
    public void Back_from_an_overtime_job_on_another_key_then_out_at_the_shifts_end_has_left()
    {
        // Out on an overtime job at 10:00 (OT-In), back at 12:00 on a regular key by habit, out at 14:05.
        DayPunch[] punches = [Punch(At(0, 6, 55)), OtIn(At(0, 10, 0)), Punch(At(0, 12, 0)), Punch(At(0, 14, 5))];

        Keyed(At(0, 11, 0), Days(Morning), punches).Status.ShouldBe(LiveStatus.In);

        var left = Keyed(At(0, 15, 0), Days(Morning), punches);
        (left.Status, left.LastPunch, left.EarlyExitMinutes).ShouldBe((LiveStatus.Left, At(0, 14, 5), 0));
    }

    [Fact]
    public void An_ot_in_never_closed_gives_way_to_the_next_days_arrival()
    {
        // Called in at 21:00 and the OT-Out forgotten: the next morning's in-punch moves the board on to that day.
        DayPunch[] punches = [Punch(At(0, 6, 55)), Punch(At(0, 14, 5)), OtIn(At(0, 21, 0)), Punch(At(1, 6, 50))];

        Keyed(At(1, 6, 0), Days(Morning), punches).ShouldSatisfyAllConditions(
            live => live.Date.ShouldBe(Today),
            live => live.Status.ShouldBe(LiveStatus.In));

        var arrived = Keyed(At(1, 8, 0), Days(Morning), punches);
        (arrived.Date, arrived.Status, arrived.FirstIn).ShouldBe((Today.AddDays(1), LiveStatus.In, At(1, 6, 50)));
    }

    [Fact]
    public void A_call_in_on_a_week_off_is_in_while_it_runs()
    {
        List<PlannedDay> weekOff = [Day(-1, Morning), Day(0, null, DayKind.WeekOff), Day(1, Morning)];

        Keyed(At(0, 10, 30), weekOff, OtIn(At(0, 10, 0))).Status.ShouldBe(LiveStatus.In);
        Keyed(At(0, 11, 30), weekOff, OtIn(At(0, 10, 0)), OtOut(At(0, 11, 0))).Status.ShouldBe(LiveStatus.Left);
    }

    [Fact]
    public void A_morning_shift_is_expected_until_its_grace_then_late_then_absent()
    {
        Now(At(0, 6, 30), Days(Morning)).Status.ShouldBe(LiveStatus.Expected);
        Now(At(0, 7, 10), Days(Morning)).Status.ShouldBe(LiveStatus.Expected);

        var late = Now(At(0, 7, 30), Days(Morning));
        late.Status.ShouldBe(LiveStatus.Late);
        late.LateMinutes.ShouldBe(30);

        Now(At(0, 15, 0), Days(Morning)).Status.ShouldBe(LiveStatus.Absent);
    }

    [Fact]
    public void A_punch_is_in_and_a_second_has_left()
    {
        var arrived = Now(At(0, 10, 0), Days(Morning), At(0, 6, 55));
        arrived.ShouldBe(new LiveAttendance(Today, DayKind.Working, LiveStatus.In, Morning, false, At(0, 6, 55), At(0, 6, 55), 1, 0, 0, 0));

        var left = Now(At(0, 15, 0), Days(Morning), At(0, 6, 55), At(0, 14, 5));
        left.Status.ShouldBe(LiveStatus.Left);
        left.LastPunch.ShouldBe(At(0, 14, 5));
        left.EarlyExitMinutes.ShouldBe(0);
    }

    [Fact]
    public void Late_arrival_and_early_exit_are_counted_past_the_grace_period()
    {
        Now(At(0, 9, 0), Days(Morning), At(0, 7, 8)).LateMinutes.ShouldBe(0);
        Now(At(0, 9, 0), Days(Morning), At(0, 7, 25)).LateMinutes.ShouldBe(25);

        var early = Now(At(0, 13, 0), Days(Morning), At(0, 7, 0), At(0, 12, 0));
        early.Status.ShouldBe(LiveStatus.Left);
        early.EarlyExitMinutes.ShouldBe(120);
    }

    [Fact]
    public void A_punch_pressed_twice_counts_once_and_a_break_counts_out_and_in()
    {
        Now(At(0, 9, 0), Days(Morning), At(0, 6, 55), At(0, 6, 58)).Status.ShouldBe(LiveStatus.In);

        var back = Now(At(0, 12, 0), Days(Morning), At(0, 7, 0), At(0, 11, 0), At(0, 11, 30));
        back.Status.ShouldBe(LiveStatus.In);
        back.PunchCount.ShouldBe(3);
        back.LastPunch.ShouldBe(At(0, 11, 30));
    }

    [Fact]
    public void A_night_shift_still_running_after_midnight_is_shown_on_last_nights_date()
    {
        var onDuty = Now(At(0, 3, 0), Days(Night), At(-1, 20, 55));

        onDuty.Date.ShouldBe(Today.AddDays(-1));
        onDuty.Status.ShouldBe(LiveStatus.In);
        onDuty.Shift.ShouldBe(Night);
    }

    [Fact]
    public void A_night_shift_that_never_came_is_late_through_the_night_and_absent_after()
    {
        var missing = Now(At(0, 2, 0), Days(Night));
        missing.Date.ShouldBe(Today.AddDays(-1));
        missing.Status.ShouldBe(LiveStatus.Late);

        var gone = Now(At(0, 9, 0), [Day(-1, Night), Day(0, null, DayKind.WeekOff), Day(1, Night)]);
        gone.Date.ShouldBe(Today.AddDays(-1));
        gone.Status.ShouldBe(LiveStatus.Absent);
    }

    [Fact]
    public void After_a_night_the_day_off_shows_once_the_nights_window_closes()
    {
        List<PlannedDay> plans = [Day(-1, Night), Day(0, null, DayKind.WeekOff), Day(1, Night)];
        DayPunch[] punches = [Punch(At(-1, 20, 55)), Punch(At(0, 7, 5))];

        var relieved = AttendanceNow.At(At(0, 8, 0), plans, punches, NoLeave, NoOnDuty);
        relieved.Date.ShouldBe(Today.AddDays(-1));
        relieved.Status.ShouldBe(LiveStatus.Left);

        var resting = AttendanceNow.At(At(0, 14, 0), plans, punches, NoLeave, NoOnDuty);
        resting.Date.ShouldBe(Today);
        resting.Status.ShouldBe(LiveStatus.Off);
    }

    [Fact]
    public void Work_on_a_day_off_is_in_and_the_day_stays_a_day_off()
    {
        List<PlannedDay> plans = [Day(-1, null, DayKind.WeekOff), Day(0, null, DayKind.WeekOff), Day(1, Morning)];

        var worked = Now(At(0, 11, 0), plans, At(0, 9, 0));

        worked.Status.ShouldBe(LiveStatus.In);
        worked.Kind.ShouldBe(DayKind.WeekOff);
    }

    [Fact]
    public void Leave_and_on_duty_are_shown_unless_the_employee_punched()
    {
        var leave = new Dictionary<DateOnly, decimal> { [Today] = 1m };
        var onDuty = new HashSet<DateOnly> { Today };

        AttendanceNow.At(At(0, 10, 0), Days(Morning), [], leave, NoOnDuty).Status.ShouldBe(LiveStatus.OnLeave);
        AttendanceNow.At(At(0, 10, 0), Days(Morning), [Punch(At(0, 7, 0))], leave, NoOnDuty).Status.ShouldBe(LiveStatus.In);
        AttendanceNow.At(At(0, 10, 0), Days(Morning), [], NoLeave, onDuty).Status.ShouldBe(LiveStatus.OnDuty);
    }

    [Fact]
    public void A_day_without_a_shift_is_no_shift_until_a_punch_comes()
    {
        Now(At(0, 10, 0), Days(null)).Status.ShouldBe(LiveStatus.NoShift);
        Now(At(0, 10, 0), Days(null), At(0, 9, 30)).Status.ShouldBe(LiveStatus.In);
    }

    [Fact]
    public void A_shift_read_from_the_punches_is_marked_as_such()
    {
        List<PlannedDay> plans = [Day(-1, null), Day(0, Morning, detected: true), Day(1, null)];

        var live = Now(At(0, 9, 0), plans, At(0, 6, 50));

        live.Shift.ShouldBe(Morning);
        live.IsDetected.ShouldBeTrue();
    }

    [Fact]
    public void Punches_after_the_moment_are_not_read()
    {
        Now(At(0, 10, 0), Days(Morning), At(0, 6, 55), At(0, 14, 0)).Status.ShouldBe(LiveStatus.In);
    }
}
