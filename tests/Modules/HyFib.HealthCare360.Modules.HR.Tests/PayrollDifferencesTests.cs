using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// What the approval's second look at a payroll compares: the overtime a payslip pays, the requests that pay it, the pay basis and
/// the hours short it charged are changes that send the payroll back to draft, never a difference in TDS alone, since the
/// approval settles the requests of the payslips as processed.
/// </summary>
public sealed class PayrollDifferencesTests
{
    private static readonly PayrollRun November = new() { Year = 2026, Month = 11 };
    private static readonly Employee Staff = new() { EmployeeCode = "E01", JoiningDate = new DateOnly(2024, 4, 1) };
    private static readonly Guid FirstRequest = Guid.CreateVersion7();
    private static readonly Guid SecondRequest = Guid.CreateVersion7();

    private static OvertimePayItem Paid(Guid request, int minutes) =>
        new(request, new DateOnly(2026, 11, 5), minutes, minutes, minutes, 100m, 2.0m, OvertimePay.Amount(minutes, 100m, 2.0m));

    private static Payslip Slip(decimal tds = 500m, int overtimeMinutes = 0, int shortfallMinutes = 0, PayBasis basis = PayBasis.Monthly, params OvertimePayItem[] items) => new()
    {
        Year = 2026,
        Month = 11,
        DaysInMonth = 30,
        PayableDays = 30,
        StandardGross = 30_000m,
        GrossEarnings = 30_000m,
        TotalDeductions = 1_500m + tds,
        Tds = tds,
        NetPay = 28_500m - tds,
        EmployeePf = 1_500m,
        EmployerPf = 1_500m,
        PayBasis = basis,
        ShortfallMinutes = shortfallMinutes,
        OvertimeMinutes = overtimeMinutes,
        OvertimeAmount = items.Sum(i => i.Amount),
        OvertimeItems = [.. items],
    };

    [Fact]
    public void Payslips_alike_with_no_overtime_and_paid_by_the_month_have_no_difference()
    {
        PayrollService.Differences(Slip(), Slip()).ShouldBeEmpty();
        PayrollService.Differences(Slip(overtimeMinutes: 120, items: Paid(FirstRequest, 120)), Slip(overtimeMinutes: 120, items: Paid(FirstRequest, 120)))
            .ShouldBeEmpty();
    }

    [Fact]
    public void Overtime_paid_differently_is_a_difference()
    {
        PayrollService.Differences(Slip(overtimeMinutes: 120, items: Paid(FirstRequest, 120)), Slip(overtimeMinutes: 180, items: Paid(FirstRequest, 180)))
            .ShouldBe(["overtime 2 h then, 3 h now", "overtime requests paid changed"]);
    }

    [Fact]
    public void The_same_hours_paid_for_other_requests_are_a_difference()
    {
        // A request settled by another payroll since, and another one approved: the hours are the same, the requests settled are not.
        PayrollService.Differences(Slip(overtimeMinutes: 120, items: Paid(FirstRequest, 120)), Slip(overtimeMinutes: 120, items: Paid(SecondRequest, 120)))
            .ShouldBe(["overtime requests paid changed"]);

        // A request listed unpaid both times settles nothing either time.
        PayrollService.Differences(Slip(items: Paid(FirstRequest, 0)), Slip()).ShouldBeEmpty();
    }

    [Fact]
    public void The_hours_short_and_the_pay_basis_are_differences()
    {
        PayrollService.Differences(Slip(shortfallMinutes: 90, basis: PayBasis.Hourly), Slip(shortfallMinutes: 120, basis: PayBasis.Hourly))
            .ShouldBe(["short hours 1.5 h then, 2 h now"]);
        PayrollService.Differences(Slip(), Slip(basis: PayBasis.Hourly)).ShouldBe(["paid by the month then, by the hour now"]);
    }

    [Fact]
    public void A_difference_in_tds_alone_is_approved_as_processed_but_not_with_a_change_in_the_overtime_or_the_hours_short()
    {
        // A tax declaration saved since: TDS ₹500 then, ₹600 now, everything else as processed. The months left take it up.
        PayrollService.TdsOnly(November, Staff, Slip(tds: 500m), Slip(tds: 600m)).ShouldBeTrue();
        PayrollService.TdsOnly(November, Staff, Slip(tds: 500m, items: Paid(FirstRequest, 120)), Slip(tds: 600m, items: Paid(FirstRequest, 120))).ShouldBeTrue();

        // Not when what the payroll pays and settles differs too.
        PayrollService.TdsOnly(November, Staff, Slip(tds: 500m, overtimeMinutes: 120), Slip(tds: 600m, overtimeMinutes: 180)).ShouldBeFalse();
        PayrollService.TdsOnly(November, Staff, Slip(tds: 500m, items: Paid(FirstRequest, 120)), Slip(tds: 600m, items: Paid(SecondRequest, 120))).ShouldBeFalse();
        PayrollService.TdsOnly(November, Staff, Slip(tds: 500m, shortfallMinutes: 30), Slip(tds: 600m, shortfallMinutes: 60)).ShouldBeFalse();
        PayrollService.TdsOnly(November, Staff, Slip(tds: 500m), Slip(tds: 600m, basis: PayBasis.Hourly)).ShouldBeFalse();
    }
}
