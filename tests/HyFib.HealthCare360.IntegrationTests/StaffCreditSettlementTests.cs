using System.Globalization;
using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Features.Canteen;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Staff canteen credit is deducted from salaries once a month (CAN-03). Two settlements of a month asked for at once (a
/// double click, two clerks) take turns: the first deducts, the second is told the month is settled, and the balance is
/// deducted once. Before, both read that nothing was settled before either wrote: the second failed as a duplicate, or
/// on a deadlock, and a settlement asked for again later "succeeded" with nothing deducted and nothing said.
/// </summary>
public sealed class StaffCreditSettlementTests(HospitalServer server)
{
    private const string Settlements = "/api/v1/canteen/staff-credit/settlements";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Two_settlements_of_a_month_at_once_deduct_it_once_and_the_other_is_told_it_is_settled()
    {
        var clerk = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var otherClerk = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var (code, month) = await CreditAsync(clerk);
        var request = new SettleStaffCreditRequest(month, $"Salary {month}", [code]);

        var outcomes = await Task.WhenAll(SettleAsync(clerk, request), SettleAsync(otherClerk, request));

        outcomes.Count(o => o.Status == HttpStatusCode.OK).ShouldBe(1, string.Join("; ", outcomes));
        outcomes.Single(o => o.Status != HttpStatusCode.OK).ShouldBe((HttpStatusCode.Conflict, "canteen.period_settled"));
        (await DeductionsAsync(code, month)).ShouldBe(1, "the month's balance is deducted from the salary once");

        // Asked again later, it is refused, not "settled" a second time with nothing deducted.
        (await SettleAsync(clerk, request)).ShouldBe((HttpStatusCode.Conflict, "canteen.period_settled"));
    }

    /// <summary>
    /// An employee of the clerk's hospital owing for canteen meals in a month long past whose payroll is still open to the
    /// deduction and whose credit nothing has settled. The month is of 2001 to 2014, years no other test's payroll uses:
    /// AnalyticsTargetsAndStatutoryReportTests approves February 2019's for the same hospital, and a month whose payroll is
    /// approved takes no deduction, so both settlements answered 200 with the employee skipped and nothing deducted. One
    /// approved or settled before, by an earlier run against the same database, is not taken either.
    /// </summary>
    private async Task<(string Code, string Month)> CreditAsync(ApiClient clerk)
    {
        var facilityId = (await clerk.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId ?? throw new InvalidOperationException("The clerk has no facility.");
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        DateOnly month;
        do
        {
            month = new DateOnly(2001 + Random.Shared.Next(14), 1 + Random.Shared.Next(12), 1);
        }
        while (!await OpenToDeductionAsync(db, facilityId, month));

        var employee = await db.Set<Employee>().IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.FacilityId == facilityId && !e.IsDeleted)
            .OrderBy(e => e.EmployeeCode)
            .Select(e => e.EmployeeCode)
            .FirstAsync(Ct);
        db.Add(new StaffCreditEntry
        {
            FacilityId = facilityId,
            EmployeeCode = employee,
            EntryDate = month.AddDays(9),
            Kind = StaffCreditEntryKind.Sale,
            Amount = 240m,
            Reference = "Canteen meals",
        });
        await db.SaveChangesAsync(Ct);
        return (employee, month.ToString("yyyy-MM", CultureInfo.InvariantCulture));
    }

    /// <summary>Whether the hospital's payroll of the month takes a deduction (none made yet, or not approved) and no staff credit of it is settled.</summary>
    private static async Task<bool> OpenToDeductionAsync(HospitalDbContext db, Guid facilityId, DateOnly month)
    {
        var period = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var closed = await db.Set<PayrollRun>().IgnoreQueryFilters().AnyAsync(r => r.FacilityId == facilityId && r.Year == month.Year
            && r.Month == month.Month && r.Status != PayrollRunStatus.Draft && r.Status != PayrollRunStatus.Processed, Ct);
        var settled = await db.Set<StaffCreditEntry>().IgnoreQueryFilters()
            .AnyAsync(e => e.Kind == StaffCreditEntryKind.PayrollDeduction && e.SettlesPeriod == period, Ct);
        return !closed && !settled;
    }

    private static async Task<(HttpStatusCode Status, string? Code)> SettleAsync(ApiClient clerk, SettleStaffCreditRequest request)
    {
        using var response = await clerk.SendRawAsync(HttpMethod.Post, Settlements, request);
        if (response.IsSuccessStatusCode)
        {
            return (response.StatusCode, null);
        }

        var text = await response.Content.ReadAsStringAsync(Ct);
        using var problem = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
        return (response.StatusCode, problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : text);
    }

    private async Task<int> DeductionsAsync(string code, string month)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<StaffCreditEntry>().IgnoreQueryFilters()
            .CountAsync(e => e.EmployeeCode == code && e.Kind == StaffCreditEntryKind.PayrollDeduction && e.SettlesPeriod == month, Ct);
    }
}
