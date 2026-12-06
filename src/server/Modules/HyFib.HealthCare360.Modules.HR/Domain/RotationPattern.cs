namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>
/// A repeating sequence of duties (ROS-05), one step a day: shift codes, and <see cref="RotationGenerator.OffCode"/> for a
/// week off; for example MOR MOR EVE EVE NGT NGT OFF OFF. Applied to a group of staff in a draft period, each from a step of
/// their own, it fills the period's days.
/// </summary>
public sealed class RotationPattern : AuditableEntity, IFacilityScoped
{
    public const int MaxSteps = 56;

    public Guid FacilityId { get; set; }
    public string Name { get; set; } = string.Empty;
    public List<string> Steps { get; set; } = [];
    public bool IsActive { get; set; } = true;
}

/// <summary>A day a rotation gives someone: a shift code, or <see cref="RotationGenerator.OffCode"/>.</summary>
public sealed record RotationCell(Guid EmployeeId, DateOnly Date, string Code)
{
    public bool IsOff => Code == RotationGenerator.OffCode;
}

/// <summary>Someone a rotation is applied to, and the step they work on its first day (0 for the first step).</summary>
public sealed record RotationMember(Guid EmployeeId, int StartStep);

/// <summary>The days a rotation gives each of its members (pure).</summary>
public static class RotationGenerator
{
    public const string OffCode = "OFF";

    /// <summary>
    /// Each member's duty on each day from <paramref name="from"/> to <paramref name="to"/>: on <paramref name="anchor"/> they
    /// work their start step, and one step further each day after, round and round the pattern (and one step back each day
    /// before).
    /// </summary>
    public static IReadOnlyList<RotationCell> Generate(IReadOnlyList<string> steps, IReadOnlyList<RotationMember> members, DateOnly anchor, DateOnly from, DateOnly to)
    {
        if (steps.Count == 0)
        {
            return [];
        }

        var cells = new List<RotationCell>();
        foreach (var member in members.DistinctBy(m => m.EmployeeId))
        {
            for (var day = from; day <= to; day = day.AddDays(1))
            {
                var step = Modulo(member.StartStep + (day.DayNumber - anchor.DayNumber), steps.Count);
                cells.Add(new RotationCell(member.EmployeeId, day, steps[step]));
            }
        }

        return cells;
    }

    /// <summary>A step as stored: trimmed and in capitals, as shift codes are.</summary>
    public static string Normalize(string step) => step.Trim().ToUpperInvariant();

    private static int Modulo(int value, int divisor) => ((value % divisor) + divisor) % divisor;
}
