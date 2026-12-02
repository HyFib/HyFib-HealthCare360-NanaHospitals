using System.Net;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.HrReviewSteps;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A payroll is approved only on payslips worked out with what it holds (code review of 2 December 2026): a deduction another
/// module posts (the canteen's staff credit), an earning approved, or a leave encashed after the month was processed sends it
/// back to draft, to be processed again with it (SQH-1); a month holding what another module posted is not deleted, since that
/// is not posted again (SQH-2); a payslip paid by bank transfer with no account in force holds the approval (SQH-6); a salary
/// revised in the middle of a month pays each structure for its own days (SQH-8).
/// </summary>
/// <remarks>Each test uses a month of its own (January to May 2026) and puts it back as it found it.</remarks>
public sealed class PayrollAfterProcessingTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_deduction_or_an_earning_added_after_processing_sends_the_month_back_and_is_paid_once_it_is_processed_again()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Canteen"));
        await StructureAsync(server, admin, employee.Id, 20_000, new DateOnly(2026, 1, 1));
        var run = await RunAsync(admin, 2026, 2);
        try
        {
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Processed);
            (await PayslipAsync(admin, run, employee)).NetPay.ShouldBe(28_000m);

            // The canteen settles February after it was processed: the deduction is posted and the month goes back to draft, so it
            // is not approved on a payslip without it (the canteen has marked the credit recovered).
            (await PostCanteenAsync(employee, 2026, 2, 750)).IsSuccess.ShouldBeTrue();
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);
            (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, $"{Payroll}/runs/{run}/approve", null))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, "payroll.not_processed"));

            // Processed again, the payslip deducts it: ₹20,000 basic and ₹8,000 house rent, less ₹750.
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var deducted = await PayslipAsync(admin, run, employee);
            deducted.Deductions.Single(d => d.Code == "CANTEEN").Amount.ShouldBe(750m);
            deducted.NetPay.ShouldBe(27_250m);

            // An earning asked for changes nothing until it is approved; approved, the month goes back to draft again.
            var asked = await TheatreCases.AcceptedAsync(admin, HttpMethod.Post, $"{Payroll}/runs/{run}/inputs",
                new SavePayrollInputRequest(employee.Id, PayrollInputKind.Earning, "INCENTIVE", "Referral incentive", 1_500));
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Processed);
            await server.ApproveHrChangeAsync(asked.Id);
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);

            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var paid = await PayslipAsync(admin, run, employee);
            paid.Earnings.Single(e => e.Code == "INCENTIVE").Amount.ShouldBe(1_500m);
            paid.NetPay.ShouldBe(28_750m);

            // A deduction entered and taken off by hand sends it back too.
            var uniform = await admin.PostAsync<Guid>($"{Payroll}/runs/{run}/inputs",
                new SavePayrollInputRequest(employee.Id, PayrollInputKind.Deduction, "UNIFORM", "Uniform", 400));
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            using (var removed = await admin.SendRawAsync(HttpMethod.Delete, $"{Payroll}/inputs/{uniform}"))
            {
                removed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
            }

            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");

            // Approved by someone other than who processed it, on payslips with all of it; then the canteen posts to the next month.
            await server.ReleaseMinimumWageHoldsAsync(run);
            await manager.PostAsync($"{Payroll}/runs/{run}/approve");
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Approved);
            (await PostCanteenAsync(employee, 2026, 2, 120)).Error!.Code.ShouldBe("payroll.closed");
        }
        finally
        {
            await RemoveRunAsync(server, run);
        }
    }

    [Fact]
    public async Task A_leave_encashment_approved_after_processing_sends_the_month_back()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Encash"));
        await StructureAsync(server, admin, employee.Id, 30_000, new DateOnly(2026, 1, 1));
        var code = "EV" + Letters(6).ToUpperInvariant();
        await admin.PostAsync($"{Leave}/types", new Modules.HR.Features.Leave.SaveLeaveTypeRequest(code, "Encashable leave " + code, 0, 0, IsEncashable: true, IsPaid: true,
            AllowHalfDay: false, TracksBalance: true, CountsNonWorkingDays: false, null, null, null, IsActive: true, null, InServiceEncashmentDaysPerYear: 10,
            MinimumBalanceAfterEncashment: 0));
        var type = await LeaveTypeAsync(admin, code);
        var credit = await TheatreCases.AcceptedAsync(admin, HttpMethod.Post, $"{Leave}/balances/adjust",
            new Modules.HR.Features.Leave.AdjustLeaveBalanceRequest(employee.Id, type, 2026, 10, "Opening balance for the test"));
        await server.ApproveHrChangeAsync(credit.Id);
        var run = await RunAsync(admin, 2026, 3);
        try
        {
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var asked = await TheatreCases.AcceptedAsync(admin, HttpMethod.Post, $"{Leave}/encashments",
                new Modules.HR.Features.Leave.EncashLeaveRequest(employee.Id, type, 2026, 3, 2026, 3, "Three days encashed in March"));
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Processed);

            // Approved: the days are debited and the earning posted, and March goes back to draft. Processed again, it pays the
            // encashment: 3 × ₹1,000 a day (₹30,000 of wages ÷ 30).
            await server.ApproveHrChangeAsync(asked.Id);
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await PayslipAsync(admin, run, employee)).Earnings.Single(e => e.Code == LeaveEncashmentService.ComponentCode).Amount.ShouldBe(3_000m);

            // The earning pays for days already debited: it is not taken off by itself, leaving the employee without both.
            var encashed = (await admin.GetAsync<List<PayrollInputDto>>($"{Payroll}/runs/{run}/inputs"))
                .Single(i => i.EmployeeId == employee.Id && i.ComponentCode == LeaveEncashmentService.ComponentCode);
            (await TheatreCases.RefusalAsync(admin, HttpMethod.Delete, $"{Payroll}/inputs/{encashed.Id}", null))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, PayrollInputService.PostedEarningCode));
        }
        finally
        {
            await RemoveRunAsync(server, run);
        }
    }

    [Fact]
    public async Task A_month_holding_what_another_module_posted_is_not_deleted()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Keep"));
        await StructureAsync(server, admin, employee.Id, 20_000, new DateOnly(2026, 1, 1));

        // The canteen's settlement makes January's draft payroll and posts to it.
        (await PostCanteenAsync(employee, 2026, 1, 640)).IsSuccess.ShouldBeTrue();
        var run = await RunAsync(admin, 2026, 1);
        try
        {
            (await TheatreCases.RefusalAsync(admin, HttpMethod.Delete, $"{Payroll}/runs/{run}", null))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, PayrollService.PostedInputsCode));
            (await admin.GetAsync<List<PayrollInputDto>>($"{Payroll}/runs/{run}/inputs")).ShouldContain(i => i.EmployeeId == employee.Id && i.ComponentCode == "CANTEEN");
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);
        }
        finally
        {
            await RemoveRunAsync(server, run);
        }
    }

    [Fact]
    public async Task A_bank_transfer_with_no_account_in_force_holds_the_payslip_until_the_account_is_approved()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);

        // Paid by bank transfer from the start; the first account waits for a second person.
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/",
            Employee("Bank", SalaryPaymentMode.BankTransfer, bank: new BankDetailsInput("Canara Bank", "5555" + Random.Shared.Next(10_000_000, 99_999_999), "CNRB0004321")));
        await StructureAsync(server, admin, employee.Id, 20_000, new DateOnly(2026, 1, 1));
        var run = await RunAsync(admin, 2026, 5);
        try
        {
            (await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process")).PayslipsWithErrors.ShouldBeGreaterThanOrEqualTo(1);
            var held = await PayslipAsync(admin, run, employee);
            held.HasErrors.ShouldBeTrue();
            held.Warnings.ShouldContain(w => w.Contains("no bank account is in force", StringComparison.Ordinal));
            await server.ReleaseMinimumWageHoldsAsync(run);
            (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, $"{Payroll}/runs/{run}/approve", null))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, "payroll.has_errors"));

            // The account approved and the month processed again, the payslip is paid into it.
            await server.ApproveHrChangeAsync(employee.BankApprovalId!.Value);
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await PayslipAsync(admin, run, employee)).HasErrors.ShouldBeFalse();
        }
        finally
        {
            await RemoveRunAsync(server, run);
        }
    }

    [Fact]
    public async Task A_salary_revised_from_the_16th_pays_each_structure_for_its_own_days()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Revise"));
        await StructureAsync(server, admin, employee.Id, 20_000, new DateOnly(2026, 1, 1));
        await StructureAsync(server, admin, employee.Id, 30_000, new DateOnly(2026, 4, 16));
        var run = await RunAsync(admin, 2026, 4);
        try
        {
            // April has 30 days: ₹20,000 basic for the first 15, ₹30,000 for the other 15: ₹10,000 + ₹15,000 = ₹25,000. House rent at
            // 40 % of each: ₹4,000 + ₹6,000 = ₹10,000. The new structure paid for the whole month would have been ₹42,000.
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var payslip = await PayslipAsync(admin, run, employee);
            payslip.Earnings.Single(e => e.Code == "BASIC").ShouldSatisfyAllConditions(
                e => e.Amount.ShouldBe(25_000m),
                e => e.FullAmount.ShouldBe(30_000m));
            payslip.Earnings.Single(e => e.Code == "HRA").Amount.ShouldBe(10_000m);
            (payslip.GrossEarnings, payslip.PayableDays).ShouldBe((35_000m, 30m));
        }
        finally
        {
            await RemoveRunAsync(server, run);
        }
    }

    /// <summary>The canteen's month-end settlement posting an employee's staff credit, as StaffCreditService does.</summary>
    private async Task<SharedKernel.Result<Guid>> PostCanteenAsync(EmployeeCreated employee, int year, int month, decimal amount)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PayrollInputService>().PostDeductionAsync(employee.Id, year, month, "CANTEEN", amount,
            $"Canteen staff credit {year}-{month:00}", $"canteen:{year}-{month:00}:{employee.EmployeeCode}:{amount}", Ct);
    }
}
