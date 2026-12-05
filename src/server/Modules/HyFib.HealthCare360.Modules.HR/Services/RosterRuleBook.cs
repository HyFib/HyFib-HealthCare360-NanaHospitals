using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// The roster rules each employee is judged by (ROS-03): their facility's rules for their staff category (from their
/// designation), else the facility's rules for everyone, else <see cref="RosterRules.Default"/>.
/// </summary>
public sealed class RosterRuleBook(HospitalDbContext db)
{
    public const string DefaultScope = "default";

    /// <summary>The rules of each of <paramref name="employees"/>, looked up by employee id (an unknown one gets the defaults).</summary>
    internal async Task<Func<Guid, RosterRules>> ForAsync(IEnumerable<RosterEmployee> employees, CancellationToken ct)
    {
        var people = employees.ToDictionary(e => e.Id);
        var facilities = people.Values.Select(e => e.FacilityId).Distinct().ToList();
        var sets = facilities.Count == 0
            ? []
            : await db.Set<RosterRuleSet>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(r => facilities.Contains(r.FacilityId))
                .ToListAsync(ct);
        return employeeId => people.TryGetValue(employeeId, out var employee) ? Resolve(sets, employee.FacilityId, employee.Category) : RosterRules.Default;
    }

    /// <summary>The rules for a staff category of a facility, from the rule sets it has.</summary>
    public static RosterRules Resolve(IEnumerable<RosterRuleSet> sets, Guid facilityId, StaffCategory? category)
    {
        RosterRuleSet? facilityWide = null;
        foreach (var set in sets.Where(s => s.FacilityId == facilityId))
        {
            if (set.Category is null)
            {
                facilityWide = set;
            }
            else if (set.Category == category)
            {
                return set.ToRules();
            }
        }

        return facilityWide?.ToRules() ?? RosterRules.Default;
    }

    /// <summary>The current facility's rules: for everyone, then each staff category, each as set or as it falls back.</summary>
    public async Task<IReadOnlyList<RosterRulesDto>> ListAsync(CancellationToken ct)
    {
        var sets = await db.Set<RosterRuleSet>().AsNoTracking().ToListAsync(ct);
        var facilityWide = sets.FirstOrDefault(s => s.Category is null);
        List<RosterRulesDto> rules = [ToDto(DefaultScope, null, facilityWide, facilityWide?.ToRules() ?? RosterRules.Default)];
        foreach (var category in Enum.GetValues<StaffCategory>())
        {
            var own = sets.FirstOrDefault(s => s.Category == category);
            rules.Add(ToDto(category.ToString(), category, own, own?.ToRules() ?? facilityWide?.ToRules() ?? RosterRules.Default));
        }

        return rules;
    }

    /// <summary>Sets the current facility's rules for everyone (<see cref="DefaultScope"/>) or for one staff category.</summary>
    public async Task<Result<RosterRulesDto>> SaveAsync(string scope, SaveRosterRulesRequest request, Guid? facilityId, CancellationToken ct)
    {
        if (facilityId is not { } facility)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        if (ParseScope(scope) is not { } parsed)
        {
            return Error.NotFound("RosterRules", scope);
        }

        var category = parsed.Category;
        var set = await db.Set<RosterRuleSet>().FirstOrDefaultAsync(s => s.Category == category, ct);
        if (set is null)
        {
            if (request.Version is not null)
            {
                // The rules this client loaded were taken away meanwhile.
                return Error.ConcurrencyConflict;
            }

            set = new RosterRuleSet { FacilityId = facility, Category = category };
            db.Add(set);
        }

        db.SetExpectedVersion(set, request.Version);
        set.MinimumRestHours = request.MinimumRestHours;
        set.RestSeverity = request.RestSeverity;
        set.MaxHoursPerDay = request.MaxHoursPerDay;
        set.DailySeverity = request.DailySeverity;
        set.MaxHoursPerWeek = request.MaxHoursPerWeek;
        set.WeeklySeverity = request.WeeklySeverity;
        set.MaxConsecutiveNights = request.MaxConsecutiveNights;
        set.NightsSeverity = request.NightsSeverity;
        set.LeaveSeverity = request.LeaveSeverity;
        set.RegistrationSeverity = request.RegistrationSeverity;
        await db.SaveChangesAsync(ct);
        return ToDto(scope, category, set, set.ToRules());
    }

    /// <summary>Takes a staff category's own rules away: it follows the facility's rules for everyone again.</summary>
    public async Task<Result> ClearAsync(string scope, CancellationToken ct)
    {
        if (ParseScope(scope) is not { Category: { } category })
        {
            return Error.Rule("roster.rules_default", "The facility's rules for everyone can be changed, not taken away.");
        }

        var set = await db.Set<RosterRuleSet>().FirstOrDefaultAsync(s => s.Category == category, ct);
        if (set is null)
        {
            return Error.NotFound("RosterRules", scope);
        }

        db.Remove(set);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    private static (StaffCategory? Category, bool Ok)? ParseScope(string scope) =>
        string.Equals(scope, DefaultScope, StringComparison.OrdinalIgnoreCase) ? (null, true)
        : Enum.TryParse<StaffCategory>(scope, ignoreCase: true, out var category) && Enum.IsDefined(category) ? (category, true)
        : null;

    private static RosterRulesDto ToDto(string scope, StaffCategory? category, RosterRuleSet? own, RosterRules rules) => new(
        scope, category, own is not null, rules.MinimumRestHours, rules.RestSeverity, rules.MaxHoursPerDay, rules.DailySeverity, rules.MaxHoursPerWeek,
        rules.WeeklySeverity, rules.MaxConsecutiveNights, rules.NightsSeverity, rules.LeaveSeverity, rules.RegistrationSeverity, own?.Version);
}
