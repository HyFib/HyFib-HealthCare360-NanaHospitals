using System.Globalization;
using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Attendance;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Leave;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The steps the HR tests of the 2 December 2026 review share: an employee of the test's own, an approved salary structure, a
/// month's payroll and its payslips, putting a month back as it was found for the tests that use it after, and the punches of
/// a recent working day and the attendance they make.
/// </summary>
internal static class HrReviewSteps
{
    public const string Employees = "/api/v1/hr/employees";
    public const string Payroll = "/api/v1/hr/payroll";
    public const string Leave = "/api/v1/hr/leave";
    public const string Attendance = "/api/v1/hr/attendance";

    private static int _lastPin = Random.Shared.Next(100_000, 900_000);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));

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

    /// <summary>A weekday at least <paramref name="daysAgo"/> days back, neither it nor the day before or after it a holiday, within the 45 days a correction may be asked for.</summary>
    public static async Task<DateOnly> RecentWorkingDayAsync(ApiClient hr, int daysAgo)
    {
        var holidays = (await hr.GetAsync<List<HolidayDto>>($"/api/v1/hr/holidays?year={Today.Year}"))
            .Concat(await hr.GetAsync<List<HolidayDto>>($"/api/v1/hr/holidays?year={Today.Year - 1}"))
            .Select(h => h.Date).ToHashSet();
        var day = Today.AddDays(-daysAgo);
        while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || holidays.Contains(day) || holidays.Contains(day.AddDays(1)) || holidays.Contains(day.AddDays(-1)))
        {
            day = day.AddDays(-1);
        }

        return day;
    }

    /// <summary>The employee's attendance on <paramref name="day"/>, as the attendance sheet lists it.</summary>
    public static async Task<AttendanceDayDto> DayAsync(ApiClient hr, Guid employeeId, DateOnly day) =>
        (await hr.GetAsync<PagedResult<AttendanceDayDto>>(string.Create(CultureInfo.InvariantCulture,
            $"{Attendance}?from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}&employeeId={employeeId}"))).Items.ShouldHaveSingleItem();

    /// <summary>
    /// A punch the terminal recorded at <paramref name="local"/> (India time), straight into the store: an ordinary one, or one
    /// made with an overtime key (<paramref name="statusCode"/> 4 for OT-In, 5 for OT-Out, as the terminal sends them).
    /// </summary>
    public static async Task PunchAsync(HospitalServer server, Guid employeeId, string pin, DateTime local, int? statusCode = null)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facility = await db.Set<Employee>().IgnoreQueryFilters().Where(e => e.Id == employeeId).Select(e => e.FacilityId).SingleAsync(Ct);
        db.Add(new AttendancePunch
        {
            FacilityId = facility,
            EmployeeId = employeeId,
            Pin = pin,
            PunchedAt = HrClock.ToUtc(local),
            Direction = statusCode == 5 ? PunchDirection.Out : PunchDirection.In,
            StatusCode = statusCode,
            Source = PunchSource.DeviceApi,
            ReceivedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// A terminal PIN no other employee of the run has, and no punch of the run has used. A facility's PINs are unique
    /// (<c>employee.pin_in_use</c>) and a run's tests share the server's database, so a PIN drawn at random is one day one
    /// another test already gave out. These count up from a random start instead: six digits, which the seeded staff's
    /// four-digit PINs never meet.
    /// </summary>
    public static string Pin() => Interlocked.Increment(ref _lastPin).ToString(CultureInfo.InvariantCulture);

    public static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
