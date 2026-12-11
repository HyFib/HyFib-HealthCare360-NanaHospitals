using System.Globalization;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// Worked time and overtime with the terminal's overtime keys (HR-04): worked time is the union of the regular span and the
/// overtime windows, so the evening at home before a night's call-in is not counted and a window inside the duty is not counted
/// twice; work on a day off is overtime however short; and a day without overtime windows comes out exactly as before.
/// </summary>
public sealed class AttendanceOvertimeTests
{
    private static readonly DateOnly Monday = new(2026, 9, 21);

    /// <summary>09:00–17:30 with a 30-minute break: 480 net minutes, 10 minutes grace.</summary>
    private static readonly ShiftTimes General = new(new TimeOnly(9, 0), new TimeOnly(17, 30), 30, 10, 240, 420, 30);

    /// <summary>21:00–07:00 with a 30-minute break: 570 net minutes.</summary>
    private static readonly ShiftTimes Night = new(new TimeOnly(21, 0), new TimeOnly(7, 0), 30, 10, 240, 510, 30);

    private static readonly ShiftTimes Morning = new(new TimeOnly(7, 0), new TimeOnly(14, 0), 0, 10, 210, 360, 30);
    private static readonly ShiftTimes Evening = new(new TimeOnly(14, 0), new TimeOnly(21, 0), 0, 10, 210, 360, 30);

    private static DateTime At(int hour, int minute, int day = 0) => Monday.AddDays(day).ToDateTime(new TimeOnly(hour, minute));

    private static DayPunch Punch(int hour, int minute, int day = 0) => new(At(hour, minute, day), PunchKind.Regular);

    private static DayPunch OtIn(int hour, int minute, int day = 0) => new(At(hour, minute, day), PunchKind.OvertimeStart);

    private static DayPunch OtOut(int hour, int minute, int day = 0) => new(At(hour, minute, day), PunchKind.OvertimeEnd);

    /// <summary>The day's punches read into regular punches and overtime windows, as the computation reads them, and calculated.</summary>
    private static AttendanceOutcome Day(DayKind kind, ShiftTimes? shift, params DayPunch[] punches)
    {
        var (regular, windows) = OvertimeWindows.Pair(punches);
        return AttendanceCalculator.Calculate(new AttendanceDayInput(Monday, kind, shift, regular, OvertimeWindows: windows));
    }

    private static AttendanceOutcome Working(params DayPunch[] punches) => Day(DayKind.Working, General, punches);

    [Fact]
    public void Duty_running_on_into_overtime_is_worked_from_the_in_punch_to_the_ot_out()
    {
        // An end-of-shift camp: in 07:55, OT-In 16:02 on leaving for it, OT-Out 20:10 on the way back.
        var outcome = Working(Punch(7, 55), OtIn(16, 2), OtOut(20, 10));

        outcome.Status.ShouldBe(AttendanceStatus.Present);
        (outcome.FirstIn, outcome.LastOut).ShouldBe((At(7, 55), At(20, 10)));
        outcome.WorkedMinutes.ShouldBe(705);
        outcome.OvertimeMinutes.ShouldBe(225);
        outcome.OvertimeWindowMinutes.ShouldBe(248);
        outcome.ShortfallMinutes.ShouldBe(0);
        outcome.Flags.ShouldBe(AttendanceFlags.OvertimeWindow | AttendanceFlags.Overtime);
    }

    [Fact]
    public void A_call_in_from_home_counts_the_duty_and_the_call_in_but_not_the_evening_between()
    {
        // In 08:00, out 16:00, called in at 21:00 and back at 01:00: 8 hours and 4 hours less the break, not the 17 hours from
        // 08:00 to 01:00.
        var outcome = Working(Punch(8, 0), Punch(16, 0), OtIn(21, 0), OtOut(1, 0, day: 1));

        outcome.WorkedMinutes.ShouldBe(690);
        outcome.OvertimeMinutes.ShouldBe(210);
        outcome.OvertimeWindowMinutes.ShouldBe(240);
        (outcome.FirstIn, outcome.LastOut).ShouldBe((At(8, 0), At(1, 0, day: 1)));
        outcome.Flags.ShouldBe(AttendanceFlags.OvertimeWindow | AttendanceFlags.Overtime);
    }

