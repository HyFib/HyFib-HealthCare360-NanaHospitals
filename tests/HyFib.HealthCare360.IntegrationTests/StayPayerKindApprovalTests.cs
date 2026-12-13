using System.Net;
using System.Net.Http.Json;
using HyFib.HealthCare360.Modules.Billing;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Tariffs;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The staff and charity plans are concessions nobody verifies: one IP desk user used to put a stay on them at once, its
/// services priced again at the concession, because the plan asked was the one its kind of payer resolves to. A stay moved
/// to another kind of payer now waits for someone else who may approve discounts (<c>billing.ip_plan</c>), as a visit's
/// payer does; nothing changes until it is approved, and the approver reads what the stay's services come to.
/// </summary>
public sealed class StayPayerKindApprovalTests(HospitalServer server)
{
    private const string Accounts = "/api/v1/billing/ip-accounts";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_stay_moved_to_staff_waits_and_is_priced_at_the_staff_concession_only_once_approved()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var service = await BillingStay.ServiceAsync(server, "Physiotherapy session (staff test)", 400m);

        // The staff plan, the one a stay paid for by staff is priced on (the staff type's default), gives it at ₹300.
        var staffPlan = await server.SaveTariffPlanAsync(admin, new SaveTariffPlanRequest(
            "ST" + BillingStay.Letters(8).ToUpperInvariant(), "Staff concession " + BillingStay.Letters(4), TariffType.Staff, null, null, 0m,
            IsDefault: true, IsActive: true, Description: null, BedMultipliers: null, Version: null));
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        await server.SaveTariffPricesAsync(admin, staffPlan.Id, new SaveTariffPriceRequest(service.Id, 300m, today.AddDays(-1), null));

        await using var stay = await BillingStay.AdmitAsync(server);
        await stay.ChargeAsync(billing, service.Id);
        var account = await stay.AccountAsync(billing);
        (await UnbilledAsync(billing, account, service.Code)).ShouldBe(400m);

        // The desk moves the stay to staff on the plan its kind resolves to: asked for, not made.
        var toStaff = new UpdateIpAccountRequest(
            account.EstimatedAmount, PayerType.Staff, null, null, null, RepriceUnbilledCharges: true, Notes: null, account.Version)
        {
            Reason = "Staff nurse's father",
        };
        ApprovalRequestDto asked;
        using (var answer = await billing.SendRawAsync(HttpMethod.Put, $"{Accounts}/{account.Id}", toStaff))
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Accepted, await answer.Content.ReadAsStringAsync(Ct));
            asked = (await answer.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct)).ShouldNotBeNull();
        }

        asked.Kind.ShouldBe(StayPlanApprovals.Kind);
        asked.Summary.ShouldBe($"Admission {account.AdmissionNumber} billed to staff instead of self-pay, on {staffPlan.Name}");
        asked.Details.Single(d => d.Label == "Why it waits").Value.ShouldBe("The payer changes kind (self-pay → staff)");
        asked.Details.Single(d => d.Label == "On the plan asked").Value.ShouldContain(": −₹100.00");
        var waiting = await billing.GetAsync<IpAccountDetail>($"{Accounts}/{account.Id}");
        (waiting.PayerType, waiting.TariffPlanId).ShouldBe((PayerType.Self, account.TariffPlanId), "nothing changes until it is approved");
        waiting.PendingPlan.ShouldNotBeNull().Asked.PayerType.ShouldBe(PayerType.Staff);
        (await UnbilledAsync(billing, account, service.Code)).ShouldBe(400m);

        // Not the desk that asked: the accountant decides.
        (await billing.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}")).CanDecide.ShouldBeFalse();
        await server.ApproveAsAccountantAsync(asked.Id);
        var approved = await billing.GetAsync<IpAccountDetail>($"{Accounts}/{account.Id}");
        (approved.PayerType, approved.TariffPlanId).ShouldBe((PayerType.Staff, (Guid?)staffPlan.Id));
        (await UnbilledAsync(billing, account, service.Code)).ShouldBe(300m);
        await using var scope = server.Services.CreateAsyncScope();
        var id = account.Id.ToString();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>()
            .CountAsync(e => e.Action == "billing.ip.plan_changed" && e.EntityId == id, Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task A_stay_moved_to_charity_waits_even_on_the_plan_it_has()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        await using var stay = await BillingStay.AdmitAsync(server);
        var account = await stay.AccountAsync(billing);

        // Charity is priced on the hospital's general plan, the stay's own: still another kind of payer, so it waits.
        using var answer = await billing.SendRawAsync(HttpMethod.Put, $"{Accounts}/{account.Id}", new UpdateIpAccountRequest(
            account.EstimatedAmount, PayerType.Charity, null, null, null, RepriceUnbilledCharges: false, Notes: null, account.Version));
        answer.StatusCode.ShouldBe(HttpStatusCode.Accepted, await answer.Content.ReadAsStringAsync(Ct));
        var asked = (await answer.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct)).ShouldNotBeNull();
        asked.Details.Single(d => d.Label == "Why it waits").Value.ShouldBe("The payer changes kind (self-pay → charity)");
        (await billing.GetAsync<IpAccountDetail>($"{Accounts}/{account.Id}")).PayerType.ShouldBe(PayerType.Self);
        await billing.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}/withdraw", new WithdrawApprovalRequest(asked.Version));
    }

    /// <summary>
    /// EHR-07: a stay's payer change asked for before the patient's record was restricted (VIP) is approved only by someone
    /// who may open the record. One who may not is refused, and the stay keeps its payer; once they break the glass, their
    /// approval moves it.
    /// </summary>
    [Fact]
    public async Task On_a_restricted_record_a_stays_payer_is_changed_only_by_an_approver_who_may_open_it()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        await using var stay = await BillingStay.AdmitAsync(server);
        var account = await stay.AccountAsync(billing);
        var asked = await DischargeStays.AcceptedAsync(billing, HttpMethod.Put, $"{Accounts}/{account.Id}", new UpdateIpAccountRequest(
            account.EstimatedAmount, PayerType.Charity, null, null, null, RepriceUnbilledCharges: false, Notes: null, account.Version));
        await RestrictedRecords.MakeVipAsync(server, stay.PatientId);
        var approver = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "stay payers", BillingPermissions.DiscountsApprove);

        await RestrictedRecordActors.ApprovedOnceTheGlassIsBrokenAsync(server, approver, asked, stay.PatientId);
        await RestrictedRecords.MakeVipAsync(server, stay.PatientId, vip: false);
        (await billing.GetAsync<IpAccountDetail>($"{Accounts}/{account.Id}")).PayerType.ShouldBe(PayerType.Charity);
    }

    /// <summary>What the stay's unbilled lines of the service come to on its running bill.</summary>
    private static async Task<decimal> UnbilledAsync(ApiClient billing, IpAccountDetail account, string serviceCode) =>
        (await billing.GetAsync<RunningBill>($"{Accounts}/{account.Id}/running-bill")).Lines
        .Where(l => l.ServiceCode == serviceCode && l.Status == ChargeStatus.Unbilled)
        .Sum(l => l.NetAmount);
}
