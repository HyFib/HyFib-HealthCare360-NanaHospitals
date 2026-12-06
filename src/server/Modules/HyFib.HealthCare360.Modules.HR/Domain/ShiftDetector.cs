namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>
/// A shift a day can be planned on: its id and its time rules. A rostered double duty is one choice: the first of its
/// shifts, with the time rules of all of them combined (<see cref="ShiftTimes.Combine"/>), and the others in
/// <see cref="CombinedWith"/>.
/// </summary>
public sealed record ShiftChoice(Guid Id, ShiftTimes Times, IReadOnlyList<Guid>? CombinedWith = null)
{
    /// <summary>
    /// The shift of a day the roster puts the employee on <paramref name="rostered"/> (one shift, or several: a double
    /// duty), leaving out shifts not in <paramref name="shifts"/>; null when none is left.
    /// </summary>
    public static ShiftChoice? Rostered(IReadOnlyList<Guid> rostered, IReadOnlyDictionary<Guid, ShiftTimes> shifts)
    {
        var known = rostered.Where(shifts.ContainsKey).ToList();
        if (known.Count == 0)
        {
            return null;
        }

        var others = known.Skip(1).Where(id => id != known[0]).Distinct().ToList();
        return new ShiftChoice(known[0], ShiftTimes.Combine([.. known.Select(id => shifts[id])]), others.Count > 0 ? others : null);
    }
}

/// <summary>
/// What the calendar says of a day before its punches are read: the kind of day, its shift (rostered, or the employee's usual
/// shift on a working day) and whether a roster entry, a shift or a week off, decides it.
/// </summary>
public sealed record CalendarDay(DateOnly Date, DayKind Kind, ShiftChoice? Shift, bool IsRostered);

/// <summary>A day as it is computed: its kind, the shift its punch window is built around, and whether that shift was read from the punches.</summary>
public sealed record PlannedDay(DateOnly Date, DayKind Kind, ShiftChoice? Shift, bool IsDetected)
{
    public AttendanceDayPlan Plan => new(Date, Shift?.Times);

    public static PlannedDay From(CalendarDay day) => new(day.Date, day.Kind, day.Shift, false);
}

/// <summary>
/// Auto shift: reads the shift worked from the punches on the days no roster entry decides, for staff who rotate through
/// several shifts (a nurse on mornings, evenings and nights) without being rostered in HC360. Without it such a day is planned
/// on the usual shift, and a night worked by someone whose usual shift is a day shift is split in two: the evening's in-punch
/// on one day, the next morning's out-punch on the next, two missed punches.
/// <list type="bullet">
/// <item>Each of the employee's shifts is tried. Its arrival is the punch nearest its start, within <see cref="Reach"/>, that
/// the days before have not kept; its departure is the later punch nearest its end, within the shift's punch window.</item>
/// <item>The shift whose start and end are nearest its arrival and departure wins, counting against it each punch it would
/// pass over before its arrival (<see cref="PassedOverPunch"/>), a departure it cannot find (<see cref="Unpaired"/>), and the
/// day before's out-punch if its window would take it (<see cref="Unpaired"/> again). So a run of nights is read as nights,
/// not as mornings that begin with the night's out-punch, and an evening followed by a morning shift stays an evening.</item>
/// <item>A shift whose punch window, as <see cref="PunchAllocator"/> builds it, would not hold its arrival is not chosen.</item>
/// <item>A day nothing is read on keeps the usual shift if its window holds no punch the days before have not kept and takes
/// nothing from the day before, and has no shift otherwise. A holiday or week off keeps its kind: a shift read on it is work
/// on a day off.</item>
/// </list>
/// Days are planned in date order, and each keeps its punches up to its departure and the same punch pressed again
/// (<see cref="RepeatedPunch"/>), so a night's out-punch is not read as the next day's arrival. A day without a shift keeps
/// none: its punches are there for the next day's shift if they fall in its window, as the punch windows have it.
/// </summary>
public static class ShiftDetector
{
    /// <summary>How far before or after a shift's start the arrival may be for the shift to be read from it.</summary>
    public static readonly TimeSpan Reach = TimeSpan.FromHours(4);

    /// <summary>Punches this close together are one punch pressed again, never an out-punch and the next in-punch.</summary>
    public static readonly TimeSpan RepeatedPunch = TimeSpan.FromMinutes(10);

    /// <summary>What each punch passed over before the arrival counts against a shift.</summary>
    public static readonly TimeSpan PassedOverPunch = TimeSpan.FromHours(1);

