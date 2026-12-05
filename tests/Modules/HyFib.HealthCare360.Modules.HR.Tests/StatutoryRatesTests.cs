using HyFib.HealthCare360.Tests;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Domain.Statutory;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// PF and ESI rates and ceilings as effective-dated configuration, the ESI ceiling for a person with a disability, the
/// contribution-period rule, and the minimum-wage check of a payslip.
/// </summary>
public sealed class StatutoryRatesTests
{
    private static readonly DateOnly April2027 = new(2027, 4, 1);

    private static List<SalaryLineInput> Structure(decimal basic, params SalaryLineInput[] extra) =>
    [
        new("BASIC", "Basic Salary", SalaryComponentKind.Earning, SalaryCalculationType.Fixed, basic, 10),
        new("HRA", "House Rent Allowance", SalaryComponentKind.Earning, SalaryCalculationType.PercentOfBasic, 40, 20, WageTreatment.Excluded),
        new("CONV", "Conveyance", SalaryComponentKind.Earning, SalaryCalculationType.Fixed, 1_600, 30, WageTreatment.Excluded),
        .. extra,
    ];

    private static SalaryLineInput Fixed(string code, decimal amount) => new(code, code, SalaryComponentKind.Earning, SalaryCalculationType.Fixed, amount, 50);

    private static PayrollCalculationResult Calculate(
        List<SalaryLineInput> lines, StatutoryProfile profile, StatutoryRateSet? rates = null, decimal? minimumWage = null, decimal payableDays = 30, int year = 2026, int month = 9) =>
        PayrollCalculator.Calculate(new PayrollCalculationInput(year, month, 30, payableDays, lines, [], profile, 0, null, null, rates, minimumWage));

    private static StatutoryProfile Esi(bool disability = false, bool coveredInPeriod = false) =>
        new(PfApplicable: false, PfOnActualBasic: false, EsiApplicable: true, null, coveredInPeriod, disability);

    // ---- the sets in force --------------------------------------------------------------------------------------------------

    [Fact]
    public void Todays_values_are_the_defaults()
    {
        var set = StatutoryRateSet.Default;

        (set.PfWageCeiling, set.PfEmployeeRate, set.PfEmployerRate).ShouldBe((15_000m, 0.12m, 0.12m));
        (set.EsiWageCeiling, set.EsiDisabilityWageCeiling, set.EsiEmployeeRate, set.EsiEmployerRate).ShouldBe((21_000m, 25_000m, 0.0075m, 0.0325m));
    }

    [Fact]
    public void A_month_uses_the_set_in_force_for_it_and_a_notified_change_applies_from_its_date()
    {
        var notified = StatutoryRateSet.Default with { EffectiveFrom = April2027, PfWageCeiling = 25_000m, EsiWageCeiling = 30_000m, EsiDisabilityWageCeiling = 35_000m };

        StatutoryRateSet.InForce([notified], 2027, 3).PfWageCeiling.ShouldBe(15_000m);
        StatutoryRateSet.InForce([notified], 2027, 4).PfWageCeiling.ShouldBe(25_000m);
        StatutoryRateSet.InForce([notified], 2028, 1).EsiDisabilityWageCeiling.ShouldBe(35_000m);
        StatutoryRateSet.InForce([], 2030, 1).ShouldBe(StatutoryRateSet.Default);
    }

    [Fact]
    public void A_set_saved_for_the_defaults_own_date_replaces_it_and_a_month_before_every_set_takes_the_earliest()
    {
        var corrected = StatutoryRateSet.Default with { PfEmployerRate = 0.1367m };

        StatutoryRateSet.InForce([corrected], 2026, 9).PfEmployerRate.ShouldBe(0.1367m);
        StatutoryRateSet.InForce([], 2015, 1).EffectiveFrom.ShouldBe(StatutoryRateSet.Default.EffectiveFrom);
    }

