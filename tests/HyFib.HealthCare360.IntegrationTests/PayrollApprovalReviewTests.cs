using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.HrReviewSteps;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What a payroll's approval pays (review of the HR fixes, 2 December 2026): the payslips are worked out again at approval,
/// and a month whose figures changed after it was processed goes back to draft, whatever changed and however it raced the
/// processing (SQH-1); separation and a new joining date send a processed month back at once; nobody who made the month
/// approves it, whoever processed it last (T3); the approval refuses a payee paid by bank transfer with no account in force
/// (SQH-6), and "salary credited" reaches only those paid something.
/// </summary>
/// <remarks>Each test uses a month of its own (May to September 2025) and puts it back as it found it.</remarks>
public sealed class PayrollApprovalReviewTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_change_nothing_sends_the_month_back_for_is_caught_at_approval_and_the_month_goes_back_to_draft()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);

        // A state of the test's own with a monthly professional tax of ₹200.
        var state = "Q" + Letters(2).ToUpperInvariant();
        await SaveProfessionalTaxAsync(admin, state, 200m);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Slab") with { JoiningDate = new DateOnly(2025, 1, 1) });
        await StructureAsync(admin, employee.Id, 20_000, new DateOnly(2025, 1, 1), state);
        var run = await RunAsync(admin, 2025, 9);
        try
        {
            // Processed: ₹20,000 basic and ₹8,000 house rent, less ₹200 of professional tax.
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await PayslipAsync(admin, run, employee)).NetPay.ShouldBe(27_800m);

            // The state's slab is raised to ₹300 after processing: nothing sends a month back for a slab, so the month is still
            // processed, on payslips worked out with ₹200.
            await SaveProfessionalTaxAsync(admin, state, 300m);
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Processed);

            // Approval works the payslips out again, finds this one changed, and sends the month back instead of paying ₹27,800.
            await server.ReleaseMinimumWageHoldsAsync(run);
            using (var stale = await manager.SendRawAsync(HttpMethod.Post, $"{Payroll}/runs/{run}/approve"))
            {
                (await TheatreCases.RefusalOfAsync(stale)).ShouldBe((HttpStatusCode.UnprocessableEntity, PayrollService.StaleCode));
            }

            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);

            // Processed again, it pays the new slab and is approved.
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await PayslipAsync(admin, run, employee)).NetPay.ShouldBe(27_700m);
            await server.ReleaseMinimumWageHoldsAsync(run);
            await manager.PostAsync($"{Payroll}/runs/{run}/approve");
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Approved);
        }
        finally
        {
            await RemoveRunAsync(server, run);
        }
    }

    [Fact]
    public async Task Separation_and_a_new_joining_date_send_a_processed_month_back()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var leaving = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Leaves") with { JoiningDate = new DateOnly(2025, 1, 1) });
        var joining = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Joins") with { JoiningDate = new DateOnly(2025, 1, 1) });
        foreach (var employee in new[] { leaving, joining })
        {
            await StructureAsync(admin, employee.Id, 31_000, new DateOnly(2025, 1, 1), null);
        }

        var run = await RunAsync(admin, 2025, 7);
        try
        {
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");

            // Leaving on 15 July: July pays 15 of its 31 days, so the month goes back to draft.
            var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{leaving.Id}")).Version;
            await admin.PostAsync($"{Employees}/{leaving.Id}/separate", new SeparateEmployeeRequest(new DateOnly(2025, 7, 15), SeparationReason.Resignation, null, version));
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await PayslipAsync(admin, run, leaving)).GrossEarnings.ShouldBe(21_000m);

            // A joining date corrected to 10 July: the days before it are not paid, so the month goes back to draft again.
            var record = await admin.GetAsync<EmployeeDetail>($"{Employees}/{joining.Id}");
            using (var saved = await admin.SendRawAsync(HttpMethod.Put, $"{Employees}/{joining.Id}",
                       Employee("Joins") with { FirstName = record.FirstName, LastName = record.LastName, JoiningDate = new DateOnly(2025, 7, 10), Version = record.Version }))
            {
                saved.StatusCode.ShouldBe(HttpStatusCode.NoContent, await saved.Content.ReadAsStringAsync(Ct));
            }

            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);
        }
        finally
        {
            await RemoveRunAsync(server, run);
        }
    }

    [Fact]
    public async Task Nobody_who_made_the_month_approves_it_and_an_approver_of_a_change_to_it_still_may()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var userName = "it-pay-" + Letters(8);
        await server.CreateStaffAccountAsync(userName, SystemRoles.HrManager);
        var other = await server.SignInAsync(userName);
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Maker") with { JoiningDate = new DateOnly(2025, 1, 1) });
        await StructureAsync(admin, employee.Id, 20_000, new DateOnly(2025, 1, 1), null);
        var run = await RunAsync(admin, 2025, 8);
        try
        {
            // Processed by the administrator; the other HR user enters a deduction and asks for an earning, which the HR manager
            // approves; the administrator processes it again.
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            await other.PostAsync<Guid>($"{Payroll}/runs/{run}/inputs", new SavePayrollInputRequest(employee.Id, PayrollInputKind.Deduction, "UNIFORM", "Uniform", 400));
            var earning = await TheatreCases.AcceptedAsync(other, HttpMethod.Post, $"{Payroll}/runs/{run}/inputs",
                new SavePayrollInputRequest(employee.Id, PayrollInputKind.Earning, "INCENTIVE", "Referral incentive", 1_000));
            (await server.ApproveHrChangeAsync(earning.Id)).DecidedBy.ShouldNotBeNull();
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            await server.ReleaseMinimumWageHoldsAsync(run);

            // The other HR user made part of it, so they do not approve it, though someone else processed it last.
            (await TheatreCases.RefusalAsync(other, HttpMethod.Post, $"{Payroll}/runs/{run}/approve", null))
                .ShouldBe((HttpStatusCode.Forbidden, "payroll.maker_checker"));

            // The HR manager approved the earning, as its checker, and made nothing: they approve the month.
            await manager.PostAsync($"{Payroll}/runs/{run}/approve");
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Approved);
        }
        finally
        {
            await RemoveRunAsync(server, run);
        }
    }

    [Fact]
    public async Task A_bank_transfer_whose_account_is_gone_by_approval_is_refused_there()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var bank = new BankDetailsInput("Canara Bank", "6666" + Random.Shared.Next(10_000_000, 99_999_999), "CNRB0004321");
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/",
            Employee("Account", SalaryPaymentMode.BankTransfer, bank: bank) with { JoiningDate = new DateOnly(2025, 1, 1) });
        await server.ApproveHrChangeAsync(employee.BankApprovalId!.Value);
        await StructureAsync(admin, employee.Id, 20_000, new DateOnly(2025, 1, 1), null);
        var run = await RunAsync(admin, 2025, 6);
        string? account = null;
        try
        {
            // Processed with the account in force: the payslip has no error.
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await PayslipAsync(admin, run, employee)).HasErrors.ShouldBeFalse();

            // The account is gone by approval (a payroll processed before the rule, or details taken away by a path that does
            // not reach payroll): the approval fixes the payment details in force, finds none, and refuses.
            account = await SetAccountAsync(employee.Id, null);
            await server.ReleaseMinimumWageHoldsAsync(run);
            (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, $"{Payroll}/runs/{run}/approve", null))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, PayrollService.NoBankAccountCode));
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Processed);
        }
        finally
        {
            // The account back, so the other tests' payrolls, which pay this employee too, have no payslip in error.
            if (account is not null)
            {
                await SetAccountAsync(employee.Id, account);
            }

            await RemoveRunAsync(server, run);
        }
    }

    [Fact]
    public async Task Salary_credited_reaches_only_those_paid_something()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var (paid, paidUser) = await LinkedEmployeeAsync(admin, "Paid");
        var (nothing, nothingUser) = await LinkedEmployeeAsync(admin, "Nothing");
        var run = await RunAsync(admin, 2025, 5);
        try
        {
            // ₹20,000 basic and ₹8,000 house rent each; one of them has ₹28,000 deducted, so nothing to pay.
            await admin.PostAsync<Guid>($"{Payroll}/runs/{run}/inputs", new SavePayrollInputRequest(nothing.Id, PayrollInputKind.Deduction, "UNIFORM", "Recovery", 28_000));
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await PayslipAsync(admin, run, nothing)).NetPay.ShouldBe(0m);
            await server.ReleaseMinimumWageHoldsAsync(run);
            await manager.PostAsync($"{Payroll}/runs/{run}/approve");
            await manager.PostAsync($"{Payroll}/runs/{run}/mark-paid", new MarkPayrollPaidRequest(new DateOnly(2025, 6, 1), "UTR-REVIEW-" + Letters(6).ToUpperInvariant()));

            (await CreditedAsync(paidUser)).ShouldBe(1);
            (await CreditedAsync(nothingUser)).ShouldBe(0);
        }
        finally
        {
            await using (var scope = server.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PayrollRun>().IgnoreQueryFilters().Where(r => r.Id == run)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, PayrollRunStatus.Processed), CancellationToken.None);
            }

            await RemoveRunAsync(server, run);
        }
    }

    /// <summary>A salary structure of basic and house rent at 40 % of it, its professional-tax state <paramref name="state"/>, approved by the other HR user.</summary>
    private async Task StructureAsync(ApiClient hr, Guid employeeId, decimal basic, DateOnly from, string? state)
    {
        var components = (await hr.GetAsync<List<SalaryComponentDto>>($"{Payroll}/components")).ToDictionary(c => c.Code);
        var asked = await hr.PostAsync<ApprovalRequestDto>($"{Employees}/{employeeId}/salary-structures", new SaveSalaryStructureRequest(
            from, null, 0, PfApplicable: false, PfOnActualBasic: false, EsiApplicable: false, state, "Appointment letter",
            [new SalaryStructureLineInput(components["BASIC"].Id, basic), new SalaryStructureLineInput(components["HRA"].Id, 40)]));
        await server.ApproveHrChangeAsync(asked.Id);
    }

    /// <summary>A monthly professional tax of <paramref name="amount"/> on every income, in a state of the test's own.</summary>
    private static async Task SaveProfessionalTaxAsync(ApiClient hr, string state, decimal amount)
    {
        var version = (await hr.GetAsync<List<ProfessionalTaxScheduleDto>>($"{Payroll}/professional-tax")).SingleOrDefault(s => s.StateCode == state)?.Version;
        using var saved = await hr.SendRawAsync(HttpMethod.Put, $"{Payroll}/professional-tax/{state}", new SaveProfessionalTaxRequest(
            "Review state " + state, ProfessionalTaxFrequency.Monthly, [], [new ProfessionalTaxBandDto(0, null, amount, null)], version));
        saved.StatusCode.ShouldBe(HttpStatusCode.NoContent, await saved.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>An employee from January 2025 on ₹20,000 basic, whose record is linked to a staff sign-in of their own.</summary>
    private async Task<(EmployeeCreated Employee, Guid UserId)> LinkedEmployeeAsync(ApiClient admin, string surname)
    {
        var userName = "it-paid-" + Letters(8);
        await server.CreateStaffAccountAsync(userName, SystemRoles.Nurse);
        var userId = (await (await server.SignInAsync(userName)).GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee(surname) with { JoiningDate = new DateOnly(2025, 1, 1), UserId = userId });
        await StructureAsync(admin, employee.Id, 20_000, new DateOnly(2025, 1, 1), null);
        return (employee, userId);
    }

    /// <summary>Sets the employee's account in force straight in the store; returns the one it replaced.</summary>
    private async Task<string?> SetAccountAsync(Guid employeeId, string? cipher)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var employees = scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Employee>().IgnoreQueryFilters().Where(e => e.Id == employeeId);
        var before = await employees.Select(e => e.BankAccountCipher).SingleAsync(CancellationToken.None);
        await employees.ExecuteUpdateAsync(s => s.SetProperty(e => e.BankAccountCipher, cipher), CancellationToken.None);
        return before;
    }

    private async Task<int> CreditedAsync(Guid userId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserNotification>().AsNoTracking()
            .CountAsync(n => n.UserId == userId && n.Title == "Salary for May 2025 credited", Ct);
    }
}
