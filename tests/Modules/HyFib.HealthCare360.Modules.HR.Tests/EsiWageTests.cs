using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// ESI is paid on the month's earned wages, which leave out leave encashment (docs/modules/hr.md, leave encashment) and pay
/// on leaving such as gratuity (ESI Act s.2(22)(d); Code on Social Security s.2(88)(j), (k)). Coverage is still judged on the
/// contracted gross.
/// </summary>
public sealed class EsiWageTests
{
    private static List<SalaryLineInput> Basic(decimal basic) =>
        [new("BASIC", "Basic Salary", SalaryComponentKind.Earning, SalaryCalculationType.Fixed, basic, 10)];

    private static PayrollCalculationResult Calculate(decimal basic, params PayrollAdjustmentInput[] adjustments) =>
        PayrollCalculator.Calculate(new PayrollCalculationInput(2026, 10, 31, 31, Basic(basic), adjustments, new StatutoryProfile(false, false, true, null), 0));

    [Fact]
    public void Leave_encashed_in_service_is_paid_but_kept_out_of_the_esi_wage()
    {
        // ₹15,000 basic and ₹5,000 of leave encashed: gross ₹20,000, ESI on ₹15,000. Employee 0.75 % = ₹112.50, rounded up to ₹113;
        // employer 3.25 % = ₹487.50, ₹488. On ₹20,000 it was ₹150 and ₹650.
        var result = Calculate(15_000, new PayrollAdjustmentInput(SalaryComponent.LeaveEncashmentCode, "Leave encashment", SalaryComponentKind.Earning, 5_000,
            WageTreatment.Excluded));

        (result.GrossEarnings, result.EsiWage, result.EmployeeEsi, result.EmployerEsi).ShouldBe((20_000m, 15_000m, 113m, 488m));
        result.NetPay.ShouldBe(20_000m - 113m);
    }

    [Fact]
    public void Gratuity_paid_with_the_last_salary_is_kept_out_of_the_esi_wage()
    {
        // ₹12,000 basic and ₹50,000 of gratuity (paid on leaving): ESI on ₹12,000, ₹90 and ₹390.
        var result = Calculate(12_000, new PayrollAdjustmentInput("GRATUITY", "Gratuity", SalaryComponentKind.Earning, 50_000, WageTreatment.PaidOnLeaving));

        (result.GrossEarnings, result.EsiWage, result.EmployeeEsi, result.EmployerEsi).ShouldBe((62_000m, 12_000m, 90m, 390m));
    }

    [Fact]
    public void Other_one_off_earnings_stay_in_the_esi_wage()
    {
        // An incentive is pay for the month: ₹15,000 + ₹2,000 = ₹17,000, ₹127.50 → ₹128 and ₹552.50 → ₹553.
        var result = Calculate(15_000, new PayrollAdjustmentInput("INCENTIVE", "Incentive", SalaryComponentKind.Earning, 2_000));

        (result.EsiWage, result.EmployeeEsi, result.EmployerEsi).ShouldBe((17_000m, 128m, 553m));
    }
}
