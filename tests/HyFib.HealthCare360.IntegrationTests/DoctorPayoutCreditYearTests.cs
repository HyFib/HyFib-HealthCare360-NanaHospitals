using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.DoctorFees;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A doctor's payout is credited (Form 26Q's date) when it is approved, and its TDS was worked out when it was prepared: it
/// is approved only in the financial year it was prepared in. The year's fees that decide the TDS are the payouts credited
/// in it, by the day each was approved.
/// </summary>
public sealed class DoctorPayoutCreditYearTests(HospitalServer server)
{
    private const string Fees = "/api/v1/doctor-fees";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_payout_prepared_in_an_earlier_financial_year_is_not_approved()
    {
        var staff = await StaffAsync();
        var (doctorId, _) = await DoctorBilledAsync(staff);
        var id = await PrepareAsync(staff.Accountant, doctorId);
        await PreparedOnAsync(id, server.Today.AddYears(-1));

        var payout = await staff.Admin.GetAsync<PayoutDto>($"{Fees}/payouts/{id}");
        using var response = await staff.Admin.SendRawAsync(HttpMethod.Post, $"{Fees}/payouts/{id}/approve", new PayoutVersionRequest(payout.Version));
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, text);
        using var problem = JsonDocument.Parse(text);
        problem.RootElement.GetProperty("code").GetString().ShouldBe("doctorfees.payout_other_year");
        (await staff.Admin.GetAsync<PayoutDto>($"{Fees}/payouts/{id}")).Status.ShouldBe(PayoutStatus.Draft);
    }

    [Fact]
    public async Task A_payout_approved_this_year_counts_in_this_years_fees_whenever_it_was_prepared()
    {
        var staff = await StaffAsync();
        var (doctorId, surgery) = await DoctorBilledAsync(staff);

        // ₹30,000 approved this year, though (as old data may hold it) prepared in the year before.
        var first = await PrepareAsync(staff.Accountant, doctorId);
        await ApproveAsync(staff.Admin, first);
        await PreparedOnAsync(first, server.Today.AddYears(-1));

        // ₹30,000 more: the year's ₹60,000 credited is over ₹50,000, so all of it is taxed, at 20 % without a PAN.
        await new DoctorFeeStatementTests(server).BillAsync(staff.Billing, (surgery, 1m, doctorId));
        var second = await PrepareAsync(staff.Accountant, doctorId);
        await ApproveAsync(staff.Admin, second);
        (await staff.Admin.GetAsync<PayoutDto>($"{Fees}/payouts/{second}")).TdsAmount.ShouldBe(12_000m);
    }

    private async Task<(ApiClient Admin, ApiClient Billing, ApiClient Accountant)> StaffAsync() =>
        (await server.SignInAsync(HospitalServer.Users.HospitalAdmin), await server.SignInAsync(HospitalServer.Users.Billing),
            await server.SignInAsync(HospitalServer.Users.Accountant));

    /// <summary>A doctor who earns all of what a ₹30,000 procedure is billed at, with one bill of it today.</summary>
    private async Task<(Guid DoctorId, ServiceItemDto Surgery)> DoctorBilledAsync((ApiClient Admin, ApiClient Billing, ApiClient Accountant) staff)
    {
        var doctor = await DoctorFeeStatementTests.DoctorAsync(staff.Admin);
        var surgery = await DoctorFeeStatementTests.ServiceAsync(server, staff.Admin, "Laparoscopic hernia repair", 30_000m);
        await DoctorFeeStatementTests.RuleAsync(server, staff.Accountant, doctor.Id, surgery.Id, null, ShareMethod.Percentage, 100m, server.Today);
        await new DoctorFeeStatementTests(server).BillAsync(staff.Billing, (surgery, 1m, doctor.Id));
        return (doctor.Id, surgery);
    }

    private async Task<Guid> PrepareAsync(ApiClient accountant, Guid doctorId) =>
        (await accountant.PostAsync<JsonElement>($"{Fees}/payouts", new CreatePayoutRequest(doctorId, server.Today, server.Today, null, null, null)))
            .GetProperty("id").GetGuid();

    private static async Task ApproveAsync(ApiClient admin, Guid id)
    {
        var payout = await admin.GetAsync<PayoutDto>($"{Fees}/payouts/{id}");
        await admin.PostAsync($"{Fees}/payouts/{id}/approve", new PayoutVersionRequest(payout.Version));
    }

    /// <summary>The payout as if it had been prepared on <paramref name="day"/>, at noon in India.</summary>
    private async Task PreparedOnAsync(Guid id, DateOnly day)
    {
        var at = new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.FromHours(5.5));
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<DoctorPayout>().IgnoreQueryFilters().Where(p => p.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.CreatedAt, at), Ct)).ShouldBe(1);
    }
}
