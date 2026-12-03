using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Domain.Statutory;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Modules.HR.Features.Statutory;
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
/// processing (SQH-1), a minimum wage among them; a TDS difference alone is approved as processed, but not in March nor in a
/// leaver's last month, nor after a PAN is taken off, nor when pay moved between basic and house rent; separation and a new
/// joining date send a processed month back at once; nobody who made the month approves it, whoever processed it last (T3); the
/// approval refuses a payee paid by bank transfer with no account in force (SQH-6), and "salary credited" reaches only those
/// paid something.
/// </summary>
/// <remarks>Each test uses months of its own (October 2024, January to October 2025) and puts them back as it found them.</remarks>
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

    [Fact]
    public async Task A_tax_declaration_saved_after_processing_changes_only_tds_and_the_month_is_approved_as_processed_but_not_after_a_pan_is_taken_off()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);

        // ₹20,000 basic and ₹8,000 house rent a month: no tax on that alone, so no TDS in October as processed. (With a PAN: without
        // one, TDS is at least 20 % of the income, s.206AA, more than this pay, and every later month's payslip would be in error.)
        var pan = Pan();
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Declares") with { JoiningDate = new DateOnly(2025, 1, 1), Pan = pan });
        await StructureAsync(admin, employee.Id, 20_000, new DateOnly(2025, 1, 1), null);
        var run = await RunAsync(admin, 2025, 10);
        try
        {
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var processed = Tds(await PayslipAsync(admin, run, employee));

            // The employee declares a previous employer's salary after processing (proof season): October's TDS would change, and
            // nothing else.
            await DeclareAsync(admin, employee.Id, 2025);

            // October is not the year's last month: the months left take the TDS up, so the month is approved as processed.
            await server.ReleaseMinimumWageHoldsAsync(run);
            await manager.PostAsync($"{Payroll}/runs/{run}/approve");
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Approved);
            Tds(await PayslipAsync(admin, run, employee)).ShouldBe(processed);

            // Worked out again, the declaration does change October's TDS.
            await manager.PostAsync($"{Payroll}/runs/{run}/reopen", new ReopenPayrollRequest("Declaration in"));
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            Tds(await PayslipAsync(admin, run, employee)).ShouldNotBe(processed);

            // The PAN is taken off after processing: only TDS changes again, but without a PAN it is at least 20 % of the income
            // (s.206AA), a rule of its own rather than a projection the months left correct. Approval refuses it.
            await SavePanAsync(admin, employee, string.Empty);
            await server.ReleaseMinimumWageHoldsAsync(run);
            (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, $"{Payroll}/runs/{run}/approve", null))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, PayrollService.StaleCode));
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);
        }
        finally
        {
            // The PAN back: without it, the later months' TDS on the previous employer's salary would be more than this pay.
            await SavePanAsync(admin, employee, pan);
            await RemoveRunAsync(server, run);
        }
    }

    [Fact]
    public async Task Pay_moved_between_basic_and_house_rent_after_processing_is_not_a_tds_difference_alone()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);

        // From April 2024, ₹1,50,000 basic and ₹60,000 house rent (40 % of it) a month, under the old regime with ₹6,00,000 of rent
        // paid in 2024-25: the HRA exemption is the least of the allowance, the rent less a tenth of basic, and 40 % of basic.
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Split") with { JoiningDate = new DateOnly(2024, 4, 1), Pan = Pan() });
        await StructureAsync(admin, employee.Id, 150_000, new DateOnly(2024, 4, 1), null);
        await admin.PutAsync($"/api/v1/hr/statutory/employees/{employee.Id}/tax-declarations/2024", new SaveTaxDeclarationRequest(
            TaxRegime.Old, 600_000, false, 0, 0, 0, 0, false, 0, 0, 0, 0, 0, 0, 0, "Rent receipts", null));
        var run = await RunAsync(admin, 2024, 10);
        try
        {
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var processed = await PayslipAsync(admin, run, employee);

            // A revision committed while the month was being processed moves ₹10,000 of basic to house rent (₹1,40,000 basic, the
            // HRA at 50 % of it), the gross the same: the exemption falls, so only TDS changes. Approval does not take that for a TDS
            // difference the months left take up, since the payslip would pay the old split: the month goes back to draft.
            await SplitAsync(employee.Id, 140_000, 50);
            await server.ReleaseMinimumWageHoldsAsync(run);
            using (var refused = await manager.SendRawAsync(HttpMethod.Post, $"{Payroll}/runs/{run}/approve"))
            {
                refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
                var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
                problem.GetProperty("code").GetString().ShouldBe(PayrollService.StaleCode);
                problem.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain($"{employee.EmployeeCode} ");
                problem.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain("basic ₹1,50,000.00 then, ₹1,40,000.00 now");
            }

            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);

            // Processed again, it pays the new split: the same gross, a different TDS.
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var again = await PayslipAsync(admin, run, employee);
            again.GrossEarnings.ShouldBe(processed.GrossEarnings);
            Tds(again).ShouldNotBe(Tds(processed));
        }
        finally
        {
            await RemoveRunAsync(server, run);
        }
    }

    [Fact]
    public async Task In_march_or_a_leavers_last_month_a_tds_change_refuses_approval()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);

        // ₹20,000 basic and ₹8,000 house rent a month from January 2025; a previous employer's salary declared after processing
        // brings tax for 2024-25, so TDS.
        var staying = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("March") with { JoiningDate = new DateOnly(2025, 1, 1), Pan = Pan() });
        var leaving = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Leaver") with { JoiningDate = new DateOnly(2025, 1, 1), Pan = Pan() });
        foreach (var employee in new[] { staying, leaving })
        {
            await StructureAsync(admin, employee.Id, 20_000, new DateOnly(2025, 1, 1), null);
        }

        // March, the year's last month: no month is left to take a TDS difference up.
        var march = await RunAsync(admin, 2025, 3);
        try
        {
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{march}/process");
            await DeclareAsync(admin, staying.Id, 2024);
            await server.ReleaseMinimumWageHoldsAsync(march);
            (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, $"{Payroll}/runs/{march}/approve", null))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, PayrollService.StaleCode));
        }
        finally
        {
            await RemoveRunAsync(server, march);
        }

        // February, the month the other one leaves in: the same.
        var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{leaving.Id}")).Version;
        await admin.PostAsync($"{Employees}/{leaving.Id}/separate", new SeparateEmployeeRequest(new DateOnly(2025, 2, 28), SeparationReason.Resignation, null, version));
        var february = await RunAsync(admin, 2025, 2);
        try
        {
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{february}/process");
            await DeclareAsync(admin, leaving.Id, 2024);
            await server.ReleaseMinimumWageHoldsAsync(february);
            (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, $"{Payroll}/runs/{february}/approve", null))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, PayrollService.StaleCode));
        }
        finally
        {
            await RemoveRunAsync(server, february);
        }
    }

    [Fact]
    public async Task A_minimum_wage_that_reached_the_month_without_sending_it_back_is_caught_at_approval()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var state = "Q" + Letters(2).ToUpperInvariant();
        await SaveProfessionalTaxAsync(admin, state, 200m);
        var designation = await admin.PostAsync<Created>("/api/v1/hr/designations",
            new SaveDesignationRequest("MR" + Letters(8).ToUpperInvariant(), "Minimum wage review " + Letters(5), StaffCategory.Medical, 9, true, null));
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/",
            Employee("Minimum") with { JoiningDate = new DateOnly(2025, 1, 1), DesignationId = designation.Id });
        await StructureAsync(admin, employee.Id, 20_000, new DateOnly(2025, 1, 1), state);
        var run = await RunAsync(admin, 2025, 1);
        var minimum = new MinimumWageSetting { StateCode = state, Category = StaffCategory.Medical, EffectiveFrom = new DateOnly(2025, 1, 1), MonthlyWage = 50_000m, Notes = "Committed while the month was processed" };
        try
        {
            // Processed with no minimum for the state: nothing to compare with.
            await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            (await PayslipAsync(admin, run, employee)).MinimumWageUnchecked.ShouldBeTrue();

            // A minimum committed while the month was being processed reaches it without sending it back (as one racing the
            // processing did): the pay is the same, the comparison is not, and approval sends the month back.
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                db.Add(minimum);
                await db.SaveChangesAsync(Ct);
            }

            await server.ReleaseMinimumWageHoldsAsync(run);
            (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, $"{Payroll}/runs/{run}/approve", null))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, PayrollService.StaleCode));
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Draft);
        }
        finally
        {
            await using (var scope = server.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MinimumWageSetting>().Where(m => m.Id == minimum.Id)
                    .ExecuteDeleteAsync(CancellationToken.None);
            }

            await RemoveRunAsync(server, run);
        }
    }

    private static decimal Tds(PayslipDto payslip) => payslip.Deductions.SingleOrDefault(d => d.Code == SalaryComponent.TdsCode)?.Amount ?? 0m;

    /// <summary>An individual's PAN of the test's own (ABCPD1234E: a P fourth).</summary>
    private static string Pan() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Letters(3).ToUpperInvariant()}P{Letters(1).ToUpperInvariant()}{Random.Shared.Next(1000, 10000)}{Letters(1).ToUpperInvariant()}");

    /// <summary>
    /// A previous employer's ₹12,00,000 of salary and ₹60,000 of TDS in the year from April <paramref name="year"/>: tax on the
    /// year's income, so a TDS this month that the salary alone did not bring.
    /// </summary>
    private static Task DeclareAsync(ApiClient hr, Guid employeeId, int year) =>
        hr.PutAsync($"/api/v1/hr/statutory/employees/{employeeId}/tax-declarations/{year}", new SaveTaxDeclarationRequest(
            TaxRegime.New, 0, false, 0, 0, 0, 0, false, 0, 0, 0, 0, 0, PreviousEmployerSalary: 1_200_000, PreviousEmployerTds: 60_000, "Form 16 of the previous employer", null));

    /// <summary>Saves the employee's record as it was made, with <paramref name="pan"/> for its PAN ("" takes it off).</summary>
    private static async Task SavePanAsync(ApiClient hr, EmployeeCreated employee, string pan)
    {
        var record = await hr.GetAsync<EmployeeDetail>($"{Employees}/{employee.Id}");
        var request = Employee("Declares") with { FirstName = record.FirstName, LastName = record.LastName, JoiningDate = record.JoiningDate, Pan = pan, Version = record.Version };
        using var saved = await hr.SendRawAsync(HttpMethod.Put, $"{Employees}/{employee.Id}", request);
        saved.StatusCode.ShouldBe(HttpStatusCode.NoContent, await saved.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>
    /// Sets the basic and the house rent's share of it in the employee's salary structure straight in the store, as a revision
    /// committed while the month was being processed reaches the month without sending it back.
    /// </summary>
    private async Task SplitAsync(Guid employeeId, decimal basic, decimal houseRentPercent)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var structure = await db.Set<EmployeeSalaryStructure>().IgnoreQueryFilters().Where(s => s.EmployeeId == employeeId).Select(s => s.Id).SingleAsync(Ct);
        var components = await db.Set<SalaryComponent>().Where(c => c.Code == SalaryComponent.BasicCode || c.Code == PayrollTaxContext.HouseRentCode)
            .ToDictionaryAsync(c => c.Code, c => c.Id, Ct);
        var (basicId, houseRentId) = (components[SalaryComponent.BasicCode], components[PayrollTaxContext.HouseRentCode]);
        await db.Set<SalaryStructureLine>().Where(l => l.StructureId == structure && l.SalaryComponentId == basicId)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.Value, basic), Ct);
        await db.Set<SalaryStructureLine>().Where(l => l.StructureId == structure && l.SalaryComponentId == houseRentId)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.Value, houseRentPercent), Ct);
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

    private sealed record Created(Guid Id);
}
