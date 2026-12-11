namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>Where an employee stands at a moment of the day, on the live attendance board.</summary>
public enum LiveStatus
{
    /// <summary>Punched in and not out again: on duty now.</summary>
    In = 0,

    /// <summary>Punched in and out again.</summary>
    Left,

    /// <summary>Not in yet, and the shift has not begun or is within its grace period.</summary>
    Expected,

    /// <summary>The shift began more than its grace period ago and there is no punch.</summary>
    Late,

    /// <summary>The shift is over and there was no punch.</summary>
    Absent,

    /// <summary>On approved leave and not punched.</summary>
    OnLeave,

    /// <summary>On approved duty away from the hospital.</summary>
    OnDuty,

    /// <summary>A week off or a holiday, not punched.</summary>
    Off,

    /// <summary>A working day with no shift planned (no roster entry, no usual shift, none read from punches) and no punch yet.</summary>
    NoShift,
}

/// <summary>One employee's place on the live attendance board.</summary>
/// <param name="Date">The shift day the status is about: yesterday's while a night shift that began then is still running.</param>
/// <param name="FirstIn">The first punch of that day (local time).</param>
/// <param name="LastPunch">The latest punch of that day (local time).</param>
/// <param name="PunchCount">Punches of that day, a punch pressed twice counted once.</param>
/// <param name="LateMinutes">How late the arrival was, once past the grace period; for <see cref="LiveStatus.Late"/>, how long since the shift began.</param>
/// <param name="EarlyExitMinutes">How long before the shift's end the employee left, once past the grace period.</param>
/// <param name="LeaveDays">Approved leave on that day (a half day is 0.5).</param>
public sealed record LiveAttendance(
    DateOnly Date,
    DayKind Kind,
    LiveStatus Status,
    ShiftChoice? Shift,
    bool IsDetected,
    DateTime? FirstIn,
    DateTime? LastPunch,
    int PunchCount,
    int LateMinutes,
    int EarlyExitMinutes,
    decimal LeaveDays);

