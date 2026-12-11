using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A stay that moves from one insurer to another keeps the first insurer's pre-authorisation on record, but its bill is the
/// new insurer's: only that insurer's approval, under the stay's policy with it, caps what it pays, and the bill (which a
/// claim copies) names that approval and policy, never the first insurer's. Before, the approval was found by the stay
/// alone: the first insurer's ₹15,000 capped, and was claimed as, the new insurer's share.
/// </summary>
public sealed class PayerSwitchPreAuthTests(HospitalServer server)
{
    private const string PreAuths = "/api/v1/insurance/preauths";

    [Fact]
    public async Task A_former_insurers_pre_authorisation_neither_caps_nor_names_the_new_insurers_share()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var desk = await server.SignInAsync(HospitalServer.Users.InsuranceDesk);
        var checker = await server.SignInAsync(HospitalServer.Users.SecondInsuranceDesk);
        var first = await BillingStay.InsurerAsync(server, "Acme Health");
        var next = await BillingStay.InsurerAsync(server, "Bharat General");
        PolicyDto? firstPolicy = null;
        PolicyDto? nextPolicy = null;
        await using var stay = await BillingStay.AdmitAsync(server, PayerType.Insurance, first.Id, async patient =>
        {
            firstPolicy = await server.VerifiedPolicyAsync(patient, first.Id);
            nextPolicy = await server.VerifiedPolicyAsync(patient, next.Id);
        });
        var service = await BillingStay.ServiceAsync(server, "Debridement (payer switch test)", 20_000m);
        await stay.ChargeAsync(billing, service.Id);

        // The first insurer approves ₹15,000 for the stay; its share is capped there.
        var firstAuth = await PreAuthorisedAsync(desk, checker, firstPolicy!.Id, stay.AdmissionId, 15_000m);
        var account = await stay.AccountAsync(billing);
        (account.PayerId, account.PolicyId).ShouldBe(((Guid?)first.Id, (Guid?)firstPolicy.Id));
        var onFirst = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        (onFirst.PreAuthorizationId, onFirst.PayerAmount).ShouldBe(((Guid?)firstAuth, 15_000m));
        await DiscardAsync(billing, onFirst);

        // The stay moves to the other insurer (an insurer again, on cover a second person verified: made at once).
        account = await server.UpdateStayAsync(billing, account.Id, new UpdateIpAccountRequest(
            account.EstimatedAmount, PayerType.Insurance, next.Id, null, nextPolicy!.Id, RepriceUnbilledCharges: false, Notes: null, account.Version));
        account.PayerId.ShouldBe(next.Id);

        // Its final bill is the new insurer's, which has approved nothing: the patient pays it all, and the bill names the new
        // insurer's policy and no approval, so a claim made from it carries none of the first insurer's.
        var onNext = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        (onNext.PayerId, onNext.PolicyId, onNext.PreAuthorizationId, onNext.PayerAmount)
            .ShouldBe(((Guid?)next.Id, (Guid?)nextPolicy.Id, (Guid?)null, 0m));
        onNext.PatientAmount.ShouldBe(onNext.NetAmount);

        // Once the new insurer approves ₹5,000, its own approval caps its share.
        var nextAuth = await PreAuthorisedAsync(desk, checker, nextPolicy.Id, stay.AdmissionId, 5_000m);
        var refreshed = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        (refreshed.Id, refreshed.PreAuthorizationId, refreshed.PayerAmount).ShouldBe((onNext.Id, (Guid?)nextAuth, 5_000m));
        await DiscardAsync(billing, refreshed);
    }

    [Fact]
    public async Task A_final_bill_prepared_for_the_payer_the_stay_left_is_not_finalized()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var first = await BillingStay.InsurerAsync(server, "Chola Care");
        var next = await BillingStay.InsurerAsync(server, "Deccan Assure");
        await using var stay = await BillingStay.AdmitAsync(server, PayerType.Insurance, first.Id, async patient =>
        {
            await server.VerifiedPolicyAsync(patient, first.Id);
            await server.VerifiedPolicyAsync(patient, next.Id);
        });
        await stay.ChargeAsync(billing, (await BillingStay.ServiceAsync(server, "Wound review (payer switch test)", 900m)).Id);
        var account = await stay.AccountAsync(billing);
        var draft = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        draft.PayerId.ShouldBe(first.Id);

        // Moved to the other insurer without re-pricing, the draft prepared for the first one stays as it was: finalized, it
        // would bill the first insurer, and a claim would follow it there.
        await server.UpdateStayAsync(billing, account.Id, new UpdateIpAccountRequest(
            account.EstimatedAmount, PayerType.Insurance, next.Id, null, null, RepriceUnbilledCharges: false, Notes: null, account.Version));
        using (var refused = await billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("billing.final_bill_payer_changed");
        }

        // Prepared again, it is the new insurer's.
        var again = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        (again.Id, again.PayerId).ShouldBe((draft.Id, (Guid?)next.Id));
        await DiscardAsync(billing, again);
    }

    /// <summary>
    /// The insurance desk raises the cashless request for the stay under the policy and submits it, and records the insurer's
    /// approval of <paramref name="amount"/>, which another insurance desk user checks.
    /// </summary>
    private static async Task<Guid> PreAuthorisedAsync(ApiClient desk, ApiClient checker, Guid policyId, Guid admissionId, decimal amount)
    {
        var id = (await desk.PostAsync<JsonElement>(PreAuths, new SavePreAuthRequest(
            policyId, admissionId, null, amount, "L03.1 Cellulitis of other parts of limb (right leg)", null, "Cellulitis of the right leg; IV antibiotics and debridement.", 4, null, null)))
            .GetProperty("id").GetGuid();
        await desk.PostAsync($"{PreAuths}/{id}/submit");
        var submitted = await desk.GetAsync<PreAuthDetail>($"{PreAuths}/{id}");
        var asked = await desk.PostAsync<ApprovalRequestDto>(
            $"{PreAuths}/{id}/approve", new ApprovePreAuthRequest(amount, "PA-" + BillingStay.Letters(6).ToUpperInvariant(), submitted.Version));
        await MakerChecker.ApproveAsync(checker, asked);
        return id;
    }

    /// <summary>The draft final bill discarded, so the stay can be cancelled when the test ends.</summary>
    private static async Task DiscardAsync(ApiClient billing, BillDetail draft)
    {
        using var discarded = await billing.SendRawAsync(HttpMethod.Delete, $"/api/v1/billing/bills/{draft.Id}?version={draft.Version}");
        discarded.IsSuccessStatusCode.ShouldBeTrue(await discarded.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}