    [Theory]
    [InlineData(0, 25_000, -0.1, 0.1)]
    [InlineData(15_000, 20_000, 0.12, 0.12)]
    [InlineData(15_000, 25_000, 1.5, 0.12)]
    public void A_set_that_makes_no_sense_is_refused(double pfCeiling, double disabilityCeiling, double pfRate, double esiRate)
    {
        var set = StatutoryRateSet.Default with
        {
            PfWageCeiling = ExactDecimal.From(pfCeiling),
            EsiDisabilityWageCeiling = ExactDecimal.From(disabilityCeiling),
            PfEmployeeRate = ExactDecimal.From(pfRate),
            EsiEmployerRate = ExactDecimal.From(esiRate),
        };

        set.Problem().ShouldNotBeNull();
        StatutoryRateSet.Default.Problem().ShouldBeNull();
    }

    [Fact]
    public void Payroll_takes_pf_at_the_ceiling_and_rates_of_the_month()
    {
        var lines = Structure(30_000);
        var profile = new StatutoryProfile(PfApplicable: true, PfOnActualBasic: false, EsiApplicable: false, null);
        var notified = StatutoryRateSet.Default with { EffectiveFrom = April2027, PfWageCeiling = 25_000m, PfEmployeeRate = 0.10m, PfEmployerRate = 0.11m };
        var sets = new[] { notified };

        var before = Calculate(lines, profile, StatutoryRateSet.InForce(sets, 2027, 3), year: 2027, month: 3);
        var after = Calculate(lines, profile, StatutoryRateSet.InForce(sets, 2027, 4), year: 2027, month: 4);

        (before.PfWage, before.EmployeePf, before.EmployerPf).ShouldBe((15_000m, 1_800m, 1_800m));
        (after.PfWage, after.EmployeePf, after.EmployerPf).ShouldBe((25_000m, 2_500m, 2_750m));
    }

    // ---- ESI ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_person_with_a_disability_is_covered_by_esi_up_to_25000_and_others_up_to_21000()
    {
        // BASIC 16,000 + HRA 6,400 (40 %) + conveyance 1,600 = 24,000 contracted gross.
        var lines = Structure(16_000);

        var ordinary = Calculate(lines, Esi());
        var disabled = Calculate(lines, Esi(disability: true));

        ordinary.EsiWage.ShouldBe(0m);
        ordinary.EmployeeEsi.ShouldBe(0m);
        disabled.EsiWage.ShouldBe(24_000m);
        disabled.EmployeeEsi.ShouldBe(180m);
        disabled.EmployerEsi.ShouldBe(780m);
    }

    [Fact]
    public void The_disability_ceiling_is_a_ceiling_above_it_a_person_with_a_disability_is_not_covered()
    {
        // BASIC 18,000 + HRA 7,200 + conveyance 1,600 = 26,800.
        Calculate(Structure(18_000), Esi(disability: true)).EsiWage.ShouldBe(0m);
        // ₹21,001 is above the ordinary ceiling by a rupee.
        Calculate([new("BASIC", "Basic", SalaryComponentKind.Earning, SalaryCalculationType.Fixed, 21_001, 10)], Esi()).EsiWage.ShouldBe(0m);
        Calculate([new("BASIC", "Basic", SalaryComponentKind.Earning, SalaryCalculationType.Fixed, 25_000, 10)], Esi(disability: true)).EsiWage.ShouldBe(25_000m);
    }

    [Fact]
    public void The_esi_ceilings_and_rates_follow_the_set_in_force()
    {
        var set = StatutoryRateSet.Default with { EsiWageCeiling = 30_000m, EsiDisabilityWageCeiling = 36_000m, EsiEmployeeRate = 0.01m, EsiEmployerRate = 0.03m };
        var lines = Structure(18_000);

        // 26,800 is within the new ordinary ceiling.
        var result = Calculate(lines, Esi(), set);

        result.EsiWage.ShouldBe(26_800m);
        result.EmployeeEsi.ShouldBe(268m);
        result.EmployerEsi.ShouldBe(804m);
    }

