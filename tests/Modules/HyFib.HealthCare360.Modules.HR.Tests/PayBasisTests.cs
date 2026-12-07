using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Approvals;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// The pay basis of a salary structure: by the month unless chosen otherwise, whatever was saved before the basis existed, and
/// read by the day's attendance only where it pays on it. A structure paid by the month with no approved overtime is paid exactly
/// as it was.
/// </summary>
public sealed class PayBasisTests
{
    private static readonly Guid Basic = Guid.CreateVersion7();

    private static SaveSalaryStructureRequest Structure(PayBasis basis = PayBasis.Monthly) =>
        new(new DateOnly(2026, 11, 1), null, 0, true, false, false, "TN", null, [new SalaryStructureLineInput(Basic, 20_800)], basis);

    [Fact]
    public void A_structure_change_waiting_for_approval_from_before_the_pay_basis_still_means_by_the_month()
    {
        // The JSON of a change asked for before the basis existed: no payBasis in it.
        var saved = $$"""
            {"employeeId":"{{Guid.CreateVersion7()}}","structure":{"effectiveFrom":"2026-11-01","annualCtc":null,"monthlyTds":0,"pfApplicable":true,
            "pfOnActualBasic":false,"esiApplicable":false,"professionalTaxState":"TN","notes":null,"lines":[{"salaryComponentId":"{{Basic}}","value":20800}]},
            "latestFrom":null}
            """;

        var payload = ApprovalPayload.Read<SalaryStructurePayload>(saved);

        payload.Structure.PayBasis.ShouldBe(PayBasis.Monthly);
        payload.Structure.Lines.ShouldHaveSingleItem().Value.ShouldBe(20_800m);

        // One asked for now keeps its basis.
        var hourly = payload with { Structure = Structure(PayBasis.Hourly) };
        ApprovalPayload.Read<SalaryStructurePayload>(ApprovalPayload.Write(hourly)).Structure.PayBasis.ShouldBe(PayBasis.Hourly);
    }

    [Fact]
    public void A_pay_basis_that_does_not_exist_is_refused()
    {
        var validator = new SaveSalaryStructureRequestValidator();

        validator.Validate(Structure()).IsValid.ShouldBeTrue();
        validator.Validate(Structure(PayBasis.Hourly)).IsValid.ShouldBeTrue();
        validator.Validate(Structure((PayBasis)7)).Errors.ShouldContain(e => e.PropertyName == nameof(SaveSalaryStructureRequest.PayBasis));
    }

    [Fact]
    public void A_change_in_the_hours_short_changes_pay_only_for_staff_paid_by_the_hour()
    {
        AttendanceService.ChangesPay(0, 0, 0, 0, false, 30, 45, paidByTheHour: true).ShouldBeTrue();
        AttendanceService.ChangesPay(0, 0, 0, 0, false, 30, 45, paidByTheHour: false).ShouldBeFalse();
        AttendanceService.ChangesPay(0, 0, 0, 0, false, 30, 30, paidByTheHour: true).ShouldBeFalse();

        // Worked out for the first time on a day computed before hours short were recorded: a payroll by the hour refused the day.
        AttendanceService.ChangesPay(0, 0, 0, 0, false, null, 45, paidByTheHour: true).ShouldBeFalse();
    }

    [Fact]
    public void Loss_of_pay_always_changes_pay_and_overtime_where_it_was_approved()
    {
        AttendanceService.ChangesPay(0, 1, 0, 0, false, 0, 0, paidByTheHour: false).ShouldBeTrue();
        AttendanceService.ChangesPay(0, 0, 60, 90, true, 0, 0, paidByTheHour: false).ShouldBeTrue();
        AttendanceService.ChangesPay(0, 0, 60, 90, false, 0, 0, paidByTheHour: false).ShouldBeFalse();
    }

