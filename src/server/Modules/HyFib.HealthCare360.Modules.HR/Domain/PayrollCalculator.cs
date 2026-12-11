using HyFib.HealthCare360.Modules.HR.Domain.Statutory;

namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>A pay head from the employee's salary structure.</summary>
public sealed record SalaryLineInput(
    string Code,
    string Name,
    SalaryComponentKind Kind,
    SalaryCalculationType CalculationType,
    decimal Value,
    int SortOrder,
    WageTreatment Treatment = WageTreatment.Wages);

/// <summary>A one-off earning or deduction for the month (arrears, canteen credit…).</summary>
public sealed record PayrollAdjustmentInput(string Code, string Name, SalaryComponentKind Kind, decimal Amount, WageTreatment Treatment = WageTreatment.Wages);

/// <param name="EsiCoveredInPeriod">
/// Covered by ESI earlier in the same contribution period (April–September, October–March): coverage lasts to the period's
/// end even when pay rises above the ceiling (ESI Act s.2(9), proviso).
/// </param>
/// <param name="PersonWithDisability">
/// Recorded as a person with a disability: ESI coverage is judged on the higher ceiling (<see cref="StatutoryRateSet.EsiDisabilityWageCeiling"/>).
/// </param>
public sealed record StatutoryProfile(
    bool PfApplicable, bool PfOnActualBasic, bool EsiApplicable, ProfessionalTaxSchedule? ProfessionalTax, bool EsiCoveredInPeriod = false,
    bool PersonWithDisability = false);

/// <summary>
/// One salary structure in force for part of the payroll month (a revision from the 16th: the old one to the 15th, the new one
/// after), and the days payable under it (its days on the rolls less the loss of pay that fell in them).
/// </summary>
public sealed record StructurePart(IReadOnlyList<SalaryLineInput> Lines, decimal PayableDays);

/// <param name="Lines">The salary structure in force at the month's end: its deductions, its full monthly amounts (the
/// contracted gross ESI coverage and the TDS projection read) and, when <paramref name="Parts"/> is not given, its earnings
/// over <paramref name="PayableDays"/>.</param>
/// <param name="PayableDays">The month's payable days, all structures together.</param>
/// <param name="Parts">Every structure in force during the month, in order, each paying its earnings for its own payable days;
/// null when one structure was in force all month.</param>
/// <param name="HalfYear">The employee's time on the rolls in the half-year, for a half-yearly professional tax; null when not known.</param>
public sealed record PayrollCalculationInput(
    int Year,
    int Month,
    int DaysInMonth,
    decimal PayableDays,
    IReadOnlyList<SalaryLineInput> Lines,
    IReadOnlyList<PayrollAdjustmentInput> Adjustments,
    StatutoryProfile Statutory,
    decimal MonthlyTds,
    decimal? TdsOverride = null,
    decimal? EarlierHalfYearGross = null,
    StatutoryRateSet? Rates = null,
    decimal? MinimumWage = null,
    IReadOnlyList<StructurePart>? Parts = null,
    HalfYearService? HalfYear = null);

public sealed record CalculatedPayLine(
    string Code,
    string Name,
    SalaryComponentKind Kind,
    decimal FullAmount,
    decimal Amount,
    bool IsStatutory,
    int SortOrder);

public sealed record PayrollCalculationResult(
    IReadOnlyList<CalculatedPayLine> Lines,
    decimal StandardGross,
    decimal GrossEarnings,
    decimal TotalDeductions,
    decimal NetPay,
    decimal PfWage,
    decimal EmployeePf,
    decimal EmployerPf,
    decimal EsiWage,
    decimal EmployeeEsi,
    decimal EmployerEsi,
    decimal ProfessionalTax,
    decimal Tds,
    IReadOnlyList<string> Warnings,
    bool HasErrors,
    decimal MinimumWageShortfall = 0m,
    decimal WagesForMinimum = 0m);