    [Fact]
    public void An_employee_covered_at_the_start_of_the_contribution_period_stays_covered_to_its_end()
    {
        // Pay has risen to ₹30,000, above both ceilings, but the employee contributed earlier in the April-September period.
        var lines = Structure(20_000, Fixed("SPECIAL", 2_000));

        Calculate(lines, Esi(coveredInPeriod: false)).EsiWage.ShouldBe(0m);
        Calculate(lines, Esi(coveredInPeriod: true)).EsiWage.ShouldBe(31_600m);
    }

    // ---- minimum wage -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Wages_below_the_minimum_wage_are_short_by_the_difference()
    {
        // Wages are the ₹9,000 basic: the allowances left out (₹5,200) are under half of the ₹14,200 paid.
        var result = Calculate(Structure(9_000), Esi(), minimumWage: 12_000m);

        result.WagesForMinimum.ShouldBe(9_000m);
        result.MinimumWageShortfall.ShouldBe(3_000m);
    }

    [Fact]
    public void Wages_that_reach_the_minimum_wage_or_have_none_set_are_not_short()
    {
        Calculate(Structure(9_000), Esi(), minimumWage: 9_000m).MinimumWageShortfall.ShouldBe(0m);
        Calculate(Structure(9_000), Esi(), minimumWage: null).MinimumWageShortfall.ShouldBe(0m);
    }

    [Fact]
    public void The_minimum_wage_is_pro_rated_by_the_days_paid_so_loss_of_pay_is_not_underpayment()
    {
        // Fifteen days: ₹4,500 of wages against ₹6,000 due (half of ₹12,000).
        Calculate(Structure(9_000), Esi(), minimumWage: 12_000m, payableDays: 15).MinimumWageShortfall.ShouldBe(1_500m);
        MinimumWages.Shortfall(12_000m, 6_000m, 15, 30).ShouldBe(0m);
        MinimumWages.Shortfall(12_000m, 0m, 0, 30).ShouldBe(0m);
    }

    private static MinimumWageSetting Row(string state, StaffCategory category, int year, int month, decimal wage) =>
        new() { StateCode = state, Category = category, EffectiveFrom = new DateOnly(year, month, 1), MonthlyWage = wage };

    [Fact]
    public void The_minimum_wage_is_the_states_and_categorys_in_force_for_the_month_and_zero_means_none()
    {
        var settings = new[]
        {
            Row("TN", StaffCategory.Support, 2026, 4, 11_000m), Row("TN", StaffCategory.Support, 2026, 10, 12_500m), Row("TN", StaffCategory.Nursing, 2026, 4, 14_000m),
            Row("TN", StaffCategory.Support, 2027, 4, 0m),
        };

        MinimumWages.InForce(settings, "TN", StaffCategory.Support, 2026, 3).ShouldBeNull();
        MinimumWages.InForce(settings, "TN", StaffCategory.Support, 2026, 9).ShouldBe(11_000m);
        MinimumWages.InForce(settings, "tn", StaffCategory.Support, 2026, 10).ShouldBe(12_500m);
        MinimumWages.InForce(settings, "TN", StaffCategory.Support, 2027, 5).ShouldBeNull();
        MinimumWages.InForce(settings, "TN", StaffCategory.Nursing, 2026, 9).ShouldBe(14_000m);
        MinimumWages.InForce(settings, "TN", StaffCategory.Medical, 2026, 9).ShouldBeNull();
    }

    [Fact]
    public void A_second_states_minimum_wage_does_not_reach_the_first_states_payslips()
    {
        var settings = new[] { Row("TN", StaffCategory.Support, 2026, 4, 11_000m), Row("KA", StaffCategory.Support, 2026, 4, 15_000m), Row("KA", StaffCategory.Nursing, 2026, 4, 18_000m) };

        MinimumWages.Check(settings, EmploymentType.Permanent, StaffCategory.Support, "TN", 2026, 9).Wage.ShouldBe(11_000m);
        MinimumWages.Check(settings, EmploymentType.Permanent, StaffCategory.Support, "KA", 2026, 9).Wage.ShouldBe(15_000m);

        // A state with only another state's minimum has none of its own: it cannot be compared, not compared with the other state's.
        var kerala = MinimumWages.Check(settings, EmploymentType.Permanent, StaffCategory.Support, "KL", 2026, 9);
        (kerala.Standing, kerala.Wage).ShouldBe((MinimumWageStanding.NoMinimum, (decimal?)null));
        MinimumWages.Check(settings, EmploymentType.Permanent, StaffCategory.Nursing, "TN", 2026, 9).Standing.ShouldBe(MinimumWageStanding.NoMinimum);
    }

