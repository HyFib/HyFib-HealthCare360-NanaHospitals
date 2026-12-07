namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>
/// The terms overtime is paid and applied for on, from one date: how many working hours make a month (the divisor of the hourly
/// wage), the multiple of the hourly wage paid for an overtime hour, the block overtime is paid in, and how long after the day
/// worked it can still be applied for. A value, so the payroll and the requests read the terms of a date without knowing where
/// they were saved. <see cref="Default"/> is what a hospital that has saved no policy works on.
/// </summary>
/// <param name="StandardMonthlyHours">Working hours of a month, the divisor of the hourly wage. 208 is 26 days of 8 hours.</param>
/// <param name="RateMultiplier">
/// The multiple of the hourly wage paid for an overtime hour. The Code on Wages, 2019 (s. 14) makes it at least twice the
/// ordinary rate for an employee it covers, so 2.0 is the default; the policy allows 1.0 to 4.0 only because some staff are
/// not covered by the Code and a hospital may pay them on other terms.
/// </param>
/// <param name="BlockMinutes">Overtime is paid in whole blocks of this many minutes; a part block is not paid.</param>
/// <param name="ApplyWithinDays">How many days after the day worked overtime can still be applied for, so months can close.</param>
public sealed record OvertimeTerms(decimal StandardMonthlyHours, decimal RateMultiplier, int BlockMinutes, int ApplyWithinDays)
{
    /// <summary>26 working days of 8 hours, the divisor the Code on Wages hourly wage is usually worked out on.</summary>
    public const decimal DefaultStandardMonthlyHours = 208m;

    /// <summary>The Code on Wages 2019 (s. 14) rate: twice the ordinary hourly wage.</summary>
    public const decimal DefaultRateMultiplier = 2.0m;

    public const int DefaultBlockMinutes = 30;
    public const int DefaultApplyWithinDays = 7;

    /// <summary>The longest the policy lets overtime be applied for after the day worked.</summary>
    public const int MaxApplyWithinDays = 31;

    /// <summary>The block lengths the policy allows, in minutes: those that divide an hour.</summary>
    public static IReadOnlyList<int> AllowedBlocks { get; } = [1, 5, 10, 15, 30, 60];

    /// <summary>The terms before a hospital saves a policy.</summary>
    public static OvertimeTerms Default { get; } = new(DefaultStandardMonthlyHours, DefaultRateMultiplier, DefaultBlockMinutes, DefaultApplyWithinDays);

    /// <summary>Minutes of a standard working day: the month's hours over its 26 working days, to the nearest minute.</summary>
    public int StandardDayMinutes => (int)Math.Round(StandardMonthlyHours * 60m / 26m, MidpointRounding.AwayFromZero);

    /// <summary>Why these terms cannot be saved (the first thing wrong), or null when they are fine.</summary>
    public string? Problem()
    {
        if (StandardMonthlyHours is < 100m or > 300m)
        {
            return "The working hours of a month are between 100 and 300.";
        }

        if (RateMultiplier is < 1.0m or > 4.0m)
        {
            return "The overtime rate is between 1 and 4 times the hourly wage.";
        }

        if (!AllowedBlocks.Contains(BlockMinutes))
        {
            return "Pay overtime in blocks of 1, 5, 10, 15, 30 or 60 minutes.";
        }

        return ApplyWithinDays is < 0 or > MaxApplyWithinDays ? "Overtime can be applied for up to 31 days after the day worked." : null;
    }

    /// <summary>
    /// The terms in force on <paramref name="date"/>: the policy with the latest effective date on or before it, or
    /// <see cref="Default"/> when there is none. A policy applies from its date until the next one's, so a request or a payslip
    /// of an earlier month keeps the terms it was made under.
    /// </summary>
    public static OvertimeTerms InForce(IEnumerable<OvertimePolicy> policies, DateOnly date) =>
        policies.Where(p => p.EffectiveFrom <= date).MaxBy(p => p.EffectiveFrom)?.Terms ?? Default;
}

/// <summary>
/// A version of a facility's overtime terms, from <see cref="EffectiveFrom"/> (HR payroll set-up). A version is added, never
/// edited: the terms of a month already worked out stay as they were, and the history of what was paid on what terms stays
/// whole. Adding one is guarded by the payroll approval permission and is refused when a payroll of its month or a later one is
/// already approved, because the terms would no longer match what was paid.
/// </summary>
public sealed class OvertimePolicy : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }

    /// <summary>The first day the terms apply (the first day of a month).</summary>
    public DateOnly EffectiveFrom { get; set; }

    public decimal StandardMonthlyHours { get; set; } = OvertimeTerms.DefaultStandardMonthlyHours;
    public decimal RateMultiplier { get; set; } = OvertimeTerms.DefaultRateMultiplier;
    public int BlockMinutes { get; set; } = OvertimeTerms.DefaultBlockMinutes;
    public int ApplyWithinDays { get; set; } = OvertimeTerms.DefaultApplyWithinDays;
    public string? Notes { get; set; }

    public OvertimeTerms Terms => new(StandardMonthlyHours, RateMultiplier, BlockMinutes, ApplyWithinDays);
}
