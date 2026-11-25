using HyFib.HealthCare360.Modules.HR.Domain.Statutory;

namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>
/// Employees' Provident Fund: 12 % of wages from the employee, matched by the employer, on wages capped at the ₹15,000
/// ceiling unless higher contributions are opted for. The rates and the ceiling are the defaults of
/// <see cref="StatutoryRateSet.Default"/>; payroll uses the set in force for its month (<see cref="StatutoryRateSet.InForce"/>),
/// which a notified change replaces from its effective date without a release. Wages are as the Code on Social Security 2020 defines them
/// (s.2(88)), in force since 21 November 2025, not basic pay alone. Contributions are rounded to the nearest rupee as
/// EPFO does.
/// </summary>
public static class ProvidentFund
{
    /// <summary>The default ceiling (<see cref="StatutoryRateSet.Default"/>); payroll reads the one in force for its month.</summary>
    public const decimal WageCeiling = 15_000m;

    public const decimal EmployeeRate = 0.12m;
    public const decimal EmployerRate = 0.12m;

    /// <summary>
    /// The first payroll month PF is taken on wages as the Code defines them: November 2025, the month it came into force
    /// (21 November), whose wages are paid after that day. A month before keeps the rule HC360 applied then, PF on basic
    /// pay, so processing it late, or again after reopening it, does not change what was paid and filed.
    /// </summary>
    public static readonly DateOnly CodeWagesFrom = new(2025, 11, 1);

    /// <summary>Whether the payroll month takes PF on wages as the Code defines them (<see cref="CodeWagesFrom"/>).</summary>
    public static bool OnCodeWages(int year, int month) => new DateOnly(year, month, 1) >= CodeWagesFrom;

    /// <summary>
    /// The month's PF wages: the wages, and of the pay left out of them by clauses (a) to (i), what comes to more than half
    /// of the two together (s.2(88), first proviso).
    /// </summary>
    public static decimal Wages(decimal wages, decimal excluded) => wages + Math.Max(0, excluded - ((wages + excluded) / 2));

    /// <summary>The wages contributions are paid on: up to the ceiling, or in full on actual wages.</summary>
    public static decimal Wage(decimal wages, bool onActualWages) => Wage(wages, onActualWages, WageCeiling);

    /// <summary>The wages contributions are paid on at the given ceiling: up to it, or in full on actual wages.</summary>
    public static decimal Wage(decimal wages, bool onActualWages, decimal wageCeiling) =>
        Math.Max(0, onActualWages ? wages : Math.Min(wages, wageCeiling));

    public static decimal EmployeeContribution(decimal pfWage) => EmployeeContribution(pfWage, EmployeeRate);

    public static decimal EmployeeContribution(decimal pfWage, decimal rate) => RoundRupee(pfWage * rate);

    public static decimal EmployerContribution(decimal pfWage) => EmployerContribution(pfWage, EmployerRate);

    public static decimal EmployerContribution(decimal pfWage, decimal rate) => RoundRupee(pfWage * rate);

    private static decimal RoundRupee(decimal amount) => Math.Round(amount, 0, MidpointRounding.AwayFromZero);
}

/// <summary>
/// Employees' State Insurance (ESI Act 1948): employees whose contracted gross is at most ₹21,000 a month (₹25,000 for a
/// person with a disability, ESIC notification) contribute 0.75 % of the wages actually earned, the employer 3.25 %; these
/// are the defaults of <see cref="StatutoryRateSet.Default"/>, replaced from their effective date by the set in force for the
/// payroll month. Coverage is judged on contracted gross so that a
/// month with loss of pay does not pull someone into ESI. ESIC rounds contributions up to the next rupee.
/// </summary>
public static class EmployeeStateInsurance
{
    public const decimal WageCeiling = 21_000m;

    /// <summary>The default ceiling for an employee recorded as a person with a disability.</summary>
    public const decimal DisabilityWageCeiling = 25_000m;

    public const decimal EmployeeRate = 0.0075m;
    public const decimal EmployerRate = 0.0325m;

    public static bool IsCovered(decimal contractedMonthlyGross) => IsCovered(contractedMonthlyGross, WageCeiling);

    public static bool IsCovered(decimal contractedMonthlyGross, decimal wageCeiling) => contractedMonthlyGross > 0 && contractedMonthlyGross <= wageCeiling;

    public static decimal EmployeeContribution(decimal esiWage) => EmployeeContribution(esiWage, EmployeeRate);

    public static decimal EmployeeContribution(decimal esiWage, decimal rate) => esiWage <= 0 ? 0 : Math.Ceiling(esiWage * rate);

    public static decimal EmployerContribution(decimal esiWage) => EmployerContribution(esiWage, EmployerRate);

    public static decimal EmployerContribution(decimal esiWage, decimal rate) => esiWage <= 0 ? 0 : Math.Ceiling(esiWage * rate);
}