    [Fact]
    public void A_payslip_that_cannot_be_compared_with_a_minimum_wage_says_why()
    {
        var settings = new[] { Row("TN", StaffCategory.Support, 2026, 4, 11_000m) };

        MinimumWages.Check(settings, EmploymentType.Permanent, null, "TN", 2026, 9).ShouldSatisfyAllConditions(
            c => c.Standing.ShouldBe(MinimumWageStanding.NoCategory),
            c => c.CannotBeChecked.ShouldBeTrue());
        MinimumWages.Check(settings, EmploymentType.Contract, StaffCategory.Support, null, 2026, 9).Standing.ShouldBe(MinimumWageStanding.NoState);
        MinimumWages.Check(settings, EmploymentType.Contract, StaffCategory.Support, " ", 2026, 9).CannotBeChecked.ShouldBeTrue();
        MinimumWages.Check(settings, EmploymentType.Contract, StaffCategory.Medical, "TN", 2026, 9).Standing.ShouldBe(MinimumWageStanding.NoMinimum);
        MinimumWages.Check(settings, EmploymentType.Contract, StaffCategory.Support, "TN", 2026, 3).Standing.ShouldBe(MinimumWageStanding.NoMinimum);
        MinimumWages.Check(settings, EmploymentType.Contract, StaffCategory.Support, "TN", 2026, 9).ShouldSatisfyAllConditions(
            c => c.Standing.ShouldBe(MinimumWageStanding.Compared),
            c => c.CannotBeChecked.ShouldBeFalse());
    }

    [Fact]
    public void A_trainee_on_a_stipend_is_not_compared_with_a_minimum_wage_and_is_not_held()
    {
        var settings = new[] { Row("TN", StaffCategory.Support, 2026, 4, 11_000m) };

        var trainee = MinimumWages.Check(settings, EmploymentType.Trainee, StaffCategory.Support, "TN", 2026, 9);
        (trainee.Standing, trainee.Wage, trainee.CannotBeChecked).ShouldBe((MinimumWageStanding.Stipend, (decimal?)null, false));
        // Not even without a designation or state: a stipend is not wages.
        MinimumWages.Check(settings, EmploymentType.Trainee, null, null, 2026, 9).Standing.ShouldBe(MinimumWageStanding.Stipend);
        MinimumWages.Hold(trainee, 0m, []).ShouldBeFalse();
        MinimumWages.Check(settings, EmploymentType.Intern, StaffCategory.Support, "TN", 2026, 9).Standing.ShouldBe(MinimumWageStanding.Compared);
    }

    [Fact]
    public void A_payslip_below_the_minimum_or_that_cannot_be_compared_is_held_until_a_second_person_approves_an_exception()
    {
        var compared = new MinimumWageCheck(MinimumWageStanding.Compared, 12_000m, StaffCategory.Support, "TN");
        var noCategory = new MinimumWageCheck(MinimumWageStanding.NoCategory, null, null, "TN");
        var noMinimum = new MinimumWageCheck(MinimumWageStanding.NoMinimum, null, StaffCategory.Support, "TN");

        // Below the minimum: held, unless the exception accepts at least the shortfall.
        MinimumWages.Hold(compared, 3_000m, []).ShouldBeTrue();
        MinimumWages.Hold(compared, 3_000m, [2_000m]).ShouldBeTrue();
        MinimumWages.Hold(compared, 3_000m, [2_000m, 3_000m]).ShouldBeFalse();
        MinimumWages.Hold(compared, 0m, []).ShouldBeFalse();

        // Not comparable: held until an exception (any amount: there is no shortfall to accept) is approved.
        MinimumWages.Hold(noCategory, 0m, []).ShouldBeTrue();
        MinimumWages.Hold(noMinimum, 0m, []).ShouldBeTrue();
        MinimumWages.Hold(noCategory, 0m, [1m]).ShouldBeFalse();
    }