    [Fact]
    public void A_call_in_closed_by_another_key_or_a_corrected_return_time_still_leaves_out_the_evening_between()
    {
        // The return pressed on the in key (or the OT-In left unclosed and its return time regularised): the regular punch at
        // 01:00 closes the window, and begins no span with the day's duty.
        var outcome = Working(Punch(8, 0), Punch(16, 0), OtIn(21, 0), Punch(1, 0, day: 1));

        outcome.WorkedMinutes.ShouldBe(690);
        outcome.OvertimeMinutes.ShouldBe(210);
        outcome.OvertimeWindowMinutes.ShouldBe(240);
        outcome.Flags.ShouldBe(AttendanceFlags.OvertimeWindow | AttendanceFlags.Overtime);
    }

    [Fact]
    public void A_one_hour_call_in_on_a_week_off_is_an_hour_of_overtime_where_it_used_to_earn_none()
    {
        // An X-ray call-in on a Sunday off: the day stays a week off, and its hour is overtime.
        var sunday = new DateOnly(2026, 11, 22);
        var (regular, windows) = OvertimeWindows.Pair(
            [new(sunday.ToDateTime(new TimeOnly(10, 40)), PunchKind.OvertimeStart), new(sunday.ToDateTime(new TimeOnly(11, 40)), PunchKind.OvertimeEnd)]);

        var outcome = AttendanceCalculator.Calculate(new AttendanceDayInput(sunday, DayKind.WeekOff, null, regular, OvertimeWindows: windows));

        (outcome.Status, outcome.OffDays, outcome.PresentDays, outcome.AbsentDays).ShouldBe((AttendanceStatus.WeekOff, 1m, 0m, 0m));
        (outcome.WorkedMinutes, outcome.OvertimeMinutes, outcome.OvertimeWindowMinutes, outcome.ShortfallMinutes).ShouldBe((60, 60, 60, 0));

        // Overtime, but not a day's work on a day off: the month's tally does not count the call-in as a duty.
        outcome.Flags.ShouldBe(AttendanceFlags.Overtime | AttendanceFlags.OvertimeWindow);
        ShiftTally.Worked(new TalliedDay(Guid.NewGuid(), outcome.PresentDays, outcome.Flags)).ShouldBeFalse();
    }

    [Fact]
    public void A_short_visit_on_a_holiday_now_earns_its_overtime_instead_of_nothing()
    {
        // The regular keys alike: an hour on a holiday was a holiday with no overtime before.
        var outcome = AttendanceCalculator.Calculate(new AttendanceDayInput(Monday, DayKind.Holiday, null, [At(10, 0), At(11, 0)]));

        (outcome.Status, outcome.OffDays, outcome.OvertimeMinutes).ShouldBe((AttendanceStatus.Holiday, 1m, 60));
        outcome.Flags.ShouldBe(AttendanceFlags.Overtime);
    }

    [Fact]
    public void Less_than_the_overtime_threshold_on_a_day_off_is_still_nothing()
    {
        var outcome = Day(DayKind.WeekOff, null, Punch(10, 0), Punch(10, 20));

        (outcome.Status, outcome.WorkedMinutes, outcome.OvertimeMinutes).ShouldBe((AttendanceStatus.WeekOff, 20, 0));
        outcome.Flags.ShouldBe(AttendanceFlags.None);
    }

    [Fact]
    public void Half_a_day_or_more_of_overtime_on_a_day_off_is_present_and_all_overtime_with_no_break_taken_off()
    {
        var outcome = Day(DayKind.Holiday, Night, OtIn(9, 0), OtOut(15, 0));

        (outcome.Status, outcome.PresentDays, outcome.OffDays).ShouldBe((AttendanceStatus.Present, 1m, 0m));
        (outcome.WorkedMinutes, outcome.OvertimeMinutes, outcome.OvertimeWindowMinutes).ShouldBe((360, 360, 360));
        outcome.Flags.ShouldBe(AttendanceFlags.WorkedOnOffDay | AttendanceFlags.Overtime | AttendanceFlags.OvertimeWindow);
    }

