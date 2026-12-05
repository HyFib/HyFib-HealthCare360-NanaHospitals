namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>What a breach of a roster rule does.</summary>
public enum RuleSeverity
{
    /// <summary>Allowed once acknowledged: when saving outside a draft, and with a reason when publishing.</summary>
    Warn = 0,

    /// <summary>Never published, nor saved into a published roster: it must be fixed.</summary>
    Block,
}

/// <summary>
/// A facility's roster rules for one staff category (<see cref="Category"/>), or for everyone the facility has set none
/// for (<see cref="Category"/> null). Each limit has its own severity; an empty limit is not checked. With no rules set, the
/// facility's staff are held to <see cref="RosterRules.Default"/>.
/// </summary>
public sealed class RosterRuleSet : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }

    /// <summary>The staff category these rules are for; null for the facility's rules for every other category.</summary>
    public StaffCategory? Category { get; set; }

    public int MinimumRestHours { get; set; } = RosterRules.Default.MinimumRestHours;
    public RuleSeverity RestSeverity { get; set; }
    public int? MaxHoursPerDay { get; set; } = RosterRules.Default.MaxHoursPerDay;
    public RuleSeverity DailySeverity { get; set; }
    public int? MaxHoursPerWeek { get; set; } = RosterRules.Default.MaxHoursPerWeek;
    public RuleSeverity WeeklySeverity { get; set; }
    public int? MaxConsecutiveNights { get; set; } = RosterRules.Default.MaxConsecutiveNights;
    public RuleSeverity NightsSeverity { get; set; }
    public RuleSeverity LeaveSeverity { get; set; }
    public RuleSeverity RegistrationSeverity { get; set; }

    public RosterRules ToRules() => new(MinimumRestHours, RestSeverity, MaxHoursPerDay, DailySeverity, MaxHoursPerWeek, WeeklySeverity,
        MaxConsecutiveNights, NightsSeverity, LeaveSeverity, RegistrationSeverity);
}

/// <summary>
/// The rules one employee's roster is judged by (pure). Hours are net of the shift's break and counted on the day the
/// duty starts; a week runs Monday to Sunday.
/// </summary>
/// <param name="MinimumRestHours">The fewest hours between the end of one day's duty and the start of the next day's.</param>
/// <param name="MaxHoursPerDay">The most hours of duty starting on one day; null for no limit.</param>
/// <param name="MaxHoursPerWeek">The most hours of duty in a Monday-to-Sunday week; null for no limit.</param>
/// <param name="MaxConsecutiveNights">The most night duties on consecutive days; null for no limit.</param>
/// <param name="LeaveSeverity">A duty on a day of approved leave.</param>
/// <param name="RegistrationSeverity">A duty on a day the employee's council registration has lapsed: a warning needs the planner's reason.</param>
public sealed record RosterRules(
    int MinimumRestHours,
    RuleSeverity RestSeverity,
    int? MaxHoursPerDay,
    RuleSeverity DailySeverity,
    int? MaxHoursPerWeek,
    RuleSeverity WeeklySeverity,
    int? MaxConsecutiveNights,
    RuleSeverity NightsSeverity,
    RuleSeverity LeaveSeverity,
    RuleSeverity RegistrationSeverity)
{
    public const int MaxNightsLimit = 14;

    /// <summary>
    /// The rules of a facility that has set none: 8 hours' rest; 8 hours a day and 48 a week, the limits of the Tamil Nadu Shops
    /// and Establishments Act, as warnings because 12-hour hospital shifts are common; at most 4 nights in a row; every
    /// breach a warning.
    /// </summary>
    public static RosterRules Default { get; } = new(8, RuleSeverity.Warn, 8, RuleSeverity.Warn, 48, RuleSeverity.Warn, 4, RuleSeverity.Warn,
        RuleSeverity.Warn, RuleSeverity.Warn);

    /// <summary>The rules from before they could be set: only rest (as given), leave and registrations, as warnings.</summary>
    public static RosterRules Legacy(int minimumRestHours) => new(minimumRestHours, RuleSeverity.Warn, null, RuleSeverity.Warn, null, RuleSeverity.Warn,
        null, RuleSeverity.Warn, RuleSeverity.Warn, RuleSeverity.Warn);

    /// <summary>The days either side of a change the rules need to see.</summary>
    public int ContextDays => Math.Max(7, (MaxConsecutiveNights ?? 0) + 1);

    public static ConflictSeverity Of(RuleSeverity severity) => severity == RuleSeverity.Block ? ConflictSeverity.Error : ConflictSeverity.Warning;
}
