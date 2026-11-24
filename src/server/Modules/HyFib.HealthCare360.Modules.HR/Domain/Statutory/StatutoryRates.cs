using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Domain.Statutory;

/// <summary>
/// The PF and ESI rates and wage ceilings in force from <see cref="EffectiveFrom"/>. A notified change is a new set with its
/// own effective date (<see cref="StatutoryRateSetting"/>), so a payroll month uses the values of its own time and a month
/// processed again later does not change. <see cref="Default"/> holds today's values, in force from July 2019 (ESI at
/// 0.75 % + 3.25 %; the ₹15,000 PF ceiling and the ₹21,000 ESI ceiling are older and unchanged).
/// </summary>
public sealed record StatutoryRateSet(
    DateOnly EffectiveFrom,
    decimal PfWageCeiling,
    decimal PfEmployeeRate,
    decimal PfEmployerRate,
    decimal EsiWageCeiling,
    decimal EsiDisabilityWageCeiling,
    decimal EsiEmployeeRate,
    decimal EsiEmployerRate,
    decimal EpsWageCeiling = EcrFile.EpsWageCeiling,
    decimal EdliWageCeiling = EcrFile.EdliWageCeiling,
    decimal EpsRate = EcrFile.EpsRate)
{
    public static StatutoryRateSet Default { get; } = new(
        new DateOnly(2019, 7, 1),
        ProvidentFund.WageCeiling, ProvidentFund.EmployeeRate, ProvidentFund.EmployerRate,
        EmployeeStateInsurance.WageCeiling, EmployeeStateInsurance.DisabilityWageCeiling, EmployeeStateInsurance.EmployeeRate, EmployeeStateInsurance.EmployerRate,
        EcrFile.EpsWageCeiling, EcrFile.EdliWageCeiling, EcrFile.EpsRate);

    /// <summary>The ESI ceiling that applies to the employee: the higher one for a person with a disability.</summary>
    public decimal EsiCeilingFor(bool personWithDisability) => personWithDisability ? Math.Max(EsiWageCeiling, EsiDisabilityWageCeiling) : EsiWageCeiling;

    /// <summary>
    /// The set in force for a payroll month: the latest effective on or before its first day, a configured one before the
    /// default on the same date; for a month before every set, the earliest.
    /// </summary>
    public static StatutoryRateSet InForce(IEnumerable<StatutoryRateSet> configured, int year, int month)
    {
        var first = new DateOnly(year, month, 1);
        var all = configured.Append(Default).ToList();
        return all.Where(s => s.EffectiveFrom <= first).OrderByDescending(s => s.EffectiveFrom).ThenBy(s => ReferenceEquals(s, Default) ? 1 : 0).FirstOrDefault()
               ?? all.OrderBy(s => s.EffectiveFrom).First();
    }

    /// <summary>
    /// The employee's PF over <paramref name="months"/> months following (<paramref name="afterYear"/>, <paramref name="afterMonth"/>),
    /// each month at the ceiling and rate of the set in force for that month: a notified change effective later in the year
    /// reaches the months after it, not the ones before (the TDS projection of a year's salary).
    /// </summary>
    public static decimal ProjectedEmployeePf(IEnumerable<StatutoryRateSet> configured, int afterYear, int afterMonth, int months, decimal pfWages, bool onActualWages)
    {
        var sets = configured.ToList();
        var total = 0m;
        for (var i = 1; i <= months; i++)
        {
            var index = (afterYear * 12) + (afterMonth - 1) + i;
            var (year, month) = (index / 12, (index % 12) + 1);
            var set = InForce(sets, year, month);
            total += ProvidentFund.EmployeeContribution(ProvidentFund.Wage(pfWages, onActualWages, set.PfWageCeiling), set.PfEmployeeRate);
        }

        return total;
    }

    /// <summary>Why the set cannot be saved, or null: ceilings above zero, the disability ceiling not below the ordinary one, rates between 0 and 1.</summary>
    public string? Problem()
    {
        if (PfWageCeiling <= 0 || EsiWageCeiling <= 0 || EpsWageCeiling <= 0 || EdliWageCeiling <= 0)
        {
            return "The wage ceilings must be more than zero.";
        }

        if (EsiDisabilityWageCeiling < EsiWageCeiling)
        {
            return "The ESI ceiling for a person with a disability cannot be below the ordinary ceiling.";
        }

        return new[] { PfEmployeeRate, PfEmployerRate, EsiEmployeeRate, EsiEmployerRate, EpsRate }.Any(r => r is < 0m or > 1m)
            ? "Rates are fractions between 0 and 1 (0.12 is 12 %)."
            : null;
    }
}

