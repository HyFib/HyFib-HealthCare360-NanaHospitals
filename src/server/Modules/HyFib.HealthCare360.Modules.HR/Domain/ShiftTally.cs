namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>A shift as the month's tally needs it.</summary>
public sealed record ShiftTag(string Code, bool IsNight);

/// <summary>Days worked on one shift.</summary>
public sealed record ShiftDays(string Code, int Days);

/// <summary>A computed day as the month's tally needs it.</summary>
public sealed record TalliedDay(Guid? ShiftId, decimal PresentDays, AttendanceFlags Flags);

/// <summary>Days worked on each shift, most first, and how many of them were night duties.</summary>
public sealed record ShiftCounts(int NightShifts, IReadOnlyList<ShiftDays> Shifts);

/// <summary>
/// The shifts an employee worked in a month (HR-04): what the night-duty allowance and the roster review need. A day
/// counts when the employee worked it (present, a half day, or a holiday or week off worked) on a shift, rostered or
/// read from the punches. Shifts are told apart by code.
/// </summary>
public static class ShiftTally
{
    public static bool Worked(TalliedDay day) => day.PresentDays > 0 || day.Flags.HasFlag(AttendanceFlags.WorkedOnOffDay);

    public static ShiftCounts Count(IEnumerable<TalliedDay> days, IReadOnlyDictionary<Guid, ShiftTag> shifts)
    {
        var worked = days
            .Where(Worked)
            .Select(d => d.ShiftId is { } id ? shifts.GetValueOrDefault(id) : null)
            .OfType<ShiftTag>()
            .ToList();
        var byShift = worked
            .GroupBy(s => s.Code, StringComparer.Ordinal)
            .Select(g => new ShiftDays(g.Key, g.Count()))
            .OrderByDescending(s => s.Days)
            .ThenBy(s => s.Code, StringComparer.Ordinal)
            .ToList();
        return new ShiftCounts(worked.Count(s => s.IsNight), byShift);
    }
}
