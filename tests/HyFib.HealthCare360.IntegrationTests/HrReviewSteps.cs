using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Leave;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The steps the HR tests of the 2 December 2026 review share: an employee of the test's own, an approved salary structure, a
/// month's payroll and its payslips, and putting a month back as it was found for the tests that use it after.
/// </summary>
internal static class HrReviewSteps
{
    public const string Employees = "/api/v1/hr/employees";
    public const string Payroll = "/api/v1/hr/payroll";
    public const string Leave = "/api/v1/hr/leave";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>An employee joined on 1 December 2025, exempt from attendance unless asked otherwise (so every day is paid without punches).</summary>
    public static SaveEmployeeRequest Employee(string surname, SalaryPaymentMode mode = SalaryPaymentMode.Cash, bool exempt = true, BankDetailsInput? bank = null) => new(
        null, "Review", null, surname + Letters(6), Gender.Female, new DateOnly(1991, 6, 1), null, null, null, null, null, null, null,
        EmploymentType.Permanent, EmployeeStatus.Active, new DateOnly(2025, 12, 1), null, null, null, null, null, null, null,
        IsAttendanceExempt: exempt, mode, null, null, null, null, null, null, bank, null);

    /// <summary>A salary structure of basic and house rent at 40 % of it, no PF, ESI or professional tax, approved by the other HR user.</summary>
    public static async Task StructureAsync(HospitalServer server, ApiClient hr, Guid employeeId, decimal basic, DateOnly from)
    {
        var components = (await hr.GetAsync<List<SalaryComponentDto>>($"{Payroll}/components")).ToDictionary(c => c.Code);
        var asked = await hr.PostAsync<ApprovalRequestDto>($"{Employees}/{employeeId}/salary-structures", new SaveSalaryStructureRequest(
            from, null, 0, PfApplicable: false, PfOnActualBasic: false, EsiApplicable: false, null, "Appointment letter",
            [new SalaryStructureLineInput(components["BASIC"].Id, basic), new SalaryStructureLineInput(components["HRA"].Id, 40)]));
        await server.ApproveHrChangeAsync(asked.Id);
    }

    /// <summary>The month's payroll: a new one, or the one already made for that month.</summary>
    public static async Task<Guid> RunAsync(ApiClient hr, int year, int month)
    {
        using (var created = await hr.SendRawAsync(HttpMethod.Post, $"{Payroll}/runs", new CreatePayrollRunRequest(year, month, null)))
        {
            if (created.StatusCode != HttpStatusCode.Conflict)
            {
                return await ApiClient.ReadAsync<Guid>(created, HttpMethod.Post, $"{Payroll}/runs");
            }
        }

        return (await hr.GetAsync<PagedResult<PayrollRunDto>>($"{Payroll}/runs?year={year}&pageSize=12")).Items.Single(r => r.Month == month).Id;
    }

    public static async Task<PayrollRunStatus> StatusAsync(ApiClient hr, Guid run) => (await hr.GetAsync<PayrollRunDto>($"{Payroll}/runs/{run}")).Status;

    public static async Task<PayslipDto> PayslipAsync(ApiClient hr, Guid run, EmployeeCreated employee)
    {
        var listed = (await hr.GetAsync<PagedResult<PayslipListItem>>($"{Payroll}/runs/{run}/payslips?search={employee.EmployeeCode}")).Items.Single(p => p.EmployeeId == employee.Id);
        return await hr.GetAsync<PayslipDto>($"{Payroll}/payslips/{listed.Id}");
    }

    /// <summary>
    /// Takes a month's payroll away as the tests found it: reopened when approved, and deleted with what another module posted
    /// to it taken off first (a payroll holding those is not deleted).
    /// </summary>
    public static async Task RemoveRunAsync(HospitalServer server, Guid run)
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        if (await StatusAsync(admin, run) == PayrollRunStatus.Approved)
        {
            await manager.PostAsync($"{Payroll}/runs/{run}/reopen", new ReopenPayrollRequest("Test over"));
        }

        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PayrollInput>().IgnoreQueryFilters()
                .Where(i => i.PayrollRunId == run && i.Source == PayrollInputSource.Integration && !i.IsDeleted)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsDeleted, true).SetProperty(i => i.DeletedAt, DateTimeOffset.UtcNow), CancellationToken.None);
        }

        using var deleted = await admin.SendRawAsync(HttpMethod.Delete, $"{Payroll}/runs/{run}");
        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync(CancellationToken.None));
    }

    public static async Task<Guid> LeaveTypeAsync(ApiClient hr, string code) =>
        (await hr.GetAsync<List<LeaveTypeDto>>($"{Leave}/types")).Single(t => t.Code == code).Id;

    /// <summary>A one-day leave of the type, applied for by <paramref name="hr"/> on the employee's behalf.</summary>
    public static Task<Guid> ApplyAsync(ApiClient hr, Guid employeeId, Guid type, DateOnly day, DateOnly? to = null) =>
        hr.PostAsync<Guid>($"{Employees}/{employeeId}/leave-requests",
            new ApplyLeaveRequest(type, day, LeaveSession.FirstHalf, to ?? day, LeaveSession.SecondHalf, "Family function", null));

    /// <summary>The employee record linked to <paramref name="user"/>'s sign-in: the one HR has, or one the administrator adds now.</summary>
    public static async Task<EmployeeCreated> OwnEmployeeAsync(HospitalServer server, ApiClient user)
    {
        var userId = (await user.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var linked = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Employee>().IgnoreQueryFilters().AsNoTracking()
                .Where(e => e.UserId == userId && !e.IsDeleted && e.Status != EmployeeStatus.Separated)
                .Select(e => new EmployeeCreated(e.Id, e.EmployeeCode, null)).FirstOrDefaultAsync(Ct);
            if (linked is not null)
            {
                return linked;
            }
        }

        var admin = await server.SignInAsync(Users.HospitalAdmin);
        return await admin.PostAsync<EmployeeCreated>($"{Employees}/", Employee("Own") with { FirstName = "Own", UserId = userId });
    }

    public static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