    [Theory]
    [InlineData(11_000, 10_000, false, true)]
    [InlineData(11_000, 11_000, false, false)]
    [InlineData(11_000, 13_000, false, false)]
    [InlineData(11_000, 13_000, true, true)]
    [InlineData(11_000, 0, false, true)]
    [InlineData(0, 12_000, false, false)]
    [InlineData(0, 12_000, true, true)]
    public void A_change_that_lowers_the_minimum_or_reaches_a_payroll_not_yet_approved_waits_for_a_second_approver(
        int inForce, int newWage, bool openPayroll, bool waits) =>
        MinimumWages.ChangeWaits(inForce == 0 ? null : inForce, newWage, openPayroll).ShouldBe(waits);

    [Fact]
    public void The_minimum_wage_is_compared_with_the_regular_wages_not_one_off_arrears()
    {
        // Basic ₹9,000 against a ₹12,000 minimum: ₹3,000 short, and a ₹5,000 arrears payment does not hide it.
        var result = PayrollCalculator.Calculate(new PayrollCalculationInput(2026, 9, 30, 30, Structure(9_000),
            [new PayrollAdjustmentInput("ARREARS", "Arrears", SalaryComponentKind.Earning, 5_000m)], Esi(), 0, null, null, null, 12_000m));

        result.WagesForMinimum.ShouldBe(9_000m);
        result.MinimumWageShortfall.ShouldBe(3_000m);
        result.GrossEarnings.ShouldBe(9_000m + 3_600m + 1_600m + 5_000m);
    }

    // ---- the disability certificate -------------------------------------------------------------------------------------------

    [Fact]
    public void The_higher_esi_ceiling_stops_after_the_disability_certificate_is_valid_until()
    {
        DisabilityEvidence.AppliesTo(true, null, 2026, 9).ShouldBeTrue();
        DisabilityEvidence.AppliesTo(true, new DateOnly(2026, 9, 1), 2026, 9).ShouldBeTrue();
        DisabilityEvidence.AppliesTo(true, new DateOnly(2026, 8, 31), 2026, 9).ShouldBeFalse();
        DisabilityEvidence.AppliesTo(false, new DateOnly(2030, 1, 1), 2026, 9).ShouldBeFalse();

        DisabilityEvidence.Lapsed(true, new DateOnly(2026, 8, 31), 2026, 9).ShouldBeTrue();
        DisabilityEvidence.Lapsed(true, null, 2026, 9).ShouldBeFalse();
        DisabilityEvidence.Lapsed(false, new DateOnly(2020, 1, 1), 2026, 9).ShouldBeFalse();

        // A lapsed certificate is the ordinary ceiling: ₹24,000 is not covered, as without the flag.
        var lines = Structure(16_000);
        Calculate(lines, Esi(disability: DisabilityEvidence.AppliesTo(true, new DateOnly(2026, 8, 31), 2026, 9))).EsiWage.ShouldBe(0m);
        Calculate(lines, Esi(disability: DisabilityEvidence.AppliesTo(true, new DateOnly(2026, 9, 30), 2026, 9))).EsiWage.ShouldBe(24_000m);
    }

    // ---- the TDS projection -------------------------------------------------------------------------------------------------