    [Fact]
    public void A_structure_paid_by_the_hour_at_any_time_of_a_month_has_every_day_of_the_month_read_by_the_hour()
    {
        // Paid by the hour from 16 November: the month's loss of pay is worked out on the structure in force at its end, from the
        // hours short of every day of it.
        (DateOnly, DateOnly?)[] fromTheSixteenth = [(new DateOnly(2026, 11, 16), null)];
        AttendanceService.PaidByTheHourIn(fromTheSixteenth, new DateOnly(2026, 11, 3)).ShouldBeTrue();
        AttendanceService.PaidByTheHourIn(fromTheSixteenth, new DateOnly(2026, 10, 31)).ShouldBeFalse();

        // By the hour until 15 October: the part of October it pays reads them.
        (DateOnly, DateOnly?)[] untilTheFifteenth = [(new DateOnly(2026, 4, 1), new DateOnly(2026, 10, 15))];
        AttendanceService.PaidByTheHourIn(untilTheFifteenth, new DateOnly(2026, 10, 28)).ShouldBeTrue();
        AttendanceService.PaidByTheHourIn(untilTheFifteenth, new DateOnly(2026, 11, 2)).ShouldBeFalse();

        AttendanceService.PaidByTheHourIn([], new DateOnly(2026, 11, 2)).ShouldBeFalse();
    }

    [Fact]
    public void A_month_paid_by_the_month_with_no_approved_overtime_is_paid_as_before()
    {
        // The day basis does not read the hours short (absent on the 4th, late on the 10th, not known on the 11th), and reports none.
        var days = Enumerable.Range(1, 30).Select(d => new AttendanceLopDay(new DateOnly(2026, 9, d), d == 4 ? 1 : 0, 0, Short(d))).ToList();
        var withoutHours = days.Select(d => new AttendanceLopDay(d.Date, d.AbsentDays, d.UnpaidLeaveDays)).ToList();

        var lop = LopCalculator.Compute(2026, 9, new DateOnly(2020, 1, 1), null, false, days);
        lop.ShouldBe(LopCalculator.Compute(2026, 9, new DateOnly(2020, 1, 1), null, false, withoutHours));
        lop.ShouldBe(new LopResult(30, 30, 29, 1, 0, ShortfallMinutes: 0, StaleAttendanceDays: 0));

        // No approved overtime: nothing to pay, so no adjustment, and the calculation is the one it always was.
        var overtime = OvertimePay.ForPayslip([], 2026, _ => throw new InvalidOperationException("No day to read."));
        (overtime.Items.Count, overtime.Warnings.Count, overtime.Amount).ShouldBe((0, 0, 0m));

        // A new payslip and its list items read as paid by the month with nothing of the new fields.
        var payslip = new Payslip();
        (payslip.PayBasis, payslip.ShortfallMinutes, payslip.OvertimeMinutes, payslip.OvertimeAmount, payslip.OvertimeItems.Count)
            .ShouldBe((PayBasis.Monthly, 0, 0, 0m, 0));
        new EmployeeSalaryStructure().PayBasis.ShouldBe(PayBasis.Monthly);

        static int? Short(int day) => day switch { 4 => 480, 10 => 45, 11 => null, _ => 0 };
    }

    [Fact]
    public void The_approver_of_a_structure_sees_its_pay_basis_when_it_is_by_the_hour_or_changes()
    {
        PayApprovals.PayBasisDetail(PayBasis.Monthly, null).ShouldBeNull("A first structure paid by the month reads as it always did.");
        PayApprovals.PayBasisDetail(PayBasis.Monthly, PayBasis.Monthly).ShouldBeNull();

        PayApprovals.PayBasisDetail(PayBasis.Hourly, null)!.Value.ShouldStartWith("By the hour:");
        PayApprovals.PayBasisDetail(PayBasis.Hourly, PayBasis.Hourly)!.Value.ShouldStartWith("By the hour:");
        PayApprovals.PayBasisDetail(PayBasis.Hourly, PayBasis.Monthly)!.Value.ShouldStartWith("Changes to by the hour:");

        // Back to the month: hours short are no longer deducted, a change in pay the approver must see.
        var back = PayApprovals.PayBasisDetail(PayBasis.Monthly, PayBasis.Hourly).ShouldNotBeNull();
        back.ShouldSatisfyAllConditions(
            d => d.Label.ShouldBe("Pay basis"),
            d => d.Value.ShouldStartWith("Changes back to by the month:"));
    }
}