/// <summary>
/// Computes one payslip (HR-06/07). Earnings from the structure are pro-rated by payable days ÷ days in month, and when the
/// structure was revised during the month each structure pays for its own days (<see cref="StructurePart"/>); percentage heads
/// are a percentage of basic. One-off inputs are added as they are. Statutory deductions follow:
/// PF on the month's wages (<see cref="ProvidentFund.Wages"/>; the ceiling in force), ESI on earned gross less leave encashment
/// and pay on leaving, when contracted gross is within the ceiling in force (higher for a person with a disability), state
/// professional tax (a half-yearly one on the employee's time in the half-year, <see cref="HalfYearService"/>), and the
/// projected monthly TDS (or this month's override). Structure
/// deductions are not pro-rated. A negative net pay is reported as an error rather than silently capped, because it
/// means the inputs are wrong.
/// </summary>
public static class PayrollCalculator
{
    public const string BasicCode = SalaryComponent.BasicCode;

    public static PayrollCalculationResult Calculate(PayrollCalculationInput input)
    {
        var warnings = new List<string>();
        var hasErrors = false;
        var lines = new List<CalculatedPayLine>();

        var basicLine = input.Lines.FirstOrDefault(l => l.Code == BasicCode && l.Kind == SalaryComponentKind.Earning);
        if (basicLine is null || basicLine.CalculationType != SalaryCalculationType.Fixed)
        {
            warnings.Add("The salary structure has no fixed BASIC component.");
            hasErrors = true;
        }

        var fullBasic = FixedBasic(input.Lines);
        if (input.PayableDays <= 0)
        {
            warnings.Add("No payable days this month.");
        }

        // Each structure in force during the month pays its earnings for its own payable days (a revision from the 16th: the
        // old pay to the 15th, the new after it); a structure in force all month pays them over the month's payable days.
        var parts = input.Parts is { Count: > 0 } given ? given : [new StructurePart(input.Lines, input.PayableDays)];
        var earnedBasic = parts.Sum(p => Money.Round(FixedBasic(p.Lines) * Factor(p.PayableDays, input.DaysInMonth)));
        var standardGross = input.Lines.Where(l => l.Kind == SalaryComponentKind.Earning).Sum(l => FullAmount(l, fullBasic));
        var earned = new List<(string Code, decimal Amount, WageTreatment Treatment)>();

        // The salary structure's own earnings, without the month's one-off adjustments (arrears, incentives): the regular wages
        // the minimum wage is compared with.
        var regular = new List<(string Code, decimal Amount, WageTreatment Treatment)>();
        foreach (var (line, treatment) in Earnings(parts, input.Lines, input.DaysInMonth))
        {
            lines.Add(line);
            earned.Add((line.Code, line.Amount, treatment));
            regular.Add(earned[^1]);
        }

        foreach (var adjustment in input.Adjustments.Where(a => a.Kind == SalaryComponentKind.Earning && a.Amount != 0))
        {
            lines.Add(new CalculatedPayLine(adjustment.Code, adjustment.Name, SalaryComponentKind.Earning, 0, Money.Round(adjustment.Amount), false, 500));
            earned.Add((adjustment.Code, lines[^1].Amount, adjustment.Treatment));
        }

        var gross = lines.Where(l => l.Kind == SalaryComponentKind.Earning).Sum(l => l.Amount);

        // A month before the Code keeps PF on basic pay, as it was paid and filed then.
        var pfWages = ProvidentFund.OnCodeWages(input.Year, input.Month)
            ? Money.Round(ProvidentFund.Wages(
                earned.Where(e => e.Treatment == WageTreatment.Wages).Sum(e => e.Amount),
                earned.Where(e => e.Treatment == WageTreatment.Excluded).Sum(e => e.Amount)))
            : earnedBasic;
        var rates = input.Rates ?? StatutoryRateSet.Default;
        var pfWage = input.Statutory.PfApplicable ? ProvidentFund.Wage(pfWages, input.Statutory.PfOnActualBasic, rates.PfWageCeiling) : 0;
        var employeePf = ProvidentFund.EmployeeContribution(pfWage, rates.PfEmployeeRate);
        var employerPf = ProvidentFund.EmployerContribution(pfWage, rates.PfEmployerRate);

        // ESI is on the month's earned wages: leave encashment and pay on leaving (gratuity, retrenchment compensation) are paid
        // but are not ESI wages (ESI Act s.2(22)(d); Code on Social Security s.2(88)(j), (k); docs/modules/hr.md).
        var esiCovered = input.Statutory.EsiApplicable
                         && (EmployeeStateInsurance.IsCovered(standardGross, rates.EsiCeilingFor(input.Statutory.PersonWithDisability)) || input.Statutory.EsiCoveredInPeriod);
        var outsideEsiWages = earned.Where(e => e.Code == SalaryComponent.LeaveEncashmentCode || e.Treatment == WageTreatment.PaidOnLeaving).Sum(e => e.Amount);
        var esiWage = esiCovered ? Math.Max(0, gross - outsideEsiWages) : 0;
        var employeeEsi = EmployeeStateInsurance.EmployeeContribution(esiWage, rates.EsiEmployeeRate);
        var employerEsi = EmployeeStateInsurance.EmployerContribution(esiWage, rates.EsiEmployerRate);

        // The month's regular wages (the structure's earnings, not one-off arrears or incentives, which could hide a shortfall of
        // the regular wage) against the state's minimum wage for the employee's category, pro-rated by the days paid.
        var minimumWages = Money.Round(ProvidentFund.Wages(
            regular.Where(e => e.Treatment == WageTreatment.Wages).Sum(e => e.Amount),
            regular.Where(e => e.Treatment == WageTreatment.Excluded).Sum(e => e.Amount)));
        var shortfall = input.MinimumWage is { } minimum ? MinimumWages.Shortfall(minimum, minimumWages, input.PayableDays, input.DaysInMonth) : 0m;

        var halfYearIncome = input.EarlierHalfYearGross is { } earlier ? earlier + gross : (decimal?)null;
        var professionalTax = ProfessionalTaxCalculator.Compute(input.Statutory.ProfessionalTax, input.Month, gross, halfYearIncome, input.HalfYear);
        var tds = Money.Round(Math.Max(0, input.TdsOverride ?? input.MonthlyTds));

        AddStatutory(lines, SalaryComponent.PfCode, "Provident Fund (employee)", employeePf, 900);
        AddStatutory(lines, SalaryComponent.EsiCode, "ESI (employee)", employeeEsi, 910);
        AddStatutory(lines, SalaryComponent.ProfessionalTaxCode, "Professional Tax", professionalTax, 920);
        AddStatutory(lines, SalaryComponent.TdsCode, "Income Tax (TDS)", tds, 930);

        foreach (var line in input.Lines.Where(l => l.Kind == SalaryComponentKind.Deduction).OrderBy(l => l.SortOrder))
        {
            var amount = line.CalculationType == SalaryCalculationType.PercentOfBasic ? Money.PercentOf(earnedBasic, line.Value) : Money.Round(line.Value);
            lines.Add(new CalculatedPayLine(line.Code, line.Name, SalaryComponentKind.Deduction, FullAmount(line, fullBasic), amount, false, 940 + line.SortOrder));
        }

        foreach (var adjustment in input.Adjustments.Where(a => a.Kind == SalaryComponentKind.Deduction && a.Amount != 0))
        {
            lines.Add(new CalculatedPayLine(adjustment.Code, adjustment.Name, SalaryComponentKind.Deduction, 0, Money.Round(adjustment.Amount), false, 990));
        }

        var deductions = lines.Where(l => l.Kind == SalaryComponentKind.Deduction).Sum(l => l.Amount);
        var net = gross - deductions;
        if (net < 0)
        {
            warnings.Add($"Deductions exceed earnings by ₹{Money.FormatInr(-net)}. Reduce the recoveries or TDS for this month.");
            hasErrors = true;
        }

        return new PayrollCalculationResult(
            lines, standardGross, gross, deductions, net, pfWage, employeePf, employerPf, esiWage, employeeEsi, employerEsi,
            professionalTax, tds, warnings, hasErrors, shortfall, minimumWages);
    }

