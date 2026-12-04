using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.HrReviewSteps;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Leave or a correction on days of a month locks the month even before its payroll has been made (Codex review of #434, P1):
/// a payroll made meanwhile is processed under the same lock, so it waits for the change instead of being worked out, and
/// then approved, on the attendance from before it.
/// </summary>
/// <remarks>Uses a month of its own (June 2024) and removes its payroll afterwards.</remarks>
public sealed class PayrollMonthLockTests(HospitalServer server)
{
    private const int Year = 2024;
    private const int Month = 6;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_payroll_made_while_a_change_to_its_month_is_being_saved_is_processed_only_once_the_change_is_saved()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var facilityId = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId
                         ?? throw new InvalidOperationException("The hospital administrator has no facility.");

        // A leave decision on days of the month is being saved, as LeaveService saves one: it has locked the month, whose payroll
        // has not been made yet.
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await using var leave = await db.Database.BeginTransactionAsync(Ct);
        await PayrollRunLocks.LockMonthsAsync(db, facilityId, new DateOnly(Year, Month, 10), new DateOnly(Year, Month, 12), Ct);

        var run = await RunAsync(admin, Year, Month);
        try
        {
            // Meanwhile the month's payroll is made and sent to be processed: it waits for the leave decision.
            var processing = admin.PostAsync<PayrollProcessResult>($"{Payroll}/runs/{run}/process");
            var first = await Task.WhenAny(processing, Task.Delay(TimeSpan.FromSeconds(3), Ct));
            first.ShouldNotBe(processing, "the month's payroll was processed while a change to the month was still being saved");

            // Saved, the decision lets it go: the payroll is processed on the attendance it left.
            await leave.CommitAsync(Ct);
            await processing.WaitAsync(TimeSpan.FromMinutes(1), Ct);
            (await StatusAsync(admin, run)).ShouldBe(PayrollRunStatus.Processed);
        }
        finally
        {
            await RemoveRunAsync(server, run);
        }
    }
}
