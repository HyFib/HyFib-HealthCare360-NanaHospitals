using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// The minutes a working day falls short of its schedule (HR-04), which payroll deducts at the hourly rate for staff paid by the
/// hour: the scheduled minutes not worked once beyond the grace period, plus unpaid leave; nothing on a day off or on duty.
/// </summary>
public sealed class AttendanceShortfallTests
{
    private static readonly DateOnly Monday = new(2026, 9, 21);

    /// <summary>09:00–17:30 with a 30-minute break: 480 net minutes, 10 minutes grace.</summary>
    private static readonly ShiftTimes General = new(new TimeOnly(9, 0), new TimeOnly(17, 30), 30, 10, 240, 420, 30);

    private static DateTime At(int hour, int minute, int day = 0) => Monday.AddDays(day).ToDateTime(new TimeOnly(hour, minute));

    private static AttendanceOutcome Day(
        DayKind kind = DayKind.Working,
        ShiftTimes? shift = null,
        DateTime[]? punches = null,
        decimal leave = 0,
        bool paid = true,
        bool onDuty = false) =>
        AttendanceCalculator.Calculate(new AttendanceDayInput(Monday, kind, shift, punches ?? [], leave, paid, onDuty));

    private static AttendanceOutcome Working(params DateTime[] punches) => Day(shift: General, punches: punches);

    [Theory]
    [InlineData(8, 0)]
    [InlineData(10, 0)]
    [InlineData(11, 11)]
    [InlineData(25, 25)]
    public void Arriving_late_is_short_by_the_minutes_missed_once_beyond_the_grace_period(int minutesLate, int shortfall)
    {
        var outcome = Working(At(9, minutesLate), At(17, 30));

        outcome.ShortfallMinutes.ShouldBe(shortfall);
    }

    [Fact]
    public void Leaving_early_is_short_by_the_minutes_missed()
    {
        // In five minutes early and out an hour early: 425 minutes of the 480 worked.
        var outcome = Working(At(8, 55), At(16, 30));

        outcome.Status.ShouldBe(AttendanceStatus.Present);
        outcome.Flags.HasFlag(AttendanceFlags.EarlyExit).ShouldBeTrue();
        outcome.ShortfallMinutes.ShouldBe(55);
    }

    [Fact]
    public void A_full_day_and_overtime_are_never_short()
    {
        Working(At(8, 55), At(17, 35)).ShortfallMinutes.ShouldBe(0);
        Working(At(8, 55), At(19, 0)).ShortfallMinutes.ShouldBe(0);
    }

    [Fact]
    public void A_half_day_is_short_by_what_it_misses()
    {
        var outcome = Working(At(9, 0), At(14, 0));

        outcome.Status.ShouldBe(AttendanceStatus.HalfDay);
        outcome.ShortfallMinutes.ShouldBe(210);
    }

    [Fact]
    public void An_absent_day_is_short_by_the_whole_shift()
    {
        Working().ShortfallMinutes.ShouldBe(480);
    }

    [Fact]
    public void A_missed_punch_is_short_by_the_whole_shift_until_it_is_regularised()
    {
        var outcome = Working(At(9, 0));

        outcome.Flags.HasFlag(AttendanceFlags.MissingPunch).ShouldBeTrue();
        outcome.ShortfallMinutes.ShouldBe(480);
    }

    [Fact]
    public void Paid_half_day_leave_expects_only_the_other_half()
    {
        Day(shift: General, punches: [At(13, 0), At(17, 30)], leave: 0.5m).ShortfallMinutes.ShouldBe(0);
        Day(shift: General, punches: [At(13, 30), At(17, 30)], leave: 0.5m).ShortfallMinutes.ShouldBe(30);
        Day(shift: General, leave: 0.5m).ShortfallMinutes.ShouldBe(240);
    }