    /// <summary>
    /// A structure's earnings for a full month, each head as the calculation resolves it (a fixed amount, or a percentage of the
    /// fixed basic), whatever the month's attendance: what the hourly wage of overtime is worked out from
    /// (<see cref="OvertimePay.HourlyWage"/>), so the two can never read a percentage head differently.
    /// </summary>
    public static IReadOnlyList<(SalaryLineInput Line, decimal Amount)> FullMonthEarnings(IReadOnlyList<SalaryLineInput> lines)
    {
        var basic = FixedBasic(lines);
        return [.. lines.Where(l => l.Kind == SalaryComponentKind.Earning).Select(l => (l, FullAmount(l, basic)))];
    }

    private static decimal FullAmount(SalaryLineInput line, decimal fullBasic) =>
        line.CalculationType == SalaryCalculationType.PercentOfBasic ? Money.PercentOf(fullBasic, line.Value) : Money.Round(line.Value);

    /// <summary>A structure's fixed monthly basic (percentage heads are a percentage of it); 0 without one.</summary>
    private static decimal FixedBasic(IReadOnlyList<SalaryLineInput> lines) =>
        lines.FirstOrDefault(l => l.Code == BasicCode && l.Kind == SalaryComponentKind.Earning) is { CalculationType: SalaryCalculationType.Fixed } basic ? basic.Value : 0;

