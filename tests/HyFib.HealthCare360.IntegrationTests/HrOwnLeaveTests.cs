using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Attendance;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Leave;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// HR staff take leave too (Nana Hospitals, 18 December 2026): the HR manager applies for their own leave under My HR like
/// anyone else, and someone else decides it. They are not told that it waits for their review, since they cannot decide
/// it; the others who decide leave are.
/// </summary>
public sealed class HrOwnLeaveTests(HospitalServer server)
{
    private const string Employees = "/api/v1/hr/employees";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_HR_manager_applies_for_their_own_leave_and_someone_else_decides_it()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var manager = await server.SignInAsync(Users.HrManager);
        var own = await OwnEmployeeAsync(manager);
        var name = (await admin.GetAsync<EmployeeDetail>($"{Employees}/{own}")).FullName;
        var lossOfPay = (await manager.GetAsync<List<LeaveTypeDto>>("/api/v1/hr/leave/types")).Single(t => t.Code == "LOP").Id;
        var day = WorkingDay(52);

        var leave = await manager.PostAsync<Guid>("/api/v1/hr/me/leave/requests",
            new ApplyLeaveRequest(lossOfPay, day, LeaveSession.FirstHalf, day, LeaveSession.SecondHalf, "Family function", null));

        try
        {
            (await manager.GetAsync<List<LeaveRequestDto>>("/api/v1/hr/me/leave/requests")).Single(l => l.Id == leave).Status
                .ShouldBe(ApprovalStatus.Pending);

            // Told to the others who decide leave, not to the HR manager whose leave it is.
            (await ToldAsync(await UserIdAsync(admin), name)).ShouldBeTrue();
            (await ToldAsync(await UserIdAsync(manager), name)).ShouldBeFalse();

            // The HR manager does not decide it; the administrator does.
            (await TheatreCases.RefusalAsync(manager, HttpMethod.Post, $"/api/v1/hr/leave/requests/{leave}/approve", new DecisionRequest("Fine")))
                .ShouldBe((HttpStatusCode.Forbidden, LeaveService.OwnCode));
            await admin.PostAsync($"/api/v1/hr/leave/requests/{leave}/approve", new DecisionRequest("Enjoy the function"));
            (await manager.GetAsync<List<LeaveRequestDto>>("/api/v1/hr/me/leave/requests")).Single(l => l.Id == leave).Status
                .ShouldBe(ApprovalStatus.Approved);
        }
        finally
        {
            await admin.PostAsync($"/api/v1/hr/leave/requests/{leave}/cancel", new CancelLeaveRequest("Test over"));
        }
    }

    private static async Task<Guid> UserIdAsync(ApiClient user) =>
        (await user.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();

    private async Task<bool> ToldAsync(Guid userId, string employeeName)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserNotification>().AsNoTracking()
            .AnyAsync(n => n.UserId == userId && n.Title == "Leave request to review" && n.Body!.Contains(employeeName), Ct);
    }

    /// <summary>The employee record linked to <paramref name="user"/>'s account: one made the first time it is needed.</summary>
    private async Task<Guid> OwnEmployeeAsync(ApiClient user)
    {
        var userId = await UserIdAsync(user);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var linked = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Employee>().IgnoreQueryFilters().AsNoTracking()
                .Where(e => e.UserId == userId).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(Ct);
            if (linked is { } id)
            {
                return id;
            }
        }

        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var request = new SaveEmployeeRequest(
            null, "Own", null, "Leave" + Letters(6), Gender.Female, new DateOnly(1992, 3, 3), null, null, null, null, null, null, null,
            EmploymentType.Permanent, EmployeeStatus.Active, new DateOnly(2025, 12, 1), null, null, null, null, null, null, null,
            IsAttendanceExempt: true, SalaryPaymentMode.Cash, null, null, null, null, null, null, null, null)
        { UserId = userId };
        return (await admin.PostAsync<EmployeeCreated>($"{Employees}/", request)).Id;
    }

    /// <summary>A weekday this many days ahead that is not a national holiday (LOP counts working days only).</summary>
    private static DateOnly WorkingDay(int days)
    {
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(days);
        while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || (day.Month, day.Day) is (1, 26) or (5, 1) or (8, 15) or (10, 2))
        {
            day = day.AddDays(1);
        }

        return day;
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
