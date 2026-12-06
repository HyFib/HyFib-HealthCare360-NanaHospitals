namespace HyFib.HealthCare360.Modules.HR.Domain;

public enum DayKind
{
    Working = 0,
    WeekOff,
    Holiday,
}

/// <summary>
/// Worked-minute thresholds used when no shift is rostered (unrostered day or work on a day off). Without a shift, the full day
/// is also the day's schedule: overtime is counted beyond it and hours short below it.
/// </summary>
public sealed record AttendanceThresholds(int HalfDayMinutes, int FullDayMinutes, int OvertimeThresholdMinutes)
{
    /// <summary>4 hours for a half day and 7 hours for a full day, as in most Indian hospital HR policies.</summary>
    public static AttendanceThresholds Default { get; } = new(240, 420, 30);
}

/// <summary>
/// Everything known about one employee-day. Punches are local (IST) wall-clock times already allocated to this day: its
/// regular punches, read first in and last out.
/// </summary>
/// <param name="OvertimeWindows">
/// The overtime the employee marked on the day with the terminal's overtime keys (<see cref="Domain.OvertimeWindows.Pair"/>).
/// Without any, the day is computed from its punches exactly as it was before overtime windows were read.
/// </param>
public sealed record AttendanceDayInput(
    DateOnly Date,
    DayKind DayKind,
    ShiftTimes? Shift,
    IReadOnlyList<DateTime> Punches,
    decimal LeaveDays = 0,
    bool LeaveIsPaid = true,
    bool IsOnDuty = false,
    bool IsRegularised = false,
    IReadOnlyList<OvertimeWindow>? OvertimeWindows = null);

/// <summary>
/// Result for one day. <see cref="PresentDays"/> + <see cref="PaidLeaveDays"/> + <see cref="UnpaidLeaveDays"/> +
/// <see cref="AbsentDays"/> + <see cref="OffDays"/> is always exactly 1.
/// </summary>
/// <param name="OvertimeWindowMinutes">
/// Minutes inside the closed overtime windows (their union): the overtime as marked on the terminal, for reports. What counts as
/// overtime is <paramref name="OvertimeMinutes"/>, worked time beyond the schedule.
/// </param>
/// <param name="ShortfallMinutes">
/// How far a working day falls short of its scheduled minutes beyond the grace period, plus its unpaid leave; 0 on a day off and
/// on duty. Payroll deducts it at the hourly rate for staff paid by the hour.
/// </param>
public sealed record AttendanceOutcome(
    AttendanceStatus Status,
    DateTime? FirstIn,
    DateTime? LastOut,
    int WorkedMinutes,
    int LateMinutes,
    int EarlyExitMinutes,
    int OvertimeMinutes,
    decimal PresentDays,
    decimal PaidLeaveDays,
    decimal UnpaidLeaveDays,
    decimal AbsentDays,
    decimal OffDays,
    AttendanceFlags Flags,
    int OvertimeWindowMinutes = 0,
    int ShortfallMinutes = 0);