/// <summary>
/// A notified change to the PF or ESI rates or ceilings, from <see cref="EffectiveFrom"/> (HR payroll set-up). Saving one is
/// guarded by the payroll approval permission and audited with its values.
/// </summary>
public sealed class StatutoryRateSetting : AuditableEntity
{
    public DateOnly EffectiveFrom { get; set; }
    public decimal PfWageCeiling { get; set; }
    public decimal PfEmployeeRate { get; set; }
    public decimal PfEmployerRate { get; set; }
    public decimal EsiWageCeiling { get; set; }
    public decimal EsiDisabilityWageCeiling { get; set; }
    public decimal EsiEmployeeRate { get; set; }
    public decimal EsiEmployerRate { get; set; }
    public decimal EpsWageCeiling { get; set; }
    public decimal EdliWageCeiling { get; set; }
    public decimal EpsRate { get; set; }
    public string? Notes { get; set; }

    public StatutoryRateSet ToSet() => new(EffectiveFrom, PfWageCeiling, PfEmployeeRate, PfEmployerRate, EsiWageCeiling, EsiDisabilityWageCeiling, EsiEmployeeRate, EsiEmployerRate,
        EpsWageCeiling, EdliWageCeiling, EpsRate);
}

/// <summary>
/// A state's minimum monthly wage for a staff category from <see cref="EffectiveFrom"/>. Minimum wages are notified per state
/// (professional tax slabs are keyed the same way), so a second state's minimum never reaches the first state's payroll;
/// the state of a payslip is the professional-tax state of the employee's salary structure. An amount of 0 means no minimum
/// is set for the category from then on. The bonus register and the full-and-final settlement default their minimum wage
/// from here as well.
/// </summary>
public sealed class MinimumWageSetting : AuditableEntity
{
    public string StateCode { get; set; } = string.Empty;
    public StaffCategory Category { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public decimal MonthlyWage { get; set; }
    public string? Notes { get; set; }
}

/// <summary>Why a payslip was or was not compared with a minimum wage.</summary>
public enum MinimumWageStanding
{
    /// <summary>Compared with the minimum wage in force for the state and category.</summary>
    Compared = 0,

    /// <summary>The employee is a trainee paid a stipend (Apprentices Act 1961), not wages: not compared.</summary>
    Stipend,

    /// <summary>No designation (or a deleted one), so there is no category to look the minimum up by.</summary>
    NoCategory,

    /// <summary>The salary structure carries no state (professional-tax state), so there is no state to look the minimum up by.</summary>
    NoState,

    /// <summary>No minimum is set for the state and category for the month.</summary>
    NoMinimum,
}

/// <summary>What a payslip is compared with, or why it cannot be.</summary>
public sealed record MinimumWageCheck(MinimumWageStanding Standing, decimal? Wage, StaffCategory? Category, string? StateCode)
{
    /// <summary>The payslip cannot be compared with a minimum wage, and is held like one below it (an approved exception releases it).</summary>
    public bool CannotBeChecked => Standing is MinimumWageStanding.NoCategory or MinimumWageStanding.NoState or MinimumWageStanding.NoMinimum;
}

/// <summary>The minimum wage for a payroll month (pure, unit-tested).</summary>
public static class MinimumWages
{
    /// <summary>Whether the employment is a stipend, not wages: a trainee under the Apprentices Act is not paid the minimum wage.</summary>
    public static bool IsStipend(EmploymentType type) => type == EmploymentType.Trainee;

    /// <summary>
    /// The state whose minimum wage applies to the employee for the month: the professional-tax state of the salary structure
    /// in force during it (the latest begun by its last day and not ended before its first). A structure that starts later, or
    /// one already ended, does not count; null when none was in force.
    /// </summary>
    public static string? StateInMonth(IEnumerable<(DateOnly From, DateOnly? To, string? State)> structures, int year, int month)
    {
        ArgumentNullException.ThrowIfNull(structures);
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        return structures.Where(s => s.From <= last && (s.To is null || s.To >= first)).OrderByDescending(s => s.From).Select(s => s.State).FirstOrDefault();
    }

