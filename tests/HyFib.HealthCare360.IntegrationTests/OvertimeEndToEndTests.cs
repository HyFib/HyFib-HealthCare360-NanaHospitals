using System.Globalization;
using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Attendance;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Overtime;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.HR.Features.Statutory;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.HrReviewSteps;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The tests of overtime from the reader to the payslip run on a server of their own (<see cref="OvertimeServer"/>), whose clock
/// stands at 11:00 in India on Thursday 3 December 2026: overtime is applied for within 7 days of the day worked and a payroll
/// is refused for a future month, so the days of the last week of November are in reach, and November is "the month" and
/// December "the next month", whatever day the suite is run on.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class OvertimeCollection : ICollectionFixture<OvertimeServer>
{
    public const string Name = "Overtime end to end";
}

/// <summary>
/// A hospital server on a database of its own and on a fixed clock (<see cref="TestClock"/>), seeded as the shared server is, with
/// the staff accounts the overtime tests need beyond the seeded ones: a second HR manager (the HR approver of overtime where the
/// seeded one asked for it) and a second hospital administrator (the Operations approver or payroll approver where the first
/// one is the other).
/// </summary>
public sealed class OvertimeServer : IAsyncLifetime
{
    /// <summary>11:00 in India on a Thursday: work days of the last week of November are within the 7 days overtime may be applied for.</summary>
    public static readonly DateTimeOffset Start = new(2026, 12, 3, 11, 0, 0, TimeSpan.FromMinutes(330));

    public OvertimeServer()
    {
        Clock = new TestClock(Start);
        Server = new HospitalServer(Clock);
    }

    public TestClock Clock { get; }

    public HospitalServer Server { get; }

    /// <summary>A second HR manager.</summary>
    public ApiClient HrTwo { get; private set; } = null!;

    /// <summary>A second hospital administrator.</summary>
    public ApiClient Checker { get; private set; } = null!;

    public ValueTask InitializeAsync() => Server.InitializeAsync();

    private readonly SemaphoreSlim _accounts = new(1, 1);

    /// <summary>
    /// The demonstration staff the server is seeded with are paid by bank transfer and have no bank account, which holds the approval
    /// of any payroll they have pay in; on this server's clock the nightly job has worked out some November days for them, so they
    /// have. They are paid in cash here, so that the payrolls these tests approve hold only what the tests made.
    /// </summary>
    private async Task PayDemoStaffInCashAsync()
    {
        await using var scope = Server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Employee>().IgnoreQueryFilters()
            .Where(e => e.PaymentMode == SalaryPaymentMode.BankTransfer && e.BankAccountCipher == null)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.PaymentMode, SalaryPaymentMode.Cash), TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Makes the two extra staff accounts the first time a test asks: the server makes a client for the test that is running, so it
    /// cannot be done while the fixture starts.
    /// </summary>
    public async Task EnsureAccountsAsync()
    {
        await _accounts.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (HrTwo is null)
            {
                await PayDemoStaffInCashAsync();
            }

            HrTwo = HrTwo is null ? await NewStaffAsync(SystemRoles.HrManager) : HrTwo;
            Checker = Checker is null ? await NewStaffAsync(SystemRoles.HospitalAdmin) : Checker;
        }
        finally
        {
            _accounts.Release();
        }
    }

    public ValueTask DisposeAsync() => Server.DisposeAsync();

    /// <summary>A new staff account with the role, signed in.</summary>
    public async Task<ApiClient> NewStaffAsync(string role)
    {
        var name = "it-ot-" + Letters(8);
        await Server.CreateStaffAccountAsync(name, role);
        return (await Server.SignInNewSessionAsync(name)).Client;
    }
}

/// <summary>
/// Overtime from the attendance reader to the payslip (the slice E proof): the reader's OT-In and OT-Out keys, the application,
/// its two approvals by different people, the payroll that pays the smaller of what was approved and what the reader proves, and
/// each request paid once, by a payroll or by the full and final settlement of an employee who left; and staff paid by the hour. Each test makes the employees it needs and takes its payrolls away
/// when it is over.
/// </summary>
[Collection(OvertimeCollection.Name)]
[OnTestClock]
public sealed class OvertimeEndToEndTests(OvertimeServer ot)
{
    private static readonly DateOnly Thursday = new(2026, 11, 26);
    private static readonly DateOnly Friday = new(2026, 11, 27);
    private static readonly DateOnly Monday = new(2026, 11, 30);

    private static readonly TimeOnly SixPm = new(18, 0);
    private static readonly TimeOnly EightPm = new(20, 0);

    // Basic ₹20,800 and house rent at 40 % of it: the Code on Wages' wages are the basic alone (house rent is under half of all
    // the pay), so the hourly wage is 20,800 ÷ 208 = ₹100 and two hours of overtime at twice it pay ₹400.
    private const decimal Basic = 20_800m;
    private const decimal HourlyWage = 100m;