/// <summary>
/// Pure daily attendance rules (HR-04):
/// <list type="bullet">
/// <item>approved on-duty counts as a worked day; a full-day approved leave is <see cref="AttendanceStatus.Leave"/>;</item>
/// <item>first punch = in, last punch = out; worked = span − shift break; a single punch is a missed punch
/// (absent until regularised, so punching in and walking out is never paid);</item>
/// <item>overtime marked with the terminal's overtime keys (<see cref="OvertimeWindows"/>) is worked time as well: worked = the
/// union of the regular span and the overtime windows, less the break. A window inside the duty adds nothing (no minute is
/// counted twice), and the evening at home between a day's duty and a night's call-in is not counted;</item>
/// <item>worked ≥ full-day minutes → present, ≥ half-day minutes → half day, otherwise absent;</item>
/// <item>late = minutes after shift start once the grace period is exceeded; early exit likewise before shift end;</item>
/// <item>overtime = worked beyond the shift's net minutes once it reaches the overtime threshold; on a holiday/week off every
/// minute worked is overtime once it reaches the threshold, a short call-in as much as a day's work (comp-off eligible);</item>
/// <item>shortfall = how far a working day falls short of its scheduled minutes beyond the grace period, plus unpaid leave: the
/// hours lost by staff paid by the hour. The schedule is the one overtime is counted beyond (the shift's net minutes, or the
/// full day without a shift), so no day is both short and in overtime.</item>
/// </list>
/// </summary>
public static class AttendanceCalculator
{
    public static AttendanceOutcome Calculate(AttendanceDayInput input, AttendanceThresholds? fallback = null)
    {
        var thresholds = input.Shift is { } s
            ? new AttendanceThresholds(s.HalfDayMinutes, s.FullDayMinutes, s.OvertimeThresholdMinutes)
            : fallback ?? AttendanceThresholds.Default;

        var punches = input.Punches.Order().ToList();
        var windows = input.OvertimeWindows ?? [];

        // First in and last out are the day's earliest and latest punches of any kind, the end of an overtime job included. One
        // punch in all is a missed punch: a closed window stands for at least two punches (its start and the punch that closed
        // it), an unclosed one for one.
        var times = punches.Concat(windows.Select(w => w.Start)).Concat(windows.Select(w => w.End).OfType<DateTime>()).Order().ToList();
        var singlePunch = punches.Count + windows.Sum(w => w.IsClosed ? 2 : 1) == 1;
        DateTime? firstIn = times.Count > 0 ? times[0] : null;
        DateTime? lastOut = times.Count > 0 && !singlePunch ? times[^1] : null;
        var flags = input.IsRegularised ? AttendanceFlags.Regularised : AttendanceFlags.None;
        if (singlePunch)
        {
            flags |= AttendanceFlags.MissingPunch;
        }

        if (windows.Any(w => w.IsClosed))
        {
            flags |= AttendanceFlags.OvertimeWindow;
        }

        if (windows.Any(w => !w.IsClosed))
        {
            flags |= AttendanceFlags.OvertimeUnclosed;
        }

        if (windows.Any(w => w is { IsClosed: true, StartInferred: true }))
        {
            flags |= AttendanceFlags.OvertimeStartInferred;
        }

        var presence = Presence.Of(punches, windows);
        var worked = Math.Max(0, (int)presence.Worked.TotalMinutes - (presence.OnRegularDuty ? input.Shift?.BreakMinutes ?? 0 : 0));
        var windowMinutes = (int)presence.Marked.TotalMinutes;

        if (input.IsOnDuty)
        {
            return Outcome(AttendanceStatus.OnDuty, firstIn, lastOut, worked, flags, windowMinutes, present: 1);
        }

        var leave = Math.Clamp(input.LeaveDays, 0m, 1m);
        if (leave >= 1)
        {
            var shortfall = input.DayKind == DayKind.Working ? Shortfall(input, thresholds, leave, worked) : 0;
            return input.LeaveIsPaid
                ? Outcome(AttendanceStatus.Leave, firstIn, lastOut, worked, flags, windowMinutes, paidLeave: 1, shortfall: shortfall)
                : Outcome(AttendanceStatus.Leave, firstIn, lastOut, worked, flags, windowMinutes, unpaidLeave: 1, shortfall: shortfall);
        }

        if (input.DayKind != DayKind.Working)
        {
            // Nothing is scheduled on a day off, so every minute worked on it is overtime once it reaches the threshold, however
            // short: the hour of an X-ray technician called in on a week off is paid as overtime, though the day stays a week off.
            var overtime = worked >= thresholds.OvertimeThresholdMinutes ? worked : 0;
            if (worked >= thresholds.HalfDayMinutes)
            {
                flags |= AttendanceFlags.WorkedOnOffDay | (overtime > 0 ? AttendanceFlags.Overtime : AttendanceFlags.None);
                return Outcome(AttendanceStatus.Present, firstIn, lastOut, worked, flags, windowMinutes, present: 1, overtime: overtime);
            }

            // Overtime only, not WorkedOnOffDay: the day stays a day off, so the month's tally does not count the call-in as a duty
            // worked (ShiftTally), and the flag means what it always has, a day's work on a day off.
            if (overtime > 0)
            {
                flags |= AttendanceFlags.Overtime;
            }

            var offStatus = input.DayKind == DayKind.Holiday ? AttendanceStatus.Holiday : AttendanceStatus.WeekOff;
            return Outcome(offStatus, firstIn, lastOut, worked, flags, windowMinutes, off: 1, overtime: overtime);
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
            // Half-day leave: the other half is worked (≥ half-day minutes) or lost.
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
            var extra = worked - Scheduled(input, thresholds);
            if (extra >= thresholds.OvertimeThresholdMinutes && extra > 0)
            {
                overtimeMinutes = extra;
                flags |= AttendanceFlags.Overtime;
            }
        }

        var absent = 1 - present - paidLeave - unpaidLeave;
        return new AttendanceOutcome(
            status, firstIn, lastOut, worked, late, early, overtimeMinutes, present, paidLeave, unpaidLeave, absent, 0, flags, windowMinutes,
            Shortfall(input, thresholds, leave, worked));
    }