    [Fact]
    public void An_overtime_window_inside_the_duty_adds_nothing_to_the_time_worked()
    {
        // Out on a patient transfer from 11:00 to 13:00 within the day's duty: 08:55 to 17:35 is worked once.
        var outcome = Working(Punch(8, 55), OtIn(11, 0), OtOut(13, 0), Punch(17, 35));

        outcome.WorkedMinutes.ShouldBe(Working(Punch(8, 55), Punch(17, 35)).WorkedMinutes);
        outcome.WorkedMinutes.ShouldBe(490);
        outcome.OvertimeMinutes.ShouldBe(0);
        outcome.OvertimeWindowMinutes.ShouldBe(120);
        outcome.Flags.ShouldBe(AttendanceFlags.OvertimeWindow);
    }

    [Fact]
    public void Overlapping_windows_are_counted_once()
    {
        List<OvertimeWindow> windows = [new(At(16, 0), At(20, 0)), new(At(18, 0), At(21, 0))];

        var outcome = AttendanceCalculator.Calculate(new AttendanceDayInput(Monday, DayKind.WeekOff, null, [], OvertimeWindows: windows));

        (outcome.WorkedMinutes, outcome.OvertimeMinutes, outcome.OvertimeWindowMinutes).ShouldBe((300, 300, 300));
    }

    [Fact]
    public void An_unclosed_ot_in_counts_the_duty_before_it_but_no_overtime_until_its_return_is_corrected()
    {
        var outcome = Working(Punch(7, 55), OtIn(16, 2));

        outcome.Status.ShouldBe(AttendanceStatus.Present);
        (outcome.FirstIn, outcome.LastOut).ShouldBe((At(7, 55), At(16, 2)));
        outcome.WorkedMinutes.ShouldBe(457);
        outcome.OvertimeMinutes.ShouldBe(0);
        outcome.OvertimeWindowMinutes.ShouldBe(0);
        outcome.Flags.HasFlag(AttendanceFlags.OvertimeUnclosed).ShouldBeTrue();
        outcome.Flags.HasFlag(AttendanceFlags.OvertimeWindow).ShouldBeFalse();
        outcome.Flags.HasFlag(AttendanceFlags.MissingPunch).ShouldBeFalse();
    }

    [Fact]
    public void A_corrected_return_time_closes_the_ot_in_and_its_overtime_counts()
    {
        var outcome = Working(Punch(7, 55), OtIn(16, 2), Punch(20, 10));

        (outcome.WorkedMinutes, outcome.OvertimeMinutes, outcome.OvertimeWindowMinutes).ShouldBe((705, 225, 248));
        outcome.Flags.ShouldBe(AttendanceFlags.OvertimeWindow | AttendanceFlags.Overtime);
    }

    [Fact]
    public void An_ot_in_alone_is_a_missed_punch_and_unclosed()
    {
        var outcome = Day(DayKind.WeekOff, null, OtIn(21, 0));

        (outcome.Status, outcome.WorkedMinutes, outcome.OvertimeMinutes).ShouldBe((AttendanceStatus.WeekOff, 0, 0));
        (outcome.FirstIn, outcome.LastOut).ShouldBe((At(21, 0), (DateTime?)null));
        outcome.Flags.ShouldBe(AttendanceFlags.MissingPunch | AttendanceFlags.OvertimeUnclosed);
    }

    [Fact]
    public void An_ot_out_pressed_going_home_after_the_out_punch_counts_the_time_stayed_on_and_flags_the_start_for_the_approvers()
    {
        // The end is marked and the start is not: the overtime is taken to begin at the out-punch, and the day says so.
        var outcome = Working(Punch(8, 55), Punch(17, 35), OtOut(19, 30));

        (outcome.WorkedMinutes, outcome.OvertimeMinutes, outcome.OvertimeWindowMinutes).ShouldBe((605, 125, 115));
        (outcome.FirstIn, outcome.LastOut).ShouldBe((At(8, 55), At(19, 30)));
        outcome.Flags.ShouldBe(AttendanceFlags.OvertimeWindow | AttendanceFlags.OvertimeStartInferred | AttendanceFlags.Overtime);

        // With OT-In pressed, nothing is inferred.
        Working(Punch(8, 55), OtIn(17, 35), OtOut(19, 30)).Flags.HasFlag(AttendanceFlags.OvertimeStartInferred).ShouldBeFalse();
    }