    [Fact]
    public void Unpaid_half_day_leave_is_short_by_the_half_day_as_well()
    {
        Day(shift: General, punches: [At(13, 0), At(17, 30)], leave: 0.5m, paid: false).ShortfallMinutes.ShouldBe(240);
        Day(shift: General, punches: [At(13, 30), At(17, 30)], leave: 0.5m, paid: false).ShortfallMinutes.ShouldBe(270);
        Day(shift: General, leave: 0.5m, paid: false).ShortfallMinutes.ShouldBe(480);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 480)]
    public void A_full_days_leave_is_short_only_when_unpaid(bool paid, int shortfall)
    {
        Day(shift: General, leave: 1m, paid: paid).ShortfallMinutes.ShouldBe(shortfall);
    }

    [Fact]
    public void Days_off_and_on_duty_days_are_never_short()
    {
        Day(DayKind.WeekOff).ShortfallMinutes.ShouldBe(0);
        Day(DayKind.Holiday, punches: [At(10, 0), At(11, 0)]).ShortfallMinutes.ShouldBe(0);
        Day(DayKind.WeekOff, leave: 1m, paid: false).ShortfallMinutes.ShouldBe(0);
        Day(shift: General, onDuty: true).ShortfallMinutes.ShouldBe(0);
    }

    [Fact]
    public void A_day_without_a_shift_is_measured_against_the_full_day_with_no_grace()
    {
        Day().ShortfallMinutes.ShouldBe(420);
        Day(punches: [At(9, 0), At(15, 30)]).ShortfallMinutes.ShouldBe(30);
        Day(punches: [At(9, 0), At(16, 0)]).ShortfallMinutes.ShouldBe(0);

        var fallback = AttendanceThresholds.Default with { FullDayMinutes = 450 };
        AttendanceCalculator.Calculate(new AttendanceDayInput(Monday, DayKind.Working, null, []), fallback).ShortfallMinutes.ShouldBe(450);
    }

    [Fact]
    public void A_day_without_a_shift_is_never_both_short_and_in_overtime()
    {
        // The full day is the schedule both ways: 7 h 30 min is 30 minutes of overtime, and none short.
        var outcome = Day(punches: [At(9, 0), At(16, 30)]);

        (outcome.WorkedMinutes, outcome.OvertimeMinutes, outcome.ShortfallMinutes).ShouldBe((450, 30, 0));
    }

    [Fact]
    public void The_shifts_own_length_is_what_is_expected()
    {
        var night = new ShiftTimes(new TimeOnly(21, 0), new TimeOnly(7, 0), 30, 10, 240, 510, 30);
        var nineHours = new ShiftTimes(new TimeOnly(8, 0), new TimeOnly(17, 30), 30, 10, 240, 480, 30);

        Day(shift: night).ShortfallMinutes.ShouldBe(570);
        Day(shift: nineHours).ShortfallMinutes.ShouldBe(540);
        Day(shift: night, punches: [At(21, 0), At(6, 0, day: 1)]).ShortfallMinutes.ShouldBe(60);
    }

    [Fact]
    public void Half_a_minute_short_is_rounded_up_to_a_minute()
    {
        // 09:00–17:35 less the break is 485 minutes, so half a day's leave leaves 242.5 of them expected.
        var odd = new ShiftTimes(new TimeOnly(9, 0), new TimeOnly(17, 35), 30, 10, 240, 420, 30);

        Day(shift: odd, leave: 0.5m).ShortfallMinutes.ShouldBe(243);
        Day(shift: odd, leave: 0.5m, paid: false).ShortfallMinutes.ShouldBe(485);
    }

    [Fact]
    public void Overtime_marked_on_the_terminal_counts_towards_the_day()
    {
        // Left for a camp at 16:02 with the OT-In key: the day is worked up to it, and short until the return is known.
        List<OvertimeWindow> unclosed = [new(At(16, 2), null)];
        List<OvertimeWindow> closed = [new(At(16, 2), At(20, 10))];

        AttendanceCalculator.Calculate(new AttendanceDayInput(Monday, DayKind.Working, General, [At(7, 55)], OvertimeWindows: unclosed))
            .ShortfallMinutes.ShouldBe(23);
        AttendanceCalculator.Calculate(new AttendanceDayInput(Monday, DayKind.Working, General, [At(7, 55)], OvertimeWindows: closed))
            .ShortfallMinutes.ShouldBe(0);
    }

    [Fact]
    public void The_day_keeps_its_shortfall_and_the_overtime_marked()
    {
        var outcome = AttendanceCalculator.Calculate(
            new AttendanceDayInput(Monday, DayKind.Working, General, [At(9, 25)], OvertimeWindows: [new(At(16, 0), At(18, 0))]));
        var day = new AttendanceDay { Date = Monday };

        day.Apply(outcome, null, HrClock.ToUtc, 3, DateTimeOffset.UnixEpoch).IsSuccess.ShouldBeTrue();

        (outcome.WorkedMinutes, outcome.OvertimeWindowMinutes, outcome.ShortfallMinutes).ShouldBe((485, 120, 0));
        (day.WorkedMinutes, day.OvertimeWindowMinutes, day.ShortfallMinutes).ShouldBe((485, 120, 0));

        var late = AttendanceCalculator.Calculate(new AttendanceDayInput(Monday, DayKind.Working, General, [At(9, 25), At(17, 30)]));
        day.Apply(late, null, HrClock.ToUtc, 2, DateTimeOffset.UnixEpoch).IsSuccess.ShouldBeTrue();
        (day.OvertimeWindowMinutes, day.ShortfallMinutes).ShouldBe((0, 25));
    }
}
