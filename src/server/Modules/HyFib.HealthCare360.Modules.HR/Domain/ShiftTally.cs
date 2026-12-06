namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>A shift as the month's tally needs it.</summary>
public sealed record ShiftTag(string Code, bool IsNight);

/// <summary>Days worked on one shift.</summary>
public sealed record ShiftDays(string Code, int Days);

/// <summary>A computed day as the month's tally needs it: its shift and, on a double duty, the others combined with it.</summary>
public sealed record TalliedDay(Guid? ShiftId, decimal PresentDays, AttendanceFlags Flags, IReadOnlyList<Guid>? CombinedShiftIds = null);

/// <summary>Days worked on each shift, most first, and how many days were night duties.</summary>
public sealed record ShiftCounts(int NightShifts, IReadOnlyList<ShiftDays> Shifts);

/// <summary>
/// The shifts an employee worked in a month (HR-04): what the night-duty allowance and the roster review need. A day
/// counts when the employee worked it (present, a half day, or a holiday or week off worked) on a shift, rostered or
/// read from the punches. A double duty counts as a day on each of its shifts, and as one night duty when one of them is
/// a night shift. Shifts are told apart by code.
/// </summary>
public static class ShiftTally
{
    public static bool Worked(TalliedDay day) => day.PresentDays > 0 || day.Flags.HasFlag(AttendanceFlags.WorkedOnOffDay);

    public static ShiftCounts Count(IEnumerable<TalliedDay> days, IReadOnlyDictionary<Guid, ShiftTag> shifts)
    {
        var worked = days
            .Where(Worked)
            .Select(d => ShiftIds(d).Select(id => shifts.GetValueOrDefault(id)).OfType<ShiftTag>().DistinctBy(s => s.Code).ToList())
            .Where(d => d.Count > 0)
            .ToList();
        var byShift = worked
            .SelectMany(d => d)
            .GroupBy(s => s.Code, StringComparer.Ordinal)
            .Select(g => new ShiftDays(g.Key, g.Count()))
            .OrderByDescending(s => s.Days)
            .ThenBy(s => s.Code, StringComparer.Ordinal)
            .ToList();
        return new ShiftCounts(worked.Count(d => d.Any(s => s.IsNight)), byShift);
    }

    private static IEnumerable<Guid> ShiftIds(TalliedDay day) => day.ShiftId is { } id ? [id, .. day.CombinedShiftIds ?? []] : [];
}