    [Fact]
    public void Keys_pressed_twice_change_nothing()
    {
        // The in-punch pressed twice is still one arrival (in when the overtime began), and the OT keys pressed twice are one window.
        var outcome = Working(Punch(7, 55), Punch(7, 58), OtIn(16, 2), OtIn(16, 5), OtOut(20, 10), OtOut(20, 12));

        outcome.ShouldBe(Working(Punch(7, 55), OtIn(16, 2), OtOut(20, 10)));
    }

    [Fact]
    public void A_night_shifts_overtime_after_its_morning_out_punch_is_overtime_on_the_night()
    {
        // Night 21:00–07:00, stayed on for a transfer, OT-Out at 09:15: ten hours on duty and 2 h 15 of overtime.
        var outcome = Day(DayKind.Working, Night, Punch(20, 55), Punch(7, 0, day: 1), OtOut(9, 15, day: 1));

        (outcome.WorkedMinutes, outcome.OvertimeMinutes, outcome.OvertimeWindowMinutes).ShouldBe((710, 140, 135));
        outcome.LastOut.ShouldBe(At(9, 15, day: 1));
    }

    [Fact]
    public void A_nights_call_in_on_a_week_off_is_overtime_on_the_week_off_and_the_next_shift_keeps_its_arrival()
    {
        // A nurse who rotates through mornings, evenings and nights, off on Monday, is called in for the night and starts a
        // morning shift on Tuesday. Read from every punch, the call-in would make Monday a night shift worked, ending with
        // Tuesday's arrival; read from the regular punches, Monday has no shift and the call-in is overtime worked on the
        // week off.
        ShiftChoice morning = new(Guid.NewGuid(), Morning), evening = new(Guid.NewGuid(), Evening), night = new(Guid.NewGuid(), Night);
        List<CalendarDay> calendar = [new(Monday, DayKind.WeekOff, null, IsRostered: false), new(Monday.AddDays(1), DayKind.Working, null, IsRostered: false)];
        DayPunch[] punches = [OtIn(21, 0), OtOut(5, 0, day: 1), Punch(6, 55, day: 1), Punch(14, 5, day: 1)];

        AttendanceService.PlanDays(calendar, [morning, evening, night], [.. punches.Select(p => p.At)], [])
            .Plans[0].Shift.ShouldBe(night);

        var (plans, all) = AttendanceService.PlanDays(calendar, [morning, evening, night], punches, []);
        plans[0].Shift.ShouldBeNull();
        plans[1].Shift.ShouldBe(morning);

        var days = OvertimeWindows.AttachOpenEnds(PunchAllocator.Allocate([.. plans.Select(p => p.Plan)], all, p => p.At));
        days[Monday].ShouldBe([OtIn(21, 0), OtOut(5, 0, day: 1)]);
        days[Monday.AddDays(1)].ShouldBe([Punch(6, 55, day: 1), Punch(14, 5, day: 1)]);

        var (regular, windows) = OvertimeWindows.Pair(days[Monday]);
        var off = AttendanceCalculator.Calculate(new AttendanceDayInput(Monday, DayKind.WeekOff, null, regular, OvertimeWindows: windows));
        (off.Status, off.WorkedMinutes, off.OvertimeMinutes).ShouldBe((AttendanceStatus.Present, 480, 480));
        off.Flags.ShouldBe(AttendanceFlags.WorkedOnOffDay | AttendanceFlags.Overtime | AttendanceFlags.OvertimeWindow);
    }

