namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>
/// The fewest staff of a category a department needs on duty on a shift, every day (ROS-04): an ICU's nights, two nursing
/// staff and one doctor. Staff count toward their own department. Publishing a period with a day short of it needs the
/// publisher's reason.
/// </summary>
public sealed class CoverageMinimum : AuditableEntity, IFacilityScoped
{
    public const int MaxStaff = 50;

    public Guid FacilityId { get; set; }
    public Guid DepartmentId { get; set; }
    public Guid ShiftId { get; set; }
    public StaffCategory Category { get; set; }
    public int Minimum { get; set; }
}

/// <summary>A minimum as the coverage calculator reads it.</summary>
public sealed record CoverageNeed(Guid DepartmentId, Guid ShiftId, StaffCategory Category, int Minimum);

/// <summary>Someone rostered on a shift on a day, with the department and staff category they count toward (null when they have none).</summary>
public sealed record CoverageDuty(Guid EmployeeId, DateOnly Date, Guid ShiftId, Guid? DepartmentId, StaffCategory? Category);

/// <summary>How many staff count toward a minimum on a day.</summary>
public sealed record CoverageCount(DateOnly Date, Guid DepartmentId, Guid ShiftId, StaffCategory Category, int Required, int Rostered)
{
    public bool IsShort => Rostered < Required;
}

/// <summary>The staff on duty against each department's minimums, day by day (pure).</summary>
public static class CoverageCalculator
{
    /// <summary>
    /// Every minimum on every day from <paramref name="from"/> to <paramref name="to"/>, with the staff who count toward it:
    /// rostered on the shift, of the department and category, and not on approved full-day leave that day. Someone rostered
    /// twice on one shift and day counts once.
    /// </summary>
    public static IReadOnlyList<CoverageCount> Count(
        IEnumerable<CoverageNeed> needs,
        IEnumerable<CoverageDuty> duties,
        DateOnly from,
        DateOnly to,
        IReadOnlySet<(Guid EmployeeId, DateOnly Date)> onLeave)
    {
        var counted = duties
            .Where(d => d.DepartmentId is not null && d.Category is not null && !onLeave.Contains((d.EmployeeId, d.Date)))
            .GroupBy(d => (d.Date, Department: d.DepartmentId!.Value, d.ShiftId, Category: d.Category!.Value))
            .ToDictionary(g => g.Key, g => g.Select(d => d.EmployeeId).Distinct().Count());

        var counts = new List<CoverageCount>();
        foreach (var need in needs.Where(n => n.Minimum > 0).DistinctBy(n => (n.DepartmentId, n.ShiftId, n.Category)))
        {
            for (var day = from; day <= to; day = day.AddDays(1))
            {
                counts.Add(new CoverageCount(day, need.DepartmentId, need.ShiftId, need.Category, need.Minimum,
                    counted.GetValueOrDefault((day, need.DepartmentId, need.ShiftId, need.Category))));
            }
        }

        return counts;
    }

    /// <summary>The days a minimum is not met.</summary>
    public static IReadOnlyList<CoverageCount> Gaps(
        IEnumerable<CoverageNeed> needs,
        IEnumerable<CoverageDuty> duties,
        DateOnly from,
        DateOnly to,
        IReadOnlySet<(Guid EmployeeId, DateOnly Date)> onLeave) =>
        [.. Count(needs, duties, from, to, onLeave).Where(c => c.IsShort)];
}