    /// <summary>
    /// The minutes a working day is scheduled for: the shift's net minutes, or the full day without a shift. Overtime is counted
    /// beyond them and hours short below them, so no day is both.
    /// </summary>
    private static int Scheduled(AttendanceDayInput input, AttendanceThresholds thresholds) =>
        input.Shift?.NetMinutes ?? thresholds.FullDayMinutes;

    /// <summary>
    /// How far a working day falls short of its scheduled minutes (<see cref="Scheduled"/>), for staff paid by the hour: of the
    /// minutes expected after leave, those not worked, once they exceed the shift's grace period, plus the unpaid part of the
    /// leave. A full day's leave is short by the day when unpaid and not at all when paid; an absent day (no punches, or one) by
    /// the whole day. Rounded to whole minutes, half a minute up.
    /// </summary>
    private static int Shortfall(AttendanceDayInput input, AttendanceThresholds thresholds, decimal leave, int worked)
    {
        var scheduled = Scheduled(input, thresholds);
        if (leave >= 1)
        {
            return input.LeaveIsPaid ? 0 : scheduled;
        }

        var gap = Math.Max(0m, (scheduled * (1 - leave)) - worked);
        if (gap <= (input.Shift?.GraceMinutes ?? 0))
        {
            gap = 0;
        }

        var unpaidLeave = leave > 0 && !input.LeaveIsPaid ? scheduled * leave : 0;
        return (int)Math.Round(gap + unpaidLeave, MidpointRounding.AwayFromZero);
    }

    private static AttendanceOutcome Outcome(
        AttendanceStatus status,
        DateTime? firstIn,
        DateTime? lastOut,
        int worked,
        AttendanceFlags flags,
        int windowMinutes,
        decimal present = 0,
        decimal paidLeave = 0,
        decimal unpaidLeave = 0,
        decimal off = 0,
        int overtime = 0,
        int shortfall = 0) =>
        new(status, firstIn, lastOut, worked, 0, 0, overtime, present, paidLeave, unpaidLeave, 0, off, flags, windowMinutes, shortfall);