    [Fact]
    public void A_regularised_return_time_closes_an_ot_in_left_unclosed_the_night_before()
    {
        // Called in at 21:00 after the day's duty and back at 01:00 without pressing OT-Out; the correction gives the out-time
        // only, which the day's shift puts on the next morning, in no day's punch window.
        var general = new ShiftChoice(Guid.NewGuid(), General);
        List<CalendarDay> calendar = [new(Monday, DayKind.Working, general, IsRostered: false), new(Monday.AddDays(1), DayKind.Working, general, IsRostered: false)];
        DayPunch[] punches = [Punch(8, 0), Punch(16, 0), OtIn(21, 0)];
        var correction = new AttendanceRegularisation
        {
            Date = Monday,
            Kind = RegularisationKind.MissedPunch,
            RequestedOut = new TimeOnly(1, 0),
            Status = ApprovalStatus.Approved,
        };

        AttendanceOutcome Compute(IReadOnlyList<AttendanceRegularisation> approved)
        {
            var (plans, all) = AttendanceService.PlanDays(calendar, [], punches, approved);
            var days = OvertimeWindows.AttachOpenEnds(PunchAllocator.Allocate([.. plans.Select(p => p.Plan)], all, p => p.At));
            var (regular, windows) = OvertimeWindows.Pair(days[Monday]);
            return AttendanceCalculator.Calculate(
                new AttendanceDayInput(Monday, DayKind.Working, General, regular, IsRegularised: approved.Count > 0, OvertimeWindows: windows));
        }

        var unclosed = Compute([]);
        (unclosed.WorkedMinutes, unclosed.OvertimeMinutes).ShouldBe((450, 0));
        unclosed.Flags.HasFlag(AttendanceFlags.OvertimeUnclosed).ShouldBeTrue();

        var corrected = Compute([correction]);
        (corrected.WorkedMinutes, corrected.OvertimeMinutes, corrected.OvertimeWindowMinutes).ShouldBe((690, 210, 240));
        corrected.Flags.ShouldBe(AttendanceFlags.Regularised | AttendanceFlags.OvertimeWindow | AttendanceFlags.Overtime);
    }

    [Fact]
    public void Without_overtime_windows_a_day_comes_out_exactly_as_it_did_before_them()
    {
        var random = new Random(20261206);
        ShiftTimes?[] shifts = [General, Night, Morning, ShiftTimes.Combine([Morning, Evening]), null];
        var offDaysNowPaid = 0;
        for (var n = 0; n < 3000; n++)
        {
            var punches = Enumerable.Range(0, random.Next(6))
                .Select(_ => Monday.ToDateTime(TimeOnly.MinValue).AddSeconds(random.Next(-6 * 3600, 36 * 3600)))
                .ToList();
            var input = new AttendanceDayInput(
                Monday,
                (DayKind)random.Next(3),
                shifts[random.Next(shifts.Length)],
                punches,
                LeaveDays: random.Next(4) switch { 0 => 0.5m, 1 => 1m, _ => 0m },
                LeaveIsPaid: random.Next(2) == 0,
                IsOnDuty: random.Next(12) == 0,
                IsRegularised: random.Next(5) == 0);

            // The one change: a short spell of work on a day off, below a half day, now earns its overtime.
            var expected = Before(input);
            var threshold = input.Shift?.OvertimeThresholdMinutes ?? AttendanceThresholds.Default.OvertimeThresholdMinutes;
            if (expected.OffDays == 1 && expected.WorkedMinutes > 0 && expected.WorkedMinutes >= threshold)
            {
                expected = expected with
                {
                    OvertimeMinutes = expected.WorkedMinutes,
                    Flags = expected.Flags | AttendanceFlags.Overtime,
                };
                offDaysNowPaid++;
            }

            var outcome = AttendanceCalculator.Calculate(input);
            (outcome with { ShortfallMinutes = 0 }).ShouldBe(expected, Describe(input));
            AttendanceCalculator.Calculate(input with { OvertimeWindows = [] }).ShouldBe(outcome, Describe(input));
        }

        offDaysNowPaid.ShouldBeGreaterThan(0);
    }

    private static string Describe(AttendanceDayInput input) => string.Create(
        CultureInfo.InvariantCulture,
        $"{input.DayKind}, shift {input.Shift?.Start}-{input.Shift?.End}, punches [{string.Join(", ", input.Punches.Select(p => p.ToString("dd HH:mm:ss", CultureInfo.InvariantCulture)))}], leave {input.LeaveDays} paid {input.LeaveIsPaid}, on duty {input.IsOnDuty}");