/// <summary>
/// Where an employee stands now, from the punches so far (HR-04, the live board): a day's attendance is computed only once it
/// is over (<see cref="AttendanceCalculator"/>), so the board reads the punches as they come. The day shown is the one whose
/// punch window holds the moment (<see cref="PunchAllocator"/>), so a night nurse still on duty at 03:00 is shown on last
/// night's shift, and the punches are those the attendance computation will give that day; an overtime still running keeps
/// the day it began on, so a call-in that runs past midnight is shown on that day, until a later day's punch shows its OT-Out
/// was forgotten. A punch pressed twice within <see cref="ShiftDetector.RepeatedPunch"/> counts once. The overtime keys are
/// read as the computation reads them (<see cref="OvertimeWindows.Pair"/>): an OT-In nothing has closed yet is in (on
/// overtime, on the premises or away on an overtime job), and an overtime closed after the day's last duty punch has left.
/// Otherwise an odd number of duty punches (the regular punches that closed no overtime) is in and an even number has left
/// (first punch in, last punch out). With no punch: approved on-duty, a day off, approved leave, no shift planned, and then
/// the shift's times decide between expected, late and absent.
/// </summary>
public static class AttendanceNow
{
    /// <param name="now">The moment, local time.</param>
    /// <param name="plans">The planned days around the moment, in date order, today's among them (<see cref="ShiftDetector.Plan"/>).</param>
    /// <param name="punches">
    /// The employee's punches around the moment, local time, with the key each was pressed with (approved corrected times as
    /// regular punches).
    /// </param>
    /// <param name="leaveDays">Approved leave by date (a half day is 0.5).</param>
    /// <param name="onDutyDays">Dates of approved on-duty.</param>
    public static LiveAttendance At(
        DateTime now,
        IReadOnlyList<PlannedDay> plans,
        IEnumerable<DayPunch> punches,
        IReadOnlyDictionary<DateOnly, decimal> leaveDays,
        IReadOnlySet<DateOnly> onDutyDays)
    {
        var dayPlans = plans.Select(p => p.Plan).ToList();
        var windows = PunchAllocator.BuildWindows(dayPlans);
        var allocated = OvertimeWindows.AttachOpenEnds(PunchAllocator.Allocate(dayPlans, punches.Where(p => p.At <= now), p => p.At));

        // An overtime still running keeps its day: an OT-In nothing has closed, begun no longer ago than an overtime can last, and
        // with no later day's punch after it (an OT-Out forgotten, the next duty's arrival moves the board on to that day).
        var running = allocated
            .Where(d => OvertimeWindows.Pair(d.Value).Windows.Any(w =>
                !w.IsClosed
                && now - w.Start <= OvertimeWindows.MaxWindow
                && !allocated.Any(later => later.Key > d.Key && later.Value.Any(p => p.At > w.Start))))
            .Select(d => (DateOnly?)d.Key)
            .Max();
        var date = running
                   ?? windows.Where(w => now >= w.From && now < w.To).Select(w => (DateOnly?)w.Date).FirstOrDefault()
                   ?? DateOnly.FromDateTime(now);
        var day = plans.FirstOrDefault(p => p.Date == date) ?? new PlannedDay(date, DayKind.Working, null, false);

        var keyed = allocated.TryGetValue(date, out var list) ? list : [];
        var dayPunches = keyed.Select(p => p.At).Order().ToList();
        var count = Count(dayPunches);
        var leave = Math.Min(leaveDays.GetValueOrDefault(date), 1m);
        var start = day.Shift?.Times.StartOn(date);
        var end = day.Shift?.Times.EndOn(date);
        var grace = day.Shift?.Times.GraceMinutes ?? 0;

        LiveAttendance Result(LiveStatus status, int late = 0, int early = 0) =>
            new(date, day.Kind, status, day.Shift, day.IsDetected, dayPunches.Count > 0 ? dayPunches[0] : null,
                dayPunches.Count > 0 ? dayPunches[^1] : null, count, late, early, leave);

        if (count > 0)
        {
            var arrival = dayPunches[0];
            var late = start is { } s && arrival > s.AddMinutes(grace) ? (int)(arrival - s).TotalMinutes : 0;
            if (IsIn(keyed))
            {
                return Result(LiveStatus.In, late);
            }

            var departure = dayPunches[^1];
            var early = end is { } e && departure < e.AddMinutes(-grace) ? (int)(e - departure).TotalMinutes : 0;
            return Result(LiveStatus.Left, late, early);
        }

        if (onDutyDays.Contains(date))
        {
            return Result(LiveStatus.OnDuty);
        }

        if (day.Kind != DayKind.Working && day.Shift is null)
        {
            return Result(LiveStatus.Off);
        }

        if (leave > 0)
        {
            return Result(LiveStatus.OnLeave);
        }

        if (start is not { } begins || end is not { } ends)
        {
            return Result(LiveStatus.NoShift);
        }

        if (now <= begins.AddMinutes(grace))
        {
            return Result(LiveStatus.Expected);
        }

        return now < ends ? Result(LiveStatus.Late, late: (int)(now - begins).TotalMinutes) : Result(LiveStatus.Absent);
    }

    /// <summary>
    /// Whether a day's punches leave the employee in: on an overtime not closed yet; out once an overtime closed after the day's
    /// last duty punch; otherwise in after an odd number of duty punches. A duty punch is a regular punch that closed no
    /// overtime: one pressed on return from an overtime job ends the job, and is not read as going in or out, so the out-punch
    /// at the end of the shift still reads as out.
    /// </summary>
    private static bool IsIn(IReadOnlyList<DayPunch> punches)
    {
        var (regular, overtime) = OvertimeWindows.Pair(punches);
        if (overtime.Any(w => !w.IsClosed))
        {
            return true;
        }

        var ends = overtime.Select(w => w.End).OfType<DateTime>().ToHashSet();
        var duty = regular.Where(p => !ends.Contains(p)).ToList();
        if (ends.Count > 0 && (duty.Count == 0 || ends.Max() > duty[^1]))
        {
            return false;
        }

        return Count(duty) % 2 == 1;
    }

    /// <summary>Punches in time order, a run of punches each within <see cref="ShiftDetector.RepeatedPunch"/> of the last counted once.</summary>
    private static int Count(IReadOnlyList<DateTime> punches)
    {
        var count = 0;
        for (var i = 0; i < punches.Count; i++)
        {
            if (i == 0 || punches[i] - punches[i - 1] > ShiftDetector.RepeatedPunch)
            {
                count++;
            }
        }

        return count;
    }
}