    [Fact]
    public void The_pf_projected_for_the_rest_of_the_year_follows_the_set_in_force_month_by_month()
    {
        // The ceiling moves from ₹15,000 to ₹25,000 in January 2027. Six months after September 2026: Oct, Nov, Dec at the old
        // ceiling (₹1,800 each), Jan, Feb, Mar at the new (₹20,000 of wages at 12 % = ₹2,400 each).
        var notified = StatutoryRateSet.Default with { EffectiveFrom = new DateOnly(2027, 1, 1), PfWageCeiling = 25_000m };

        StatutoryRateSet.ProjectedEmployeePf([notified], 2026, 9, 6, 20_000m, onActualWages: false).ShouldBe((3 * 1_800m) + (3 * 2_400m));
        StatutoryRateSet.ProjectedEmployeePf([], 2026, 9, 6, 20_000m, onActualWages: false).ShouldBe(6 * 1_800m);
        // From the year's end into the next: December 2026 is month 12, so the projection rolls over to January.
        StatutoryRateSet.ProjectedEmployeePf([notified], 2026, 12, 1, 20_000m, onActualWages: false).ShouldBe(2_400m);
        StatutoryRateSet.ProjectedEmployeePf([notified], 2026, 9, 0, 20_000m, onActualWages: false).ShouldBe(0m);
        StatutoryRateSet.ProjectedEmployeePf([notified], 2026, 9, 6, 20_000m, onActualWages: true).ShouldBe(6 * 2_400m);
    }

    // ---- EPS and EDLI -------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_ecr_reads_the_eps_and_edli_ceilings_and_the_eps_rate_of_the_wage_month()
    {
        var member = new EcrMemberMonth("100123456789", "E1", "Asha", new DateOnly(1990, 1, 1), 40_000m, 30_000m, 3_600m, 3_600m, 0m);
        var start = new DateOnly(2027, 4, 1);

        var today = EcrFile.Line(member, start);
        (today.Eps, today.Edli, today.EpsContribution, today.Difference).ShouldBe((15_000L, 15_000L, 1_250L, 2_350L));

        var notified = StatutoryRateSet.Default with { EffectiveFrom = start, EpsWageCeiling = 25_000m, EdliWageCeiling = 20_000m, EpsRate = 0.1m };
        var changed = EcrFile.Line(member, start, StatutoryRateSet.InForce([notified], 2027, 4));
        (changed.Eps, changed.Edli, changed.EpsContribution, changed.Difference).ShouldBe((25_000L, 20_000L, 2_500L, 1_100L));
        EcrFile.Build([member], 2027, 3, StatutoryRateSet.InForce([notified], 2027, 3)).Lines.Single().Eps.ShouldBe(15_000L);
        EcrFile.Build([member], 2027, 4, StatutoryRateSet.InForce([notified], 2027, 4)).Lines.Single().Eps.ShouldBe(25_000L);
    }

    [Fact]
    public void The_eps_and_edli_defaults_are_todays_values_and_a_nonsense_set_is_refused()
    {
        var set = StatutoryRateSet.Default;

        (set.EpsWageCeiling, set.EdliWageCeiling, set.EpsRate).ShouldBe((15_000m, 15_000m, 0.0833m));
        (set with { EpsWageCeiling = 0 }).Problem().ShouldNotBeNull();
        (set with { EdliWageCeiling = -1 }).Problem().ShouldNotBeNull();
        (set with { EpsRate = 1.2m }).Problem().ShouldNotBeNull();
    }

    [Fact]
    public void A_months_minimum_wage_follows_the_salary_structure_in_force_that_month_not_one_starting_later()
    {
        // Paid in Tamil Nadu to the end of March 2027, then moved to Kerala from April: the March bonus and a settlement
        // with a last day in March use Tamil Nadu's minimum, though the Kerala structure is the newest.
        (DateOnly, DateOnly?, string?)[] structures =
            [(new DateOnly(2025, 4, 1), new DateOnly(2027, 3, 31), "TN"), (April2027, null, "KL")];

        MinimumWages.StateInMonth(structures, 2027, 3).ShouldBe("TN");
        MinimumWages.StateInMonth(structures, 2027, 4).ShouldBe("KL");
        MinimumWages.StateInMonth(structures, 2025, 3).ShouldBeNull("no structure was in force before April 2025");

        // A revision from mid-month counts for that month.
        MinimumWages.StateInMonth([(new DateOnly(2025, 4, 1), new DateOnly(2026, 6, 14), "TN"), (new DateOnly(2026, 6, 15), null, "KA")], 2026, 6)
            .ShouldBe("KA");
    }
}