    /// <summary>The daily rules as they were before overtime windows were read, kept unchanged for the comparison.</summary>
    private static AttendanceOutcome Before(AttendanceDayInput input)
    {
        var thresholds = input.Shift is { } s
            ? new AttendanceThresholds(s.HalfDayMinutes, s.FullDayMinutes, s.OvertimeThresholdMinutes)
            : AttendanceThresholds.Default;

        var punches = input.Punches.Order().ToList();
        DateTime? firstIn = punches.Count > 0 ? punches[0] : null;
        DateTime? lastOut = punches.Count > 1 ? punches[^1] : null;
        var flags = input.IsRegularised ? AttendanceFlags.Regularised : AttendanceFlags.None;
        if (punches.Count == 1)
        {
            flags |= AttendanceFlags.MissingPunch;
        }

        var worked = firstIn is { } i && lastOut is { } o
            ? Math.Max(0, (int)(o - i).TotalMinutes - (input.Shift?.BreakMinutes ?? 0))
            : 0;

        AttendanceOutcome Outcome(AttendanceStatus status, decimal present = 0, decimal paidLeave = 0, decimal unpaidLeave = 0, decimal off = 0, int overtime = 0) =>
            new(status, firstIn, lastOut, worked, 0, 0, overtime, present, paidLeave, unpaidLeave, 0, off, flags);

        if (input.IsOnDuty)
        {
            return Outcome(AttendanceStatus.OnDuty, present: 1);
        }

        var leave = Math.Clamp(input.LeaveDays, 0m, 1m);
        if (leave >= 1)
        {
            return input.LeaveIsPaid ? Outcome(AttendanceStatus.Leave, paidLeave: 1) : Outcome(AttendanceStatus.Leave, unpaidLeave: 1);
        }

        if (input.DayKind != DayKind.Working)
        {
            if (worked >= thresholds.HalfDayMinutes)
            {
                var overtime = worked >= thresholds.OvertimeThresholdMinutes ? worked : 0;
                flags |= AttendanceFlags.WorkedOnOffDay | (overtime > 0 ? AttendanceFlags.Overtime : AttendanceFlags.None);
                return Outcome(AttendanceStatus.Present, present: 1, overtime: overtime);
            }

            return Outcome(input.DayKind == DayKind.Holiday ? AttendanceStatus.Holiday : AttendanceStatus.WeekOff, off: 1);
        }

        if (input.Shift is null)
        {
            flags |= AttendanceFlags.Unrostered;
        }

        var halfLeave = leave > 0;
        var paidLeave = halfLeave && input.LeaveIsPaid ? leave : 0;
        var unpaidLeave = halfLeave && !input.LeaveIsPaid ? leave : 0;

        AttendanceStatus status;
        decimal present;
        if (halfLeave)
        {
            (status, present) = worked >= thresholds.HalfDayMinutes ? (AttendanceStatus.HalfDay, 1 - leave) : (AttendanceStatus.Leave, 0m);
        }
        else
        {
            (status, present) = worked >= thresholds.FullDayMinutes ? (AttendanceStatus.Present, 1m)
                : worked >= thresholds.HalfDayMinutes ? (AttendanceStatus.HalfDay, 0.5m)
                : (AttendanceStatus.Absent, 0m);
        }

        var late = 0;
        var early = 0;
        var overtimeMinutes = 0;
        if (input.Shift is { } shift && present > 0)
        {
            if (!halfLeave && firstIn is { } arrival)
            {
                var start = shift.StartOn(input.Date);
                if (arrival > start.AddMinutes(shift.GraceMinutes))
                {
                    late = (int)(arrival - start).TotalMinutes;
                    flags |= AttendanceFlags.Late;
                }
            }

            if (!halfLeave && lastOut is { } departure)
            {
                var end = shift.EndOn(input.Date);
                if (departure < end.AddMinutes(-shift.GraceMinutes))
                {
                    early = (int)(end - departure).TotalMinutes;
                    flags |= AttendanceFlags.EarlyExit;
                }
            }
        }

        if (present > 0)
        {
            var scheduled = input.Shift?.NetMinutes ?? thresholds.FullDayMinutes;
            var extra = worked - scheduled;
            if (extra >= thresholds.OvertimeThresholdMinutes && extra > 0)
            {
                overtimeMinutes = extra;
                flags |= AttendanceFlags.Overtime;
            }
        }

        var absent = 1 - present - paidLeave - unpaidLeave;
        return new AttendanceOutcome(status, firstIn, lastOut, worked, late, early, overtimeMinutes, present, paidLeave, unpaidLeave, absent, 0, flags);
    }
}