    /// <summary>What a shift without a departure, or one whose window takes the day before's out-punch, counts against it.</summary>
    public static readonly TimeSpan Unpaired = TimeSpan.FromHours(12);

    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);

    /// <param name="days">Consecutive days in date order.</param>
    /// <param name="shifts">The shifts the employee works; none plans every day as the calendar says.</param>
    /// <param name="punches">The employee's punches over the days, in local time, in any order.</param>
    public static IReadOnlyList<PlannedDay> Plan(IReadOnlyList<CalendarDay> days, IReadOnlyList<ShiftChoice> shifts, IEnumerable<DateTime> punches)
    {
        if (shifts.Count == 0)
        {
            return [.. days.Select(PlannedDay.From)];
        }

        var sorted = punches.Order().ToList();
        var planned = new List<PlannedDay>(days.Count);

        // The punches up to this one are kept by the days already planned.
        var kept = DateTime.MinValue;
        foreach (var day in days)
        {
            var previous = planned.Count > 0 ? planned[^1] : null;
            var plan = day.IsRostered ? PlannedDay.From(day) : Detect(day, previous, shifts, sorted, kept) ?? Fallback(day, previous, sorted, kept);
            planned.Add(plan);
            kept = Keep(plan, previous, sorted, kept);
        }

        return planned;
    }

    private static PlannedDay? Detect(CalendarDay day, PlannedDay? previous, IReadOnlyList<ShiftChoice> shifts, List<DateTime> punches, DateTime kept)
    {
        PlannedDay? best = null;
        (TimeSpan Score, DateTime Arrival, TimeOnly Start) bestRank = default;
        var unkept = FirstAfter(punches, kept);
        foreach (var shift in shifts)
        {
            var candidate = new PlannedDay(day.Date, day.Kind, shift, true);
            var start = shift.Times.StartOn(day.Date);
            var end = shift.Times.EndOn(day.Date);
            var (from, to) = Window(previous, candidate);
            if (Nearest(punches, start, start - Reach, start + Reach, after: kept) is not { } nearest || punches[nearest] < from)
            {
                continue;
            }

            // The same punch pressed again: the arrival is its first press.
            var first = nearest;
            while (first > unkept && punches[first - 1] >= from && punches[first] - punches[first - 1] <= RepeatedPunch)
            {
                first--;
            }

            var last = LastRepeat(punches, nearest);
            var departure = last + 1 < punches.Count ? Nearest(punches, end, punches[last + 1], to - Tick, after: punches[last]) : null;
            var score = (punches[nearest] - start).Duration()
                        + (departure is { } index ? (punches[index] - end).Duration() : Unpaired)
                        + (PassedOverPunch * (first - unkept))
                        + (kept >= from ? Unpaired : TimeSpan.Zero);

            var rank = (score, punches[first], shift.Times.Start);
            if (best is null || rank.CompareTo(bestRank) < 0)
            {
                (best, bestRank) = (candidate, rank);
            }
        }

        return best;
    }

    /// <summary>The usual shift on a working day if its window holds no punch the days before have not kept and takes none of theirs; no shift otherwise.</summary>
    private static PlannedDay Fallback(CalendarDay day, PlannedDay? previous, List<DateTime> punches, DateTime kept)
    {
        var none = new PlannedDay(day.Date, day.Kind, null, false);
        if (day.Kind != DayKind.Working || day.Shift is null)
        {
            return none;
        }

        var usual = PlannedDay.From(day);
        var (from, to) = Window(previous, usual);
        if (kept >= from)
        {
            return none;
        }

        var next = FirstAfter(punches, from - Tick);
        return next == punches.Count || punches[next] >= to ? usual : none;
    }

    /// <summary>The last punch the days up to <paramref name="plan"/> keep: a day with a shift keeps up to its departure.</summary>
    private static DateTime Keep(PlannedDay plan, PlannedDay? previous, List<DateTime> punches, DateTime kept)
    {
        if (plan.Shift is not { } shift)
        {
            return kept;
        }

        var (from, to) = Window(previous, plan);
        var first = FirstAfter(punches, kept >= from ? kept : from - Tick);
        if (first == punches.Count || punches[first] >= to)
        {
            return kept;
        }

        var last = LastRepeat(punches, first);
        if (last + 1 < punches.Count && Nearest(punches, shift.Times.EndOn(plan.Date), punches[last + 1], to - Tick, after: punches[last]) is { } departure)
        {
            last = LastRepeat(punches, departure);
        }

        return punches[last];
    }

    /// <summary>
    /// The punch window <see cref="PunchAllocator"/> gives <paramref name="day"/> after <paramref name="previous"/>, while the next
    /// day is not planned yet (so as wide as a next day without a shift leaves it).
    /// </summary>
    private static (DateTime From, DateTime To) Window(PlannedDay? previous, PlannedDay day)
    {
        var windows = PunchAllocator.BuildWindows(previous is null ? [day.Plan] : [previous.Plan, day.Plan]);
        return (windows[^1].From, windows[^1].To);
    }

    /// <summary>
    /// The punch nearest <paramref name="target"/> from <paramref name="low"/> to <paramref name="high"/> (inclusive) and after
    /// <paramref name="after"/>; the earlier on a tie.
    /// </summary>
    private static int? Nearest(List<DateTime> punches, DateTime target, DateTime low, DateTime high, DateTime after)
    {
        int? nearest = null;
        for (var i = FirstAfter(punches, after >= low ? after : low - Tick); i < punches.Count && punches[i] <= high; i++)
        {
            if (nearest is null || (punches[i] - target).Duration() < (punches[nearest.Value] - target).Duration())
            {
                nearest = i;
            }
        }

        return nearest;
    }

    /// <summary>The index of the first punch after <paramref name="time"/> (the count when there is none).</summary>
    private static int FirstAfter(List<DateTime> punches, DateTime time)
    {
        var (low, high) = (0, punches.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (punches[middle] <= time)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>The last press of the punch at <paramref name="index"/> pressed again.</summary>
    private static int LastRepeat(List<DateTime> punches, int index)
    {
        while (index + 1 < punches.Count && punches[index + 1] - punches[index] <= RepeatedPunch)
        {
            index++;
        }

        return index;
    }
}