    /// <summary>The minimum monthly wage of the state and category in force for the month, or null when none is set.</summary>
    public static decimal? InForce(IEnumerable<MinimumWageSetting> settings, string stateCode, StaffCategory category, int year, int month)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var first = new DateOnly(year, month, 1);
        var found = settings
            .Where(s => s.Category == category && string.Equals(s.StateCode, stateCode, StringComparison.OrdinalIgnoreCase) && s.EffectiveFrom <= first)
            .OrderByDescending(s => s.EffectiveFrom).FirstOrDefault();
        return found is { MonthlyWage: > 0 } ? found.MonthlyWage : null;
    }

    /// <summary>What a payslip of the month is compared with: the minimum of the employee's state and category, or why none.</summary>
    public static MinimumWageCheck Check(IEnumerable<MinimumWageSetting> settings, EmploymentType employment, StaffCategory? category, string? stateCode, int year, int month)
    {
        if (IsStipend(employment))
        {
            return new MinimumWageCheck(MinimumWageStanding.Stipend, null, category, stateCode);
        }

        if (category is not { } known)
        {
            return new MinimumWageCheck(MinimumWageStanding.NoCategory, null, null, stateCode);
        }

        if (string.IsNullOrWhiteSpace(stateCode))
        {
            return new MinimumWageCheck(MinimumWageStanding.NoState, null, known, null);
        }

        var wage = InForce(settings, stateCode, known, year, month);
        return wage is null
            ? new MinimumWageCheck(MinimumWageStanding.NoMinimum, null, known, stateCode)
            : new MinimumWageCheck(MinimumWageStanding.Compared, wage, known, stateCode);
    }

    /// <summary>
    /// Whether a payslip is held: its wages are short of the minimum by more than any approved exception accepts, or it cannot
    /// be compared with a minimum at all (no category, no state, no minimum set) and no exception has been approved.
    /// <paramref name="exceptions"/> are the amounts of the approved exceptions (each accepts a shortfall up to its amount).
    /// </summary>
    public static bool Hold(MinimumWageCheck check, decimal shortfall, IReadOnlyCollection<decimal> exceptions)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(exceptions);
        if (shortfall > 0m)
        {
            return exceptions.DefaultIfEmpty(0m).Max() < shortfall;
        }

        return check.CannotBeChecked && exceptions.Count == 0;
    }

    /// <summary>
    /// Whether a change to a minimum wage waits for a second payroll approver: it lowers the minimum in force on its date (or
    /// clears it), or it takes effect for a month whose payroll is not yet approved. Either way one approver could otherwise
    /// lower the minimum to get round the two-person exception for pay below it.
    /// </summary>
    public static bool ChangeWaits(decimal? inForceOnThatDate, decimal newWage, bool payrollNotYetApprovedFromThatMonth) =>
        newWage < (inForceOnThatDate ?? 0m) || payrollNotYetApprovedFromThatMonth;

    /// <summary>
    /// What the month's wages fall short of the minimum by, with the minimum pro-rated by the days paid (loss of pay is not
    /// underpayment); 0 when they reach it.
    /// </summary>
    public static decimal Shortfall(decimal minimumMonthlyWage, decimal wages, decimal payableDays, int daysInMonth)
    {
        if (daysInMonth <= 0)
        {
            return 0m;
        }

        var due = Money.Round(minimumMonthlyWage * Math.Clamp(payableDays, 0, daysInMonth) / daysInMonth);
        return Math.Max(0m, due - wages);
    }
}

/// <summary>The evidence for the higher ESI ceiling of a person with a disability (pure, unit-tested).</summary>
public static class DisabilityEvidence
{
    /// <summary>
    /// Whether the higher ceiling applies to the payroll month: recorded as a person with a disability, and the certificate not
    /// expired before the month began (no valid-until date: a permanent certificate).
    /// </summary>
    public static bool AppliesTo(bool hasDisability, DateOnly? validUntil, int year, int month) =>
        hasDisability && (validUntil is null || validUntil >= new DateOnly(year, month, 1));

    /// <summary>Recorded as a person with a disability, but the certificate lapsed before the month: the ordinary ceiling applies.</summary>
    public static bool Lapsed(bool hasDisability, DateOnly? validUntil, int year, int month) =>
        hasDisability && !AppliesTo(hasDisability, validUntil, year, month);
}