    /// <summary>The share of a month's pay that <paramref name="payableDays"/> earn.</summary>
    private static decimal Factor(decimal payableDays, int daysInMonth) => daysInMonth <= 0 ? 0 : Math.Clamp(payableDays, 0, daysInMonth) / daysInMonth;

    /// <summary>
    /// The structures' earnings for the month, one line per pay head: what each structure earned for its own payable days, added
    /// up, with the full monthly amount of the last structure that paid the head (the one in force at the month's end, for a head
    /// it has). In the order of the structure in force at the month's end, then the heads only an earlier structure paid.
    /// </summary>
    private static List<(CalculatedPayLine Line, WageTreatment Treatment)> Earnings(
        IReadOnlyList<StructurePart> parts, IReadOnlyList<SalaryLineInput> current, int daysInMonth)
    {
        var earned = new Dictionary<string, (CalculatedPayLine Line, WageTreatment Treatment)>(StringComparer.Ordinal);
        var firstSeen = new List<string>();
        foreach (var part in parts)
        {
            var basic = FixedBasic(part.Lines);
            var factor = Factor(part.PayableDays, daysInMonth);
            foreach (var line in part.Lines.Where(l => l.Kind == SalaryComponentKind.Earning).OrderBy(l => l.SortOrder))
            {
                var full = FullAmount(line, basic);
                var amount = Money.Round(full * factor);
                if (earned.TryGetValue(line.Code, out var before))
                {
                    earned[line.Code] = (before.Line with { Name = line.Name, FullAmount = full, Amount = before.Line.Amount + amount, SortOrder = line.SortOrder }, line.Treatment);
                }
                else
                {
                    earned[line.Code] = (new CalculatedPayLine(line.Code, line.Name, SalaryComponentKind.Earning, full, amount, false, line.SortOrder), line.Treatment);
                    firstSeen.Add(line.Code);
                }
            }
        }

        var currentCodes = current.Where(l => l.Kind == SalaryComponentKind.Earning).OrderBy(l => l.SortOrder).Select(l => l.Code).ToList();
        return [.. currentCodes.Where(earned.ContainsKey).Concat(firstSeen.Where(c => !currentCodes.Contains(c))).Distinct().Select(c => earned[c])];
    }

    private static void AddStatutory(List<CalculatedPayLine> lines, string code, string name, decimal amount, int sortOrder)
    {
        if (amount > 0)
        {
            lines.Add(new CalculatedPayLine(code, name, SalaryComponentKind.Deduction, amount, amount, true, sortOrder));
        }
    }
}