    /// <summary>
    /// When the employee was at work on a day, from its regular punches (in time order) and its overtime windows. The time worked
    /// is the union of these segments, so a moment two of them share is counted once:
    /// <list type="bullet">
    /// <item>the regular span, from the first regular punch to the last, as a day's punches have always been read (the in/out
    /// states of the regular keys cannot be relied on, so what lies between is duty, a break included);</item>
    /// <item>every closed overtime window;</item>
    /// <item>a bridge from the last regular punch to the start of a window the employee began while in: "in 07:55, OT-In 16:02,
    /// OT-Out 20:10" is 07:55 to 20:10, the duty running on into the overtime with nothing pressed in between.</item>
    /// </list>
    /// Whether the employee was in when a window began is told by the parity of the regular punches up to its start: odd is in
    /// (first punch in, the next out, and so on), even is out. It is the only reading of the regular keys that does not trust their
    /// states, and the one the live board makes (<see cref="AttendanceNow"/>). Punches within
    /// <see cref="ShiftDetector.RepeatedPunch"/> of the one before are one press, so pressing in twice does not read as in and out.
    /// A window begun while out also ends the regular span before it: "in 08:00, out 16:00, OT-In 21:00" and back at 01:00 is
    /// 08:00 to 16:00 and 21:00 to 01:00, not 17 hours, whether the return is an OT-Out or another punch (a regular key pressed by
    /// habit, or the corrected return time of an OT-In left unclosed); regular punches after it begin a span of their own.
    /// An unclosed window gets its bridge, but no minutes of its own.
    /// </summary>
    /// <param name="Worked">The length of the union of all the segments.</param>
    /// <param name="OnRegularDuty">
    /// Whether the employee was on regular duty: a regular span, or in when an overtime began. Only then is the shift's break
    /// taken off; an off day's call-in of overtime alone has no break in it.
    /// </param>
    /// <param name="Marked">The length of the union of the closed overtime windows: the overtime as marked.</param>
    private sealed record Presence(TimeSpan Worked, bool OnRegularDuty, TimeSpan Marked)
    {
        public static Presence Of(List<DateTime> punches, IReadOnlyList<OvertimeWindow> windows)
        {
            var segments = new List<(DateTime From, DateTime To)>();
            var marked = new List<(DateTime From, DateTime To)>();
            var outsideStarts = new List<DateTime>();
            var onRegularDuty = false;
            foreach (var window in windows)
            {
                if (Presses(punches, window.Start) % 2 == 1)
                {
                    segments.Add((punches.Last(p => p <= window.Start), window.Start));
                    onRegularDuty = true;
                }
                else
                {
                    outsideStarts.Add(window.Start);
                }

                if (window.End is { } end)
                {
                    marked.Add((window.Start, end));
                }
            }

            // The regular punches in stretches, a window begun while out ending one: each stretch of two punches or more is a span.
            var first = 0;
            for (var i = 0; i < punches.Count; i++)
            {
                var endsStretch = i + 1 == punches.Count || outsideStarts.Any(start => punches[i] <= start && start < punches[i + 1]);
                if (!endsStretch)
                {
                    continue;
                }

                if (i > first)
                {
                    segments.Add((punches[first], punches[i]));
                    onRegularDuty = true;
                }

                first = i + 1;
            }

            segments.AddRange(marked);
            return new Presence(Union(segments), onRegularDuty, Union(marked));
        }

        /// <summary>
        /// Presses among the regular punches up to <paramref name="moment"/> (inclusive), a run of punches each within
        /// <see cref="ShiftDetector.RepeatedPunch"/> of the one before counted once.
        /// </summary>
        private static int Presses(List<DateTime> punches, DateTime moment)
        {
            var count = 0;
            for (var i = 0; i < punches.Count && punches[i] <= moment; i++)
            {
                if (i == 0 || punches[i] - punches[i - 1] > ShiftDetector.RepeatedPunch)
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>The total length of <paramref name="segments"/>, a moment several of them share counted once.</summary>
        private static TimeSpan Union(IEnumerable<(DateTime From, DateTime To)> segments)
        {
            var total = TimeSpan.Zero;
            (DateTime From, DateTime To)? current = null;
            foreach (var segment in segments.Where(s => s.To > s.From).OrderBy(s => s.From))
            {
                if (current is { } joined && segment.From <= joined.To)
                {
                    current = (joined.From, segment.To > joined.To ? segment.To : joined.To);
                    continue;
                }

                if (current is { } done)
                {
                    total += done.To - done.From;
                }

                current = segment;
            }

            if (current is { } rest)
            {
                total += rest.To - rest.From;
            }

            return total;
        }
    }
}