    private HospitalServer Server => ot.Server;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- 1 -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Overtime_marked_on_the_terminal_is_applied_for_approved_twice_and_paid_once_with_the_month_and_not_again_the_next()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var (employeeUser, employeeUserId) = await NewStaffWithIdAsync(SystemRoles.Nurse);
        await using var tidy = new Tidy(this);
        var general = await ShiftAsync("GEN");
        var (employee, pin) = await StaffAsync(admin, "Night", general, userId: employeeUserId);
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));

        // The day, through the terminal's upload as the terminals send it: in at 9:00 and out at 17:30 (regular), then OT-In and
        // OT-Out (state 4 and 5) two hours apart.
        var device = await TerminalAsync(admin);
        await IngestAsync(device,
            (pin, Friday.ToDateTime(new TimeOnly(9, 0)), 0),
            (pin, Friday.ToDateTime(new TimeOnly(17, 30)), 0),
            (pin, Friday.ToDateTime(SixPm), 4),
            (pin, Friday.ToDateTime(EightPm), 5));
        (await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(Friday, Friday, employee.Id)))
            .SkippedMonths.ShouldBeEmpty();
        (await DayAsync(admin, employee.Id, Friday)).ShouldSatisfyAllConditions(
            d => d.OvertimeMinutes.ShouldBe(120),
            d => d.OvertimeWindowMinutes.ShouldBe(120),
            d => d.WorkedMinutes.ShouldBe(600),
            d => d.Flags.HasFlag(AttendanceFlags.OvertimeWindow).ShouldBeTrue(),
            d => d.Flags.HasFlag(AttendanceFlags.OvertimeUnclosed).ShouldBeFalse());

        // The employee applies for it in the application; Operations approves, then HR, two other people.
        var id = await employeeUser.PostAsync<Guid>("/api/v1/hr/me/overtime",
            new RaiseOvertimeRequest(Friday, SixPm, EightPm, OvertimeCategory.Emergency, OvertimeLocation.OnPremises, null, "Emergency theatre case ran late"));
        (await RequestAsync(admin, employee.Id, id)).ShouldSatisfyAllConditions(
            r => r.Status.ShouldBe(OvertimeStatus.PendingOperations),
            r => r.RaisedOnBehalf.ShouldBeFalse(),
            r => r.Minutes.ShouldBe(120),
            r => r.Evidence.OvertimeMinutes.ShouldBe(120));
        await admin.PostAsync($"/api/v1/hr/overtime/{id}/operations/approve", new OvertimeApproveRequest("Needed"));
        await ot.HrTwo.PostAsync($"/api/v1/hr/overtime/{id}/hr/approve", new OvertimeApproveRequest(null));
        var approved = await RequestAsync(admin, employee.Id, id);
        approved.ShouldSatisfyAllConditions(
            r => r.Status.ShouldBe(OvertimeStatus.Approved),
            r => r.PaidIn.ShouldBeNull());

        // The month's payroll pays 2 h at twice the hourly wage, and names the request.
        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        var payslip = await PayslipAsync(admin, november, employee);
        payslip.ShouldSatisfyAllConditions(
            p => p.OvertimeMinutes.ShouldBe(120),
            p => p.OvertimeAmount.ShouldBe(2m * HourlyWage * 2m),
            p => p.Earnings.Single(e => e.Code == SalaryComponent.OvertimeCode).Amount.ShouldBe(400m),
            p => p.HasErrors.ShouldBeFalse());
        var item = payslip.OvertimeItems.ShouldNotBeNull().ShouldHaveSingleItem();
        item.ShouldSatisfyAllConditions(
            i => i.RequestId.ShouldBe(id),
            i => i.WorkDate.ShouldBe(Friday),
            i => i.ApprovedMinutes.ShouldBe(120),
            i => i.EvidencedMinutes.ShouldBe(120),
            i => i.PaidMinutes.ShouldBe(120),
            i => i.HourlyWage.ShouldBe(HourlyWage),
            i => i.Multiplier.ShouldBe(2m),
            i => i.Amount.ShouldBe(400m));

        // Approved by a third person, it settles the request: it is shown as paid in November.
        await ApprovePayrollAsync(november);
        (await RequestAsync(admin, employee.Id, id)).PaidIn.ShouldBe(new OvertimePaidInDto(november, 2026, 11));
        (await SettlementsAsync(id)).ShouldBe(1);

        // December pays it nothing: the request is settled.
        var december = await RunAsync(admin, 2026, 12);
        tidy.Runs.Add(december);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{december}/process");
        (await PayslipAsync(admin, december, employee)).ShouldSatisfyAllConditions(
            p => p.OvertimeMinutes.ShouldBe(0),
            p => p.OvertimeAmount.ShouldBe(0m),
            p => (p.OvertimeItems ?? []).Where(i => i.PaidMinutes > 0).ShouldBeEmpty());
        (await SettlementsAsync(id)).ShouldBe(1);
    }

    // ---- 2 -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Nobody_approves_overtime_they_asked_for_or_are_paid_for_or_approved_for_the_other_stage_and_all_the_refusals_leave_it_waiting()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);

        // The employee is the hospital administrator's account, which holds both approvals' permissions; the request was asked for
        // by another account that holds them too, so the refusals are the rules' and not a missing permission.
        var (employeeUser, employeeUserId) = await NewStaffWithIdAsync(SystemRoles.HospitalAdmin);
        var requester = ot.Checker;
        await using var tidy = new Tidy(this);
        var (employee, _) = await StaffAsync(admin, "Own", await ShiftAsync("GEN"), userId: employeeUserId);
        tidy.Employees.Add(employee.Id);
        var id = await requester.PostAsync<Guid>("/api/v1/hr/overtime",
            new RaiseOvertimeOnBehalfRequest(employee.Id, Thursday, SixPm, EightPm, OvertimeCategory.Emergency, OvertimeLocation.OnPremises, null, "Emergency theatre case ran late"));
        var ops = $"/api/v1/hr/overtime/{id}/operations/approve";
        var hr = $"/api/v1/hr/overtime/{id}/hr/approve";
        var note = new OvertimeApproveRequest("Checked");

        // First approval: not the employee's own, not the one who asked, not the HR manager (who lacks the permission, and sees no queue).
        (await TheatreCases.RefusalAsync(employeeUser, HttpMethod.Post, ops, note)).ShouldBe((HttpStatusCode.Forbidden, "overtime.own"));
        (await TheatreCases.RefusalAsync(requester, HttpMethod.Post, ops, note)).ShouldBe((HttpStatusCode.Forbidden, "overtime.self"));
        using (var queue = await manager.SendRawAsync(HttpMethod.Get, "/api/v1/hr/overtime/operations"))
        {
            queue.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using (var approving = await manager.SendRawAsync(HttpMethod.Post, ops, note))
        {
            approving.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        (await RequestAsync(admin, employee.Id, id)).Status.ShouldBe(OvertimeStatus.PendingOperations);

        // The administrator approves for Operations, and cannot then approve for HR though they hold that permission too.
        await admin.PostAsync(ops, note);
        (await RequestAsync(admin, employee.Id, id)).Status.ShouldBe(OvertimeStatus.PendingHr);
        (await TheatreCases.RefusalAsync(admin, HttpMethod.Post, hr, note)).ShouldBe((HttpStatusCode.Forbidden, "overtime.same_approver"));
        (await TheatreCases.RefusalAsync(requester, HttpMethod.Post, hr, note)).ShouldBe((HttpStatusCode.Forbidden, "overtime.self"));
        (await TheatreCases.RefusalAsync(employeeUser, HttpMethod.Post, hr, note)).ShouldBe((HttpStatusCode.Forbidden, "overtime.own"));
        (await RequestAsync(admin, employee.Id, id)).Status.ShouldBe(OvertimeStatus.PendingHr);

        // A different HR approver is the one who may: the refusals were the rules', not a request that cannot be approved.
        await ot.HrTwo.PostAsync(hr, note);
        (await RequestAsync(admin, employee.Id, id)).ShouldSatisfyAllConditions(
            r => r.Status.ShouldBe(OvertimeStatus.Approved),
            r => r.RaisedOnBehalf.ShouldBeTrue());
    }

    // ---- 3 -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Overtime_approved_after_its_months_payroll_was_approved_is_paid_by_the_next_payroll_on_the_earlier_days_evidence_and_only_once()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Late", await ShiftAsync("GEN"));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));
        await WorkAndOvertimeAsync(admin, employee, pin, Friday, SixPm, EightPm);

        // Asked for but not yet approved, the request is not in November's payroll, which is approved.
        var id = await RaiseAsync(manager, employee, Friday, SixPm, EightPm);
        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        (await PayslipAsync(admin, november, employee)).OvertimeAmount.ShouldBe(0m);
        await ApprovePayrollAsync(november);
        (await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(Friday, Friday, employee.Id)))
            .SkippedMonths.ShouldNotBeEmpty();

        // The final approval comes after: the request is approved and unpaid, and November stays approved.
        await ApproveBothAsync(admin, id);
        (await RequestAsync(admin, employee.Id, id)).ShouldSatisfyAllConditions(r => r.Status.ShouldBe(OvertimeStatus.Approved), r => r.PaidIn.ShouldBeNull());
        (await StatusAsync(admin, november)).ShouldBe(PayrollRunStatus.Approved);

        // December pays it, for the day of November: 2 h at twice the hourly wage of the structure in force on that day.
        var december = await RunAsync(admin, 2026, 12);
        tidy.Runs.Add(december);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{december}/process");
        var payslip = await PayslipAsync(admin, december, employee);
        payslip.OvertimeAmount.ShouldBe(400m);
        payslip.OvertimeItems.ShouldNotBeNull().ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            i => i.RequestId.ShouldBe(id),
            i => i.WorkDate.ShouldBe(Friday),
            i => i.PaidMinutes.ShouldBe(120));
        await ApprovePayrollAsync(december);
        (await RequestAsync(admin, employee.Id, id)).PaidIn.ShouldBe(new OvertimePaidInDto(december, 2026, 12));
        (await SettlementsAsync(id)).ShouldBe(1);
        (await PayslipAsync(admin, november, employee)).OvertimeAmount.ShouldBe(0m);
    }

    // ---- 4 -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Reopening_the_payroll_that_paid_overtime_frees_it_to_be_paid_again_by_that_payroll_and_not_twice()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Reopen", await ShiftAsync("GEN"));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));
        await WorkAndOvertimeAsync(admin, employee, pin, Friday, SixPm, EightPm);
        var id = await RaiseAsync(manager, employee, Friday, SixPm, EightPm);
        await ApproveBothAsync(admin, id);

        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        await ApprovePayrollAsync(november);
        (await RequestAsync(admin, employee.Id, id)).PaidIn.ShouldBe(new OvertimePaidInDto(november, 2026, 11));
        (await SettlementsAsync(id)).ShouldBe(1);

        // Reopened, the payroll no longer holds the request: its settlement is gone and the request is unpaid again.
        await manager.PostAsync($"{Payroll}/runs/{november}/reopen", new ReopenPayrollRequest("Bank details to correct"));
        (await SettlementsAsync(id)).ShouldBe(0);
        (await RequestAsync(admin, employee.Id, id)).PaidIn.ShouldBeNull();

        // Processed and approved again, the same payroll pays it, once.
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        (await PayslipAsync(admin, november, employee)).OvertimeAmount.ShouldBe(400m);
        await ApprovePayrollAsync(november);
        (await RequestAsync(admin, employee.Id, id)).PaidIn.ShouldBe(new OvertimePaidInDto(november, 2026, 11));
        (await SettlementsAsync(id)).ShouldBe(1);

        var december = await RunAsync(admin, 2026, 12);
        tidy.Runs.Add(december);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{december}/process");
        (await PayslipAsync(admin, december, employee)).ShouldSatisfyAllConditions(p => p.OvertimeAmount.ShouldBe(0m), p => p.OvertimeMinutes.ShouldBe(0));
        (await SettlementsAsync(id)).ShouldBe(1);
    }

    // ---- 5 -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_reader_caps_the_pay_and_an_OT_In_nothing_closed_pays_nothing_until_the_return_time_is_corrected()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Cap", await ShiftAsync("GEN"));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));

        // Thursday: 3 h approved, the reader shows 2 h. Friday: the OT-In was never closed.
        await WorkAndOvertimeAsync(admin, employee, pin, Thursday, SixPm, EightPm);
        var capped = await RaiseAsync(manager, employee, Thursday, SixPm, new TimeOnly(21, 0));
        await PunchAsync(Server, employee.Id, pin, Friday.ToDateTime(new TimeOnly(9, 0)));
        await PunchAsync(Server, employee.Id, pin, Friday.ToDateTime(new TimeOnly(17, 30)));
        await PunchAsync(Server, employee.Id, pin, Friday.ToDateTime(SixPm), statusCode: 4);
        await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(Friday, Friday, employee.Id));
        var unclosed = await RaiseAsync(manager, employee, Friday, SixPm, EightPm);
        await ApproveBothAsync(admin, capped);
        await ApproveBothAsync(admin, unclosed);

        (await DayAsync(admin, employee.Id, Friday)).ShouldSatisfyAllConditions(
            d => d.Flags.HasFlag(AttendanceFlags.OvertimeUnclosed).ShouldBeTrue(),
            d => d.OvertimeMinutes.ShouldBe(0),
            d => d.OvertimeWindowMinutes.ShouldBe(0));

        // The month's reconciliation lists the unclosed day with its exception, beside the capped day.
        var reconciliation = await admin.GetAsync<OvertimeReconciliationDto>("/api/v1/hr/overtime/reconciliation?year=2026&month=11");
        var days = reconciliation.Employees.Single(e => e.EmployeeId == employee.Id).Days;
        days.Single(d => d.Date == Friday).ShouldSatisfyAllConditions(
            d => d.Exceptions.ShouldContain(OvertimeExceptionKind.Unclosed),
            d => d.Flags.HasFlag(AttendanceFlags.OvertimeUnclosed).ShouldBeTrue(),
            d => d.PayableMinutes.ShouldBe(0));
        days.Single(d => d.Date == Thursday).ShouldSatisfyAllConditions(
            d => d.EvidencedMinutes.ShouldBe(120),
            d => d.ApprovedMinutes.ShouldBe(180),
            d => d.PayableMinutes.ShouldBe(120),
            d => d.Exceptions.ShouldContain(OvertimeExceptionKind.ShortOfApproved));

        // Payroll pays 2 h of Thursday's 3 h and nothing for Friday, and says why.
        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        var first = await PayslipAsync(admin, november, employee);
        first.ShouldSatisfyAllConditions(
            p => p.OvertimeMinutes.ShouldBe(120),
            p => p.OvertimeAmount.ShouldBe(400m),
            p => p.Warnings.ShouldContain(w => w.Contains("never closed", StringComparison.Ordinal)),
            p => p.Warnings.ShouldContain(w => w.Contains("shows 2 h", StringComparison.Ordinal)));
        first.OvertimeItems.ShouldNotBeNull().Single(i => i.RequestId == capped).ShouldSatisfyAllConditions(
            i => i.ApprovedMinutes.ShouldBe(180),
            i => i.EvidencedMinutes.ShouldBe(120),
            i => i.PaidMinutes.ShouldBe(120));
        first.OvertimeItems.Single(i => i.RequestId == unclosed).PaidMinutes.ShouldBe(0);

        // A missed-punch correction supplies the return time: the day shows the window, and the payroll pays it.
        var correction = await admin.PostAsync<Guid>($"{Employees}/{employee.Id}/regularisations",
            new RequestRegularisationRequest(Friday, RegularisationKind.MissedPunch, null, EightPm, "Forgot to press OT-Out on returning"));
        await manager.PostAsync($"{Attendance}/regularisations/{correction}/approve", new DecisionRequest("Ward sister confirms"));
        (await DayAsync(admin, employee.Id, Friday)).ShouldSatisfyAllConditions(
            d => d.Flags.HasFlag(AttendanceFlags.OvertimeUnclosed).ShouldBeFalse(),
            d => d.Flags.HasFlag(AttendanceFlags.OvertimeWindow).ShouldBeTrue(),
            d => d.OvertimeWindowMinutes.ShouldBe(120),
            d => d.OvertimeMinutes.ShouldBe(120));
        reconciliation = await admin.GetAsync<OvertimeReconciliationDto>("/api/v1/hr/overtime/reconciliation?year=2026&month=11");
        reconciliation.Employees.Single(e => e.EmployeeId == employee.Id).Days.Single(d => d.Date == Friday).ShouldSatisfyAllConditions(
            d => d.Exceptions.ShouldNotContain(OvertimeExceptionKind.Unclosed),
            d => d.EvidencedMinutes.ShouldBe(120),
            d => d.PayableMinutes.ShouldBe(120));
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        (await PayslipAsync(admin, november, employee)).ShouldSatisfyAllConditions(
            p => p.OvertimeMinutes.ShouldBe(240),
            p => p.OvertimeAmount.ShouldBe(800m));
    }

    // ---- 8 -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_OT_Out_with_no_OT_In_is_flagged_on_the_day_and_to_the_approver_and_is_paid_with_the_start_taken_from_the_last_punch()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Inferred", await ShiftAsync("GEN"));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));

        // Stayed on after the shift and pressed only OT-Out going home at 20:00.
        await PunchAsync(Server, employee.Id, pin, Friday.ToDateTime(new TimeOnly(9, 0)));
        await PunchAsync(Server, employee.Id, pin, Friday.ToDateTime(new TimeOnly(17, 30)));
        await PunchAsync(Server, employee.Id, pin, Friday.ToDateTime(EightPm), statusCode: 5);
        await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(Friday, Friday, employee.Id));
        (await DayAsync(admin, employee.Id, Friday)).ShouldSatisfyAllConditions(
            d => d.Flags.HasFlag(AttendanceFlags.OvertimeStartInferred).ShouldBeTrue(),
            d => d.Flags.HasFlag(AttendanceFlags.OvertimeWindow).ShouldBeTrue(),
            d => d.OvertimeWindowMinutes.ShouldBe(150),
            d => d.OvertimeMinutes.ShouldBe(150));

        // The Operations approver sees it beside the request.
        var id = await RaiseAsync(manager, employee, Friday, new TimeOnly(17, 30), EightPm);
        var queue = await admin.GetAsync<PagedResult<OvertimeRequestDto>>($"/api/v1/hr/overtime/operations?pageSize=100");
        var waiting = queue.Items.Single(r => r.Id == id);
        waiting.Evidence.ShouldSatisfyAllConditions(
            e => e.Computed.ShouldBeTrue(),
            e => e.Flags.HasFlag(AttendanceFlags.OvertimeStartInferred).ShouldBeTrue(),
            e => e.OvertimeMinutes.ShouldBe(150));

        // Paid on what the reader shows, with a warning that the start was not marked.
        await ApproveBothAsync(admin, id);
        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        (await PayslipAsync(admin, november, employee)).ShouldSatisfyAllConditions(
            p => p.OvertimeMinutes.ShouldBe(150),
            p => p.OvertimeAmount.ShouldBe(500m),
            p => p.Warnings.ShouldContain(w => w.Contains("not marked with OT-In", StringComparison.Ordinal)));
    }

    // ---- 9 -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Days_worked_out_before_short_hours_were_recorded_block_an_hourly_payroll_until_the_attendance_is_worked_out_again()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        await using var tidy = new Tidy(this);
        var longDay = await LongShiftAsync(admin);
        var (employee, pin) = await StaffAsync(admin, "Hourly", longDay, joined: Monday);
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, Monday, PayBasis.Hourly);
        await PunchAsync(Server, employee.Id, pin, Monday.ToDateTime(new TimeOnly(8, 0)));
        await PunchAsync(Server, employee.Id, pin, Monday.ToDateTime(new TimeOnly(16, 30)));
        var month = new ComputeAttendanceRequest(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), employee.Id);
        await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", month);
        (await DayAsync(admin, employee.Id, Monday)).ShortfallMinutes.ShouldBe(120);

        // The month's days as they were worked out before the column existed: the shortfall is not known.
        await using (var scope = Server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AttendanceDay>().IgnoreQueryFilters()
                .Where(a => a.EmployeeId == employee.Id && a.Date >= month.From && a.Date <= month.To)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.ShortfallMinutes, (int?)null), Ct);
        }

        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        (await PayslipAsync(admin, november, employee)).HasErrors.ShouldBeTrue();
        await Server.ReleaseMinimumWageHoldsAsync(november);
        (await TheatreCases.RefusalAsync(ot.Checker, HttpMethod.Post, $"{Payroll}/runs/{november}/approve", null))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "payroll.has_errors"));

        // Worked out again, the month is processed without the error and charges the 2 short hours.
        await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", month);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        var payslip = await PayslipAsync(admin, november, employee);
        payslip.ShouldSatisfyAllConditions(
            p => p.HasErrors.ShouldBeFalse(),
            p => p.PayBasis.ShouldBe(PayBasis.Hourly),
            p => p.ShortfallMinutes.ShouldBe(120),
            p => p.LopDays.ShouldBe(0.2885m));
        await ApprovePayrollAsync(november);
        (await StatusAsync(admin, november)).ShouldBe(PayrollRunStatus.Approved);
    }

    // ---- 10 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Two_payrolls_holding_one_request_the_second_to_be_approved_is_refused_stale_and_pays_it_nothing_when_processed_again()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Twice", await ShiftAsync("GEN"));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));
        await WorkAndOvertimeAsync(admin, employee, pin, Friday, SixPm, EightPm);
        var id = await RaiseAsync(manager, employee, Friday, SixPm, EightPm);
        await ApproveBothAsync(admin, id);

        // Both payrolls pay the request while neither is approved.
        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        var december = await RunAsync(admin, 2026, 12);
        tidy.Runs.Add(december);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{december}/process");
        (await PayslipAsync(admin, november, employee)).OvertimeAmount.ShouldBe(400m);
        (await PayslipAsync(admin, december, employee)).OvertimeAmount.ShouldBe(400m);

        // November's approval settles it; December's, worked out again, would no longer pay it, so it is refused and goes back to draft.
        await ApprovePayrollAsync(november);
        (await SettlementsAsync(id)).ShouldBe(1);
        await Server.ReleaseMinimumWageHoldsAsync(december);
        (await TheatreCases.RefusalAsync(ot.Checker, HttpMethod.Post, $"{Payroll}/runs/{december}/approve", null))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, PayrollService.StaleCode));
        (await StatusAsync(admin, december)).ShouldBe(PayrollRunStatus.Draft);
        (await SettlementsAsync(id)).ShouldBe(1);

        // Processed again, December does not pay it.
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{december}/process");
        (await PayslipAsync(admin, december, employee)).ShouldSatisfyAllConditions(p => p.OvertimeAmount.ShouldBe(0m), p => p.OvertimeMinutes.ShouldBe(0));
        (await RequestAsync(admin, employee.Id, id)).PaidIn.ShouldBe(new OvertimePaidInDto(november, 2026, 11));
    }

    // ---- 6 -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Whoever_asked_for_the_overtime_a_payroll_pays_cannot_approve_that_payroll_and_somebody_else_can()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Maker", await ShiftAsync("GEN"));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));
        await WorkAndOvertimeAsync(admin, employee, pin, Friday, SixPm, EightPm);

        // HR (the manager) asks for it on the employee's behalf; the administrator and a second HR manager approve it, and the
        // administrator processes the month, so the manager made nothing else of it.
        var id = await RaiseAsync(manager, employee, Friday, SixPm, EightPm);
        await ApproveBothAsync(admin, id);
        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        (await PayslipAsync(admin, november, employee)).OvertimeAmount.ShouldBe(400m);
        await Server.ReleaseMinimumWageHoldsAsync(november);

        using (var refused = await manager.SendRawAsync(HttpMethod.Post, $"{Payroll}/runs/{november}/approve"))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            var problem = await refused.Content.ReadAsStringAsync(Ct);
            problem.ShouldContain("payroll.maker_checker");
            problem.ShouldContain("asked for overtime");
        }

        (await StatusAsync(admin, november)).ShouldBe(PayrollRunStatus.Processed);
        (await SettlementsAsync(id)).ShouldBe(0);

        // The two who approved the request checked it: one of them, not having processed the month, may approve it.
        await ot.HrTwo.PostAsync($"{Payroll}/runs/{november}/approve");
        (await StatusAsync(admin, november)).ShouldBe(PayrollRunStatus.Approved);
        (await SettlementsAsync(id)).ShouldBe(1);
    }

    // ---- 7 -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Paid_by_the_hour_two_hours_short_lose_two_hours_of_pay_and_the_same_day_on_a_monthly_structure_loses_none()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        await using var tidy = new Tidy(this);
        var longDay = await LongShiftAsync(admin);
        var (hourly, hourlyPin) = await StaffAsync(admin, "ByHour", longDay, joined: Monday);
        var (monthly, monthlyPin) = await StaffAsync(admin, "ByMonth", longDay, joined: Monday);
        tidy.Employees.Add(hourly.Id);
        tidy.Employees.Add(monthly.Id);
        await StructureAsync(Server, admin, hourly, Basic, Monday, PayBasis.Hourly);
        await StructureAsync(Server, admin, monthly, Basic, Monday, PayBasis.Monthly);

        // On a 10-hour day (8:00 to 18:30 less a break), both in at 8:00 and out at 16:30: 2 h short beyond the grace, and the day
        // still worked in full by the shift's own measure (8 h against a full day of 7).
        foreach (var (employee, pin) in new[] { (hourly, hourlyPin), (monthly, monthlyPin) })
        {
            await PunchAsync(Server, employee.Id, pin, Monday.ToDateTime(new TimeOnly(8, 0)));
            await PunchAsync(Server, employee.Id, pin, Monday.ToDateTime(new TimeOnly(16, 30)));
            await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(Monday, Monday, employee.Id));
            (await DayAsync(admin, employee.Id, Monday)).ShouldSatisfyAllConditions(
                d => d.Status.ShouldBe(AttendanceStatus.Present),
                d => d.ShortfallMinutes.ShouldBe(120));
        }

        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        var byHour = await PayslipAsync(admin, november, hourly);
        var byMonth = await PayslipAsync(admin, november, monthly);

        // 2 h short in a 30-day month at 208 standard hours: 120 / 60 × 30 / 208 days, to four decimals.
        byHour.ShouldSatisfyAllConditions(
            p => p.PayBasis.ShouldBe(PayBasis.Hourly),
            p => p.ShortfallMinutes.ShouldBe(120),
            p => p.LopDays.ShouldBe(0.2885m));
        byMonth.ShouldSatisfyAllConditions(
            p => p.PayBasis.ShouldBe(PayBasis.Monthly),
            p => p.LopDays.ShouldBe(0m),
            p => p.ShortfallMinutes.ShouldBe(0));

        // The pay lost is 2 h at the monthly pay over 208 hours: the two payslips differ by that, to the rupee.
        var monthlyPay = byMonth.Earnings.Sum(e => e.FullAmount);
        var lost = byMonth.GrossEarnings - byHour.GrossEarnings;
        Math.Abs(lost - (2m * monthlyPay / 208m)).ShouldBeLessThan(1m);
    }

    // ---- 11 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Overtime_is_asked_for_by_HR_of_the_employees_own_facility_never_twice_for_the_same_hours_and_never_for_staff_exempt_from_attendance()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        var (employeeUser, employeeUserId) = await NewStaffWithIdAsync(SystemRoles.Nurse);
        await using var tidy = new Tidy(this);
        var general = await ShiftAsync("GEN");
        var (employee, _) = await StaffAsync(admin, "Overlap", general, userId: employeeUserId);
        tidy.Employees.Add(employee.Id);

        // The same hours are not asked for twice, whoever asks: HR asked for 18:00 to 20:00, so the employee's 19:00 to 21:00 is
        // refused; from 20:00, where HR's ends, it is another stretch of overtime.
        await RaiseAsync(manager, employee, Friday, SixPm, EightPm);
        (await TheatreCases.RefusalAsync(employeeUser, HttpMethod.Post, "/api/v1/hr/me/overtime", Own(Friday, new TimeOnly(19, 0), new TimeOnly(21, 0))))
            .ShouldBe((HttpStatusCode.Conflict, OvertimeService.OverlapCode));
        await employeeUser.PostAsync<Guid>("/api/v1/hr/me/overtime", Own(Friday, EightPm, new TimeOnly(21, 0)));

        // Staff exempt from attendance do not punch, so no reader would prove the overtime: it is not asked for.
        var exempt = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Exempt", exempt: true) with { DefaultShiftId = general });
        tidy.Employees.Add(exempt.Id);
        (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, "/api/v1/hr/overtime", OnBehalf(exempt.Id, Friday, SixPm, EightPm)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, OvertimeService.AttendanceExemptCode));

        // An employee of another facility of the group is that facility's HR's to ask for, not the main hospital's.
        var annexe = await AnnexeAsync(admin);
        var (elsewhere, _) = await StaffAsync(admin, "Annexe", general);
        tidy.Employees.Add(elsewhere.Id);
        await using (var scope = Server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Employee>().IgnoreQueryFilters()
                .Where(e => e.Id == elsewhere.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.FacilityId, annexe), Ct);
        }

        (await TheatreCases.RefusalAsync(admin, HttpMethod.Post, "/api/v1/hr/overtime", OnBehalf(elsewhere.Id, Friday, SixPm, EightPm)))
            .ShouldBe((HttpStatusCode.Forbidden, "hr.not_approver"));
    }

    // ---- 12 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task HRs_approval_sends_the_months_processed_payroll_back_to_draft_and_each_step_tells_the_people_concerned()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        var (employeeUser, employeeUserId) = await NewStaffWithIdAsync(SystemRoles.Nurse);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Told", await ShiftAsync("GEN"), userId: employeeUserId);
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));
        await WorkAndOvertimeAsync(admin, employee, pin, Friday, SixPm, EightPm);
        var name = await FullNameAsync(employee.Id);

        // The month is processed before the overtime is approved: it pays none.
        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        (await PayslipAsync(admin, november, employee)).OvertimeAmount.ShouldBe(0m);

        // HR asks for it: the Operations approvers are told.
        var id = await RaiseAsync(manager, employee, Friday, SixPm, EightPm);
        (await NoticesAsync(ot.Checker, "Overtime to approve", name)).ShouldHaveSingleItem().ShouldContain("waits for Operations' approval");

        // Operations approves: HR's approvers and the employee are told, and the processed payroll is left as it was.
        await admin.PostAsync($"/api/v1/hr/overtime/{id}/operations/approve", new OvertimeApproveRequest("Needed"));
        (await NoticesAsync(ot.HrTwo, "Overtime to approve", name)).ShouldContain(b => b.Contains("waits for HR's approval", StringComparison.Ordinal));
        (await NoticesAsync(employeeUser, "Overtime approved by Operations", null)).ShouldHaveSingleItem();
        (await StatusAsync(admin, november)).ShouldBe(PayrollRunStatus.Processed);

        // HR approves: the processed payroll goes back to draft to pick it up, and the employee and HR who asked are told.
        await ot.HrTwo.PostAsync($"/api/v1/hr/overtime/{id}/hr/approve", new OvertimeApproveRequest(null));
        (await StatusAsync(admin, november)).ShouldBe(PayrollRunStatus.Draft);
        (await NoticesAsync(employeeUser, "Overtime approved", null)).ShouldHaveSingleItem().ShouldContain("paid with payroll");
        (await NoticesAsync(manager, "Overtime approved", name)).ShouldHaveSingleItem().ShouldContain("Approved.");
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        (await PayslipAsync(admin, november, employee)).OvertimeAmount.ShouldBe(400m);

        // Approved, it can no longer be withdrawn; one rejected is rejected with its reason, and the employee is told the reason.
        (await TheatreCases.RefusalAsync(employeeUser, HttpMethod.Post, $"/api/v1/hr/me/overtime/{id}/cancel", null))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "overtime.not_pending"));
        var another = await employeeUser.PostAsync<Guid>("/api/v1/hr/me/overtime", Own(Thursday, SixPm, EightPm));
        await admin.PostAsync($"/api/v1/hr/overtime/{another}/operations/reject", new OvertimeRejectRequest("No theatre list ran late that day"));
        (await NoticesAsync(employeeUser, "Overtime rejected", null)).ShouldHaveSingleItem().ShouldContain("Reason: No theatre list ran late that day");
        (await RequestAsync(admin, employee.Id, another)).Status.ShouldBe(OvertimeStatus.Rejected);
    }

    // ---- 13 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Overtime_terms_start_on_the_first_of_a_month_and_never_in_a_month_whose_payroll_is_approved()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        await using var tidy = new Tidy(this);
        var (employee, _) = await StaffAsync(admin, "Terms", await ShiftAsync("GEN"));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));
        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        await ApprovePayrollAsync(november);

        // November is paid: terms from it, or from before it, would not match what was paid.
        var terms = new AddOvertimePolicyRequest(new DateOnly(2026, 11, 1), 200m, 1.5m, 15, 5, "Revised by the board");
        (await TheatreCases.RefusalAsync(ot.Checker, HttpMethod.Post, Policies, terms))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, OvertimeService.PolicyClosedMonthCode));
        (await TheatreCases.RefusalAsync(ot.Checker, HttpMethod.Post, Policies, terms with { EffectiveFrom = new DateOnly(2026, 10, 1) }))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, OvertimeService.PolicyClosedMonthCode));
        using (var midMonth = await ot.Checker.SendRawAsync(HttpMethod.Post, Policies, terms with { EffectiveFrom = new DateOnly(2027, 1, 15) }))
        {
            midMonth.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        // From the first of a month not yet paid they are added, as a version of their own, by one who approves payroll only.
        var nurse = await ot.NewStaffAsync(SystemRoles.Nurse);
        using (var notAnApprover = await nurse.SendRawAsync(HttpMethod.Post, Policies, terms with { EffectiveFrom = new DateOnly(2027, 1, 1) }))
        {
            notAnApprover.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        await ot.Checker.PostAsync(Policies, terms with { EffectiveFrom = new DateOnly(2027, 1, 1) });
        var versions = (await admin.GetAsync<OvertimePoliciesDto>(Policies)).Versions;
        versions.ShouldContain(v => v.EffectiveFrom == new DateOnly(2027, 1, 1) && v.RateMultiplier == 1.5m && v.BlockMinutes == 15 && v.StandardMonthlyHours == 200m);
        versions.ShouldNotContain(v => v.EffectiveFrom == new DateOnly(2026, 11, 1) || v.EffectiveFrom == new DateOnly(2026, 10, 1));
    }

    // ---- 14 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_database_holds_one_settlement_in_force_for_a_request_and_frees_it_when_that_one_is_removed()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Index", await ShiftAsync("GEN"));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));
        await WorkAndOvertimeAsync(admin, employee, pin, Friday, SixPm, EightPm);
        var id = await RaiseAsync(manager, employee, Friday, SixPm, EightPm);
        await ApproveBothAsync(admin, id);
        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        await ApprovePayrollAsync(november);
        var december = await RunAsync(admin, 2026, 12);
        tidy.Runs.Add(december);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{december}/process");
        var decemberSlip = await PayslipAsync(admin, december, employee);

        // Two approvals at the same moment would each write a settlement: PostgreSQL keeps one in force for a request, whichever
        // payroll writes it (the index the migration made), and the approval that loses is refused (409).
        await using var scope = Server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var first = await db.Set<OvertimeSettlement>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).SingleAsync(s => s.OvertimeRequestId == id, Ct);
        OvertimeSettlement ByDecember() => new()
        {
            FacilityId = first.FacilityId,
            OvertimeRequestId = id,
            PayrollRunId = december,
            PayslipId = decemberSlip.Id,
            EmployeeId = employee.Id,
            Year = 2026,
            Month = 12,
            PaidMinutes = 120,
            Amount = 400m,
            SettledAt = ot.Clock.GetUtcNow(),
        };
        var refusedOne = ByDecember();
        db.Add(refusedOne);
        var refused = await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        refused.InnerException.ShouldNotBeNull().Message.ShouldContain("ux_overtime_settlements_request");
        db.Entry(refusedOne).State = EntityState.Detached;

        // Removed (as reopening the payroll removes it), the first no longer holds the request, and another may be written.
        await db.Set<OvertimeSettlement>().IgnoreQueryFilters().Where(s => s.Id == first.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.IsDeleted, true), Ct);
        var written = ByDecember();
        db.Add(written);
        await db.SaveChangesAsync(Ct);
        await db.Set<OvertimeSettlement>().IgnoreQueryFilters().Where(s => s.Id == written.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.IsDeleted, true), CancellationToken.None);
    }

    // ---- 15 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Overtime_is_never_a_fixed_monthly_line_of_a_salary_structure()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        await using var tidy = new Tidy(this);
        var (employee, _) = await StaffAsync(admin, "Fixed", await ShiftAsync("GEN"));
        tidy.Employees.Add(employee.Id);
        var components = (await admin.GetAsync<List<SalaryComponentDto>>($"{Payroll}/components")).ToDictionary(c => c.Code);

        // A monthly overtime line would pay overtime whether it was worked or not, and on top of the requests: it is refused.
        using var refused = await admin.SendRawAsync(HttpMethod.Post, $"{Employees}/{employee.Id}/salary-structures",
            new SaveSalaryStructureRequest(new DateOnly(2025, 12, 1), null, 0, PfApplicable: false, PfOnActualBasic: false, EsiApplicable: false, null, "Appointment letter",
                [new SalaryStructureLineInput(components["BASIC"].Id, Basic), new SalaryStructureLineInput(components[SalaryComponent.OvertimeCode].Id, 5_000)]));
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await refused.Content.ReadAsStringAsync(Ct);
        problem.ShouldContain("lines");
        problem.ShouldContain("not as a monthly line of the structure");
    }

    // ---- 16 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Overtime_after_a_night_shift_is_asked_for_on_the_morning_it_starts_and_is_read_and_paid_on_the_nights_attendance()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Nights", await NightShiftAsync(admin));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));

        // The night of Thursday 26 November, 22:00 to 6:00, then OT-In at 6:30 and OT-Out at 8:30 on Friday morning. A night's punch
        // window runs six hours past its end, so the reader gives the overtime to Thursday's attendance, not Friday's.
        var halfPastSix = new TimeOnly(6, 30);
        var halfPastEight = new TimeOnly(8, 30);
        await PunchAsync(Server, employee.Id, pin, Thursday.ToDateTime(new TimeOnly(22, 0)));
        await PunchAsync(Server, employee.Id, pin, Friday.ToDateTime(new TimeOnly(6, 0)));
        await PunchAsync(Server, employee.Id, pin, Friday.ToDateTime(halfPastSix), statusCode: 4);
        await PunchAsync(Server, employee.Id, pin, Friday.ToDateTime(halfPastEight), statusCode: 5);
        await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(Thursday, Friday, employee.Id));
        (await DayAsync(admin, employee.Id, Thursday)).OvertimeWindowMinutes.ShouldBe(120);
        (await DayAsync(admin, employee.Id, Friday)).OvertimeWindowMinutes.ShouldBe(0);

        // Asked for as the form asks, on the day the overtime starts (Friday, 6:30 to 8:30): the approvers see the night's evidence.
        var id = await RaiseAsync(manager, employee, Friday, halfPastSix, halfPastEight);
        (await RequestAsync(admin, employee.Id, id)).Evidence.OvertimeMinutes.ShouldBe(120);
        await ApproveBothAsync(admin, id);

        // The month's reconciliation puts the request beside the night that proves it, and lists nothing on Friday.
        var days = (await admin.GetAsync<OvertimeReconciliationDto>("/api/v1/hr/overtime/reconciliation?year=2026&month=11"))
            .Employees.Single(e => e.EmployeeId == employee.Id).Days;
        days.Single(d => d.Date == Thursday).ShouldSatisfyAllConditions(
            d => d.EvidencedMinutes.ShouldBe(120),
            d => d.ApprovedMinutes.ShouldBe(120),
            d => d.PayableMinutes.ShouldBe(120),
            d => d.Exceptions.ShouldBeEmpty());
        days.ShouldNotContain(d => d.Date == Friday);

        // November's payroll pays the 2 h at twice the hourly wage, on the request as it was asked for.
        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        var payslip = await PayslipAsync(admin, november, employee);
        payslip.OvertimeAmount.ShouldBe(400m);
        payslip.OvertimeItems.ShouldNotBeNull().ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            i => i.RequestId.ShouldBe(id),
            i => i.WorkDate.ShouldBe(Friday),
            i => i.EvidencedMinutes.ShouldBe(120),
            i => i.PaidMinutes.ShouldBe(120));
    }

    // ---- 17 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_month_split_between_hourly_and_monthly_pay_records_the_loss_of_pay_each_part_charged()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        await using var tidy = new Tidy(this);
        var sunday = Monday.AddDays(-1);
        var (employee, pin) = await StaffAsync(admin, "Split", await LongShiftAsync(admin), joined: sunday);
        tidy.Employees.Add(employee.Id);

        // Paid by the hour from Sunday 29 November, by the month from Monday 30 November.
        await StructureAsync(Server, admin, employee, Basic, sunday, PayBasis.Hourly);
        await StructureAsync(Server, admin, employee, Basic, Monday, PayBasis.Monthly);

        // Sunday 2 h short of the 10-hour day (on the hourly structure), Monday worked in full (on the monthly one).
        await PunchAsync(Server, employee.Id, pin, sunday.ToDateTime(new TimeOnly(8, 0)));
        await PunchAsync(Server, employee.Id, pin, sunday.ToDateTime(new TimeOnly(16, 30)));
        await PunchAsync(Server, employee.Id, pin, Monday.ToDateTime(new TimeOnly(8, 0)));
        await PunchAsync(Server, employee.Id, pin, Monday.ToDateTime(new TimeOnly(18, 30)));
        await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(sunday, Monday, employee.Id));
        (await DayAsync(admin, employee.Id, sunday)).ShortfallMinutes.ShouldBe(120);

        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");

        // The hourly part lost 2 h: 120 / 60 × 30 / 208 days, to four decimals. The month records that loss and the days it left
        // payable, as its pay was worked out, not the month read on the monthly basis of its end (no loss, two days payable).
        (await PayslipAsync(admin, november, employee)).ShouldSatisfyAllConditions(
            p => p.PayBasis.ShouldBe(PayBasis.Monthly),
            p => p.ShortfallMinutes.ShouldBe(120),
            p => p.LopDays.ShouldBe(0.2885m),
            p => p.PayableDays.ShouldBe(2m - 0.2885m));
    }

    // ---- Steps -------------------------------------------------------------------------------------------------------------------

    // ---- 18 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Overtime_approved_after_a_leavers_last_payroll_is_paid_once_by_their_full_and_final_settlement_and_none_is_asked_for_after_it()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Leaver", await ShiftAsync("GEN"));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));
        await WorkAndOvertimeAsync(admin, employee, pin, Friday, SixPm, EightPm);

        // Asked for on the employee's behalf by a hospital administrator. Operations approved it; HR had not when November's payroll
        // was approved, so November does not pay it.
        var id = await RaiseAsync(ot.Checker, employee, Friday, SixPm, EightPm);
        await admin.PostAsync($"/api/v1/hr/overtime/{id}/operations/approve", new OvertimeApproveRequest("Needed"));
        var november = await RunAsync(admin, 2026, 11);
        tidy.Runs.Add(november);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{november}/process");
        (await PayslipAsync(admin, november, employee)).OvertimeAmount.ShouldBe(0m);
        await ApprovePayrollAsync(november);

        // The employee leaves on the last day of November: no later payroll has them on its rolls.
        var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{employee.Id}")).Version;
        await admin.PostAsync($"{Employees}/{employee.Id}/separate", new SeparateEmployeeRequest(Monday, SeparationReason.Resignation, "Moving cities", version));

        // The settlement waits for the request: approved after it, nothing would pay it.
        var settlement = $"/api/v1/hr/statutory/employees/{employee.Id}/full-and-final";
        var terms = new FullAndFinalRequest(Monday, 0, 0, false, false, 0, 0, 30, 8.33m, 0, null);
        (await TheatreCases.RefusalAsync(admin, HttpMethod.Post, $"{settlement}/settle", terms)).Code.ShouldBe(StatutoryService.OvertimeWaitingCode);

        // HR approves it now. The statement pays it as a payroll would: 2 h at twice the hourly wage of the structure in force on
        // the day, read on the day's attendance; working the statement out settles nothing.
        await ot.HrTwo.PostAsync($"/api/v1/hr/overtime/{id}/hr/approve", new OvertimeApproveRequest(null));
        var statement = await admin.PostAsync<FullAndFinalDto>(settlement, terms);
        statement.Statement.Earnings.ShouldContain(e => e.Code == "OVERTIME" && e.Amount == 400m);
        statement.Overtime.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            i => i.RequestId.ShouldBe(id),
            i => i.WorkDate.ShouldBe(Friday),
            i => i.EvidencedMinutes.ShouldBe(120),
            i => i.PaidMinutes.ShouldBe(120),
            i => i.HourlyWage.ShouldBe(HourlyWage),
            i => i.Amount.ShouldBe(400m));
        statement.Warnings.ShouldBeEmpty();
        (await SettlementsAsync(id)).ShouldBe(0);

        // Whoever asked for the overtime does not settle the settlement that pays it, as they would not approve a payroll paying it.
        (await TheatreCases.RefusalAsync(ot.Checker, HttpMethod.Post, $"{settlement}/settle", terms))
            .ShouldBe((HttpStatusCode.Forbidden, StatutoryService.MakerCheckerCode));

        // Settled, it pays the overtime once: the request reads as paid in the settlement, the statement read again is the one settled,
        // paying it as it did, and settling again is refused, paying nothing more.
        var settled = await admin.PostAsync<FullAndFinalDto>($"{settlement}/settle", terms);
        settled.Statement.Earnings.ShouldContain(e => e.Code == "OVERTIME" && e.Amount == 400m);
        (await RequestAsync(admin, employee.Id, id)).PaidIn.ShouldBe(new OvertimePaidInDto(null, 2026, 11));
        (await SettlementsAsync(id)).ShouldBe(1);
        (await admin.PostAsync<FullAndFinalDto>(settlement, terms)).ShouldSatisfyAllConditions(
            s => s.Settled.ShouldNotBeNull().AsSettled.ShouldBeTrue(),
            s => s.Overtime.ShouldHaveSingleItem().RequestId.ShouldBe(id),
            s => s.Statement.Earnings.ShouldContain(e => e.Code == "OVERTIME" && e.Amount == 400m));
        (await TheatreCases.RefusalAsync(admin, HttpMethod.Post, $"{settlement}/settle", terms)).ShouldBe((HttpStatusCode.Conflict, StatutoryService.AlreadySettledCode));
        (await SettlementsAsync(id)).ShouldBe(1);

        // Nor is more asked for: overtime of a day the employee worked would now be paid by nothing.
        (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, "/api/v1/hr/overtime", OnBehalf(employee.Id, Monday, SixPm, EightPm)))
            .Code.ShouldBe(OvertimeService.SettledOnLeavingCode);
    }

    // ---- 19 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_full_and_final_settlement_waits_for_its_overtimes_day_to_be_worked_out_and_the_leaving_months_payroll_then_pays_it_no_more()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Settles", await ShiftAsync("GEN"));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));

        // Overtime on Tuesday 1 December: three hours marked on the terminal, two of them asked for and approved twice. The employee
        // leaves on the 2nd. The day's attendance is not worked out yet.
        var tuesday = new DateOnly(2026, 12, 1);
        var lastDay = new DateOnly(2026, 12, 2);
        await PunchAsync(Server, employee.Id, pin, tuesday.ToDateTime(new TimeOnly(9, 0)));
        await PunchAsync(Server, employee.Id, pin, tuesday.ToDateTime(new TimeOnly(17, 30)));
        await PunchAsync(Server, employee.Id, pin, tuesday.ToDateTime(SixPm), statusCode: 4);
        await PunchAsync(Server, employee.Id, pin, tuesday.ToDateTime(new TimeOnly(21, 0)), statusCode: 5);
        var id = await RaiseAsync(manager, employee, tuesday, SixPm, EightPm);
        await ApproveBothAsync(admin, id);
        var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{employee.Id}")).Version;
        await admin.PostAsync($"{Employees}/{employee.Id}/separate", new SeparateEmployeeRequest(lastDay, SeparationReason.Resignation, "Moving cities", version));

        // Until the day is worked out it proves nothing, and the settlement is not settled: nothing would pay the overtime after it.
        var settlement = $"/api/v1/hr/statutory/employees/{employee.Id}/full-and-final";
        var terms = new FullAndFinalRequest(lastDay, 0, 0, false, false, 0, 0, 30, 8.33m, 0, null);
        var waiting = await admin.PostAsync<FullAndFinalDto>(settlement, terms);
        waiting.Overtime.ShouldBeEmpty();
        waiting.Warnings.ShouldHaveSingleItem().ShouldContain("01 Dec 2026");
        (await TheatreCases.RefusalAsync(admin, HttpMethod.Post, $"{settlement}/settle", terms)).Code.ShouldBe(StatutoryService.OvertimeNotWorkedOutCode);

        // Worked out, the day proves the three hours, and December's payroll, which has the employee on its rolls to the 2nd, pays the
        // two approved.
        await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(tuesday, tuesday, employee.Id));
        var december = await RunAsync(admin, 2026, 12);
        tidy.Runs.Add(december);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{december}/process");
        (await PayslipAsync(admin, december, employee)).OvertimeAmount.ShouldBe(400m);

        // The settlement is settled first and pays them: the processed payroll goes back to draft and, processed again, pays them no
        // more, though the day proves an hour beyond what the settlement paid, nor lists the request; its approval settles nothing
        // for them.
        var settled = await admin.PostAsync<FullAndFinalDto>($"{settlement}/settle", terms);
        settled.Statement.Earnings.ShouldContain(e => e.Code == "OVERTIME" && e.Amount == 400m);
        (await StatusAsync(admin, december)).ShouldBe(PayrollRunStatus.Draft);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{december}/process");
        (await PayslipAsync(admin, december, employee)).ShouldSatisfyAllConditions(
            p => p.OvertimeAmount.ShouldBe(0m),
            p => p.OvertimeMinutes.ShouldBe(0),
            p => (p.OvertimeItems ?? []).ShouldBeEmpty());
        await ApprovePayrollAsync(december);
        (await SettlementsAsync(id)).ShouldBe(1);
        (await RequestAsync(admin, employee.Id, id)).PaidIn.ShouldBe(new OvertimePaidInDto(null, 2026, 12));
    }

    // ---- 20 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_full_and_final_settlement_does_not_wait_for_attendance_that_is_never_worked_out_and_pays_its_overtime_nothing()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Exempted", await ShiftAsync("GEN"));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));

        // Overtime on Tuesday 1 December, marked on the terminal and approved twice, the day not worked out. The employee is then
        // exempted from attendance (an exemption a second person approves, set here directly) and leaves on the 2nd.
        var tuesday = new DateOnly(2026, 12, 1);
        var lastDay = new DateOnly(2026, 12, 2);
        await PunchAsync(Server, employee.Id, pin, tuesday.ToDateTime(new TimeOnly(9, 0)));
        await PunchAsync(Server, employee.Id, pin, tuesday.ToDateTime(new TimeOnly(17, 30)));
        await PunchAsync(Server, employee.Id, pin, tuesday.ToDateTime(SixPm), statusCode: 4);
        await PunchAsync(Server, employee.Id, pin, tuesday.ToDateTime(EightPm), statusCode: 5);
        var id = await RaiseAsync(manager, employee, tuesday, SixPm, EightPm);
        await ApproveBothAsync(admin, id);
        await using (var scope = Server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Employee>().IgnoreQueryFilters()
                .Where(e => e.Id == employee.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.IsAttendanceExempt, true), Ct);
        }

        var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{employee.Id}")).Version;
        await admin.PostAsync($"{Employees}/{employee.Id}/separate", new SeparateEmployeeRequest(lastDay, SeparationReason.Resignation, "Moving cities", version));

        // Working the day out does nothing for an employee exempt from attendance, so the settlement does not wait for it: the day
        // proves nothing, the overtime is not paid, and the statement says why.
        await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(tuesday, tuesday, employee.Id));
        var settlement = $"/api/v1/hr/statutory/employees/{employee.Id}/full-and-final";
        var terms = new FullAndFinalRequest(lastDay, 0, 0, false, false, 0, 0, 30, 8.33m, 0, null);
        var statement = await admin.PostAsync<FullAndFinalDto>(settlement, terms);
        statement.Overtime.ShouldBeEmpty();
        statement.Warnings.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            w => w.ShouldContain("01 Dec 2026"),
            w => w.ShouldContain("exempt from attendance"));
        (await admin.PostAsync<FullAndFinalDto>($"{settlement}/settle", terms)).Statement.Earnings.ShouldNotContain(e => e.Code == "OVERTIME");
        (await SettlementsAsync(id)).ShouldBe(0);
    }

    // ---- 21 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Overtime_the_morning_after_the_night_of_the_last_working_day_is_asked_for_once_the_employee_has_left_and_paid_by_their_settlement()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Lastnight", await NightShiftAsync(admin));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));

        // The last working day is Tuesday 1 December: its night of 22:00 to 6:00, then OT-In at 6:30 and OT-Out at 8:30 on Wednesday
        // morning, which the reader gives to Tuesday's attendance. The separation is recorded before the overtime is asked for.
        var tuesday = new DateOnly(2026, 12, 1);
        var wednesday = tuesday.AddDays(1);
        var halfPastSix = new TimeOnly(6, 30);
        var halfPastEight = new TimeOnly(8, 30);
        await PunchAsync(Server, employee.Id, pin, tuesday.ToDateTime(new TimeOnly(22, 0)));
        await PunchAsync(Server, employee.Id, pin, wednesday.ToDateTime(new TimeOnly(6, 0)));
        await PunchAsync(Server, employee.Id, pin, wednesday.ToDateTime(halfPastSix), statusCode: 4);
        await PunchAsync(Server, employee.Id, pin, wednesday.ToDateTime(halfPastEight), statusCode: 5);
        var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{employee.Id}")).Version;
        await admin.PostAsync($"{Employees}/{employee.Id}/separate", new SeparateEmployeeRequest(tuesday, SeparationReason.Resignation, "Moving cities", version));
        await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(tuesday, tuesday, employee.Id));
        (await DayAsync(admin, employee.Id, tuesday)).OvertimeWindowMinutes.ShouldBe(120);

        // Wednesday is after the last working day, but the overtime is read on Tuesday's night, so it is asked for as the form asks, on
        // the morning it starts. Approved twice, the settlement pays it.
        var id = await RaiseAsync(manager, employee, wednesday, halfPastSix, halfPastEight);
        await ApproveBothAsync(admin, id);
        var settlement = $"/api/v1/hr/statutory/employees/{employee.Id}/full-and-final";
        var terms = new FullAndFinalRequest(tuesday, 0, 0, false, false, 0, 0, 30, 8.33m, 0, null);
        (await admin.PostAsync<FullAndFinalDto>($"{settlement}/settle", terms)).Overtime.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            i => i.RequestId.ShouldBe(id),
            i => i.WorkDate.ShouldBe(wednesday),
            i => i.EvidencedMinutes.ShouldBe(120),
            i => i.PaidMinutes.ShouldBe(120),
            i => i.Amount.ShouldBe(400m));
        (await RequestAsync(admin, employee.Id, id)).PaidIn.ShouldBe(new OvertimePaidInDto(null, 2026, 12));

        // Overtime later on Wednesday, which no night of theirs holds, is still not theirs to ask for.
        (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, "/api/v1/hr/overtime", OnBehalf(employee.Id, wednesday, SixPm, EightPm)))
            .Code.ShouldBe("overtime.not_employed");
    }

    // ---- 22 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_leaving_months_payroll_does_not_pay_overtime_read_on_a_day_after_the_last_working_day_and_nor_does_the_settlement()
    {
        await ot.EnsureAccountsAsync();
        var admin = await Server.SignInAsync(Users.HospitalAdmin);
        var manager = await Server.SignInAsync(Users.HrManager);
        await using var tidy = new Tidy(this);
        var (employee, pin) = await StaffAsync(admin, "Afterwards", await ShiftAsync("GEN"));
        tidy.Employees.Add(employee.Id);
        await StructureAsync(Server, admin, employee, Basic, new DateOnly(2025, 12, 1));

        // Overtime on Wednesday 2 December, asked for, approved twice and its day worked out; the separation is recorded afterwards,
        // with the last working day on Tuesday 1 December. The attendance is still there for a day after it.
        var tuesday = new DateOnly(2026, 12, 1);
        var wednesday = new DateOnly(2026, 12, 2);
        await WorkAndOvertimeAsync(admin, employee, pin, wednesday, SixPm, EightPm);
        var id = await RaiseAsync(manager, employee, wednesday, SixPm, EightPm);
        await ApproveBothAsync(admin, id);
        var version = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{employee.Id}")).Version;
        await admin.PostAsync($"{Employees}/{employee.Id}/separate", new SeparateEmployeeRequest(tuesday, SeparationReason.Resignation, "Moving cities", version));

        // The settlement does not pay it: it is after the last working day.
        var settlement = $"/api/v1/hr/statutory/employees/{employee.Id}/full-and-final";
        var terms = new FullAndFinalRequest(tuesday, 0, 0, false, false, 0, 0, 30, 8.33m, 0, null);
        var statement = await admin.PostAsync<FullAndFinalDto>(settlement, terms);
        statement.Overtime.ShouldBeEmpty();
        statement.Warnings.ShouldHaveSingleItem().ShouldContain("is after the last working day");

        // Nor does December's payroll, which has the employee on its rolls to the 1st: the two agree.
        var december = await RunAsync(admin, 2026, 12);
        tidy.Runs.Add(december);
        await admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{december}/process");
        (await PayslipAsync(admin, december, employee)).ShouldSatisfyAllConditions(
            p => p.OvertimeAmount.ShouldBe(0m),
            p => p.OvertimeMinutes.ShouldBe(0),
            p => (p.OvertimeItems ?? []).ShouldBeEmpty());
        await ApprovePayrollAsync(december);
        (await SettlementsAsync(id)).ShouldBe(0);
        (await RequestAsync(admin, employee.Id, id)).PaidIn.ShouldBeNull();
    }

    private const string Policies = "/api/v1/hr/payroll/overtime-policies";

    private static RaiseOvertimeRequest Own(DateOnly day, TimeOnly from, TimeOnly to) =>
        new(day, from, to, OvertimeCategory.Emergency, OvertimeLocation.OnPremises, null, "Emergency theatre case ran late");

    private static RaiseOvertimeOnBehalfRequest OnBehalf(Guid employeeId, DateOnly day, TimeOnly from, TimeOnly to) =>
        new(employeeId, day, from, to, OvertimeCategory.Emergency, OvertimeLocation.OnPremises, null, "Emergency theatre case ran late");

    /// <summary>The bodies of the user's notices with the title, about the employee named (or any, when no name is given).</summary>
    private static async Task<List<string>> NoticesAsync(ApiClient user, string title, string? about) =>
        [.. (await user.GetAsync<PagedResult<UserNotificationDto>>("/api/v1/notifications?pageSize=200")).Items
            .Where(n => n.Title == title && (about is null || (n.Body ?? string.Empty).Contains(about, StringComparison.Ordinal)))
            .Select(n => n.Body ?? string.Empty)];

    private async Task<string> FullNameAsync(Guid employeeId)
    {
        await using var scope = Server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Employee>().IgnoreQueryFilters()
            .Where(e => e.Id == employeeId).Select(e => e.FullName).SingleAsync(Ct);
    }

    /// <summary>Another facility of the group, added by the administrator.</summary>
    private static async Task<Guid> AnnexeAsync(ApiClient admin) =>
        (await admin.PostAsync<JsonElement>("/api/v1/masters/facilities", new SaveFacilityRequest(
            Letters(6).ToUpperInvariant(), "Nana Hospitals Annexe " + Letters(4), null, new Address { City = "Chennai", PinCode = "600002" },
            null, null, null, null, null, null, null, null, null, null, IsActive: false, null))).GetProperty("id").GetGuid();

    /// <summary>A new staff account with the role, signed in, and the user it signs in as.</summary>
    private async Task<(ApiClient Client, Guid UserId)> NewStaffWithIdAsync(string role)
    {
        var client = await ot.NewStaffAsync(role);
        return (client, (await client.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid());
    }

    private async Task<Guid> ShiftAsync(string code) =>
        (await (await Server.SignInAsync(Users.HospitalAdmin)).GetAsync<List<ShiftDto>>("/api/v1/hr/shifts")).Single(s => s.Code == code).Id;

    /// <summary>
    /// A shift of 8:00 to 18:30 with a half-hour break (10 hours), whose full day is 7 hours: a day 2 hours short of it is still a
    /// day worked in full.
    /// </summary>
    private static async Task<Guid> LongShiftAsync(ApiClient admin)
    {
        var code = "ITL" + Letters(8).ToUpperInvariant();
        var created = await admin.PostAsync<JsonElement>("/api/v1/hr/shifts",
            new SaveShiftRequest(code, "Long day " + code, new TimeOnly(8, 0), new TimeOnly(18, 30), 30, 10, false, 240, 420, 30, "#1A73E8", true, null));
        return created.GetProperty("id").GetGuid();
    }

    /// <summary>A night shift of 22:00 to 6:00 with a half-hour break: it ends on the next calendar day.</summary>
    private static async Task<Guid> NightShiftAsync(ApiClient admin)
    {
        var code = "ITN" + Letters(8).ToUpperInvariant();
        var created = await admin.PostAsync<JsonElement>("/api/v1/hr/shifts",
            new SaveShiftRequest(code, "Night " + code, new TimeOnly(22, 0), new TimeOnly(6, 0), 30, 10, true, 240, 420, 30, "#3949AB", true, null));
        return created.GetProperty("id").GetGuid();
    }

    /// <summary>An employee of the test's own, not exempt from attendance, on <paramref name="shift"/> with no week off, with a terminal number.</summary>
    private static async Task<(EmployeeCreated Employee, string Pin)> StaffAsync(ApiClient admin, string surname, Guid shift, DateOnly? joined = null, Guid? userId = null)
    {
        var pin = Pin();
        var employee = await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee(surname, exempt: false) with
        {
            DefaultShiftId = shift,
            WeeklyOff = null,
            BiometricPin = pin,
            JoiningDate = joined ?? new DateOnly(2025, 12, 1),
            UserId = userId,
        });
        return (employee, pin);
    }

    /// <summary>A salary structure of basic and house rent at 40 % of it, no PF, ESI or professional tax, paid on <paramref name="basis"/>, approved by the other HR user.</summary>
    private static async Task StructureAsync(HospitalServer server, ApiClient maker, EmployeeCreated employee, decimal basic, DateOnly from, PayBasis basis = PayBasis.Monthly)
    {
        var components = (await maker.GetAsync<List<SalaryComponentDto>>($"{Payroll}/components")).ToDictionary(c => c.Code);
        var asked = await maker.PostAsync<HyFib.HealthCare360.Platform.Approvals.ApprovalRequestDto>($"{Employees}/{employee.Id}/salary-structures",
            new SaveSalaryStructureRequest(from, null, 0, PfApplicable: false, PfOnActualBasic: false, EsiApplicable: false, null, "Appointment letter",
                [new SalaryStructureLineInput(components["BASIC"].Id, basic), new SalaryStructureLineInput(components["HRA"].Id, 40)], basis));
        await server.ApproveHrChangeAsync(asked.Id);
    }

    /// <summary>A regular in at 9:00 and out at 17:30 (the General shift), then an overtime window the terminal marked, and the day worked out.</summary>
    private async Task WorkAndOvertimeAsync(ApiClient admin, EmployeeCreated employee, string pin, DateOnly day, TimeOnly from, TimeOnly to)
    {
        await PunchAsync(Server, employee.Id, pin, day.ToDateTime(new TimeOnly(9, 0)));
        await PunchAsync(Server, employee.Id, pin, day.ToDateTime(new TimeOnly(17, 30)));
        await PunchAsync(Server, employee.Id, pin, day.ToDateTime(from), statusCode: 4);
        await PunchAsync(Server, employee.Id, pin, day.ToDateTime(to), statusCode: 5);
        await admin.PostAsync<ComputeAttendanceResult>($"{Attendance}/compute", new ComputeAttendanceRequest(day, day, employee.Id));
        (await DayAsync(admin, employee.Id, day)).OvertimeWindowMinutes.ShouldBe(OvertimeRequest.MinutesBetween(from, to));
    }

    /// <summary>HR asks for the overtime on the employee's behalf.</summary>
    private static Task<Guid> RaiseAsync(ApiClient hr, EmployeeCreated employee, DateOnly day, TimeOnly from, TimeOnly to) =>
        hr.PostAsync<Guid>("/api/v1/hr/overtime",
            new RaiseOvertimeOnBehalfRequest(employee.Id, day, from, to, OvertimeCategory.Emergency, OvertimeLocation.OnPremises, null, "Emergency theatre case ran late"));

    /// <summary>Operations' approval by the hospital administrator and HR's by the second HR manager: neither asked for it, and they are two people.</summary>
    private async Task ApproveBothAsync(ApiClient admin, Guid id)
    {
        await admin.PostAsync($"/api/v1/hr/overtime/{id}/operations/approve", new OvertimeApproveRequest("Needed"));
        await ot.HrTwo.PostAsync($"/api/v1/hr/overtime/{id}/hr/approve", new OvertimeApproveRequest(null));
    }

    /// <summary>The payroll approved by the second hospital administrator, who neither processed it nor asked for any overtime in it.</summary>
    private async Task ApprovePayrollAsync(Guid run)
    {
        await Server.ReleaseMinimumWageHoldsAsync(run);
        await ot.Checker.PostAsync($"{Payroll}/runs/{run}/approve");
    }

    private static async Task<OvertimeRequestDto> RequestAsync(ApiClient hr, Guid employeeId, Guid id) =>
        (await hr.GetAsync<PagedResult<OvertimeRequestDto>>($"/api/v1/hr/overtime?employeeId={employeeId}&pageSize=100")).Items.Single(r => r.Id == id);

    private async Task<int> SettlementsAsync(Guid requestId)
    {
        await using var scope = Server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<OvertimeSettlement>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .CountAsync(s => s.OvertimeRequestId == requestId, Ct);
    }

    /// <summary>A terminal registered at the hospital, for the upload of punches.</summary>
    private static async Task<Guid> TerminalAsync(ApiClient admin)
    {
        var serial = "OTE" + Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString(CultureInfo.InvariantCulture);
        return (await admin.PostAsync<DeviceKeyIssued>("/api/v1/hr/biometric-devices",
            new SaveBiometricDeviceRequest(serial, $"Ward 4 terminal {serial}", "Ward 4", null, "SpeedFace V5L", "10.20.30.96", true, null))).DeviceId;
    }

    /// <summary>Punches the terminal uploads, with the status code each was pressed with (0, or 4 for OT-In and 5 for OT-Out), as the intake receives them.</summary>
    private async Task IngestAsync(Guid deviceId, params (string Pin, DateTime Local, int StatusCode)[] punches)
    {
        await using var scope = Server.Services.CreateAsyncScope();
        var device = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<BiometricDevice>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(d => d.Id == deviceId, Ct);
        var result = await scope.ServiceProvider.GetRequiredService<BiometricIngestionService>().IngestAsync(device,
            [.. punches.Select(p => new PunchCandidate(p.Pin, HrClock.ToUtc(p.Local), PunchDirection.Unknown, p.StatusCode, 1, null))], PunchSource.Adms, Ct);
        result.Accepted.ShouldBe(punches.Length);
    }

    /// <summary>
    /// Takes the test's payrolls away as it found them (reopened and deleted, so their settlements go) and leaves its employees
    /// out of the payrolls the tests after it make: their salary structures start a century later, each still on a date of its own
    /// (one structure of an employee per start date), and their requests are withdrawn.
    /// </summary>
    private sealed class Tidy(OvertimeEndToEndTests test) : IAsyncDisposable
    {
        public List<Guid> Runs { get; } = [];

        public List<Guid> Employees { get; } = [];

        public async ValueTask DisposeAsync()
        {
            foreach (var run in Enumerable.Reverse(Runs))
            {
                await RemoveRunAsync(test.Server, run);
            }

            await using var scope = test.Server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var employees = Employees;
            await db.Set<OvertimeRequest>().IgnoreQueryFilters().Where(r => employees.Contains(r.EmployeeId))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, OvertimeStatus.Cancelled), CancellationToken.None);
            await db.Set<EmployeeSalaryStructure>().IgnoreQueryFilters().Where(s => employees.Contains(s.EmployeeId))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.EffectiveFrom, x => x.EffectiveFrom.AddYears(100)), CancellationToken.None);
        }
    }
}
