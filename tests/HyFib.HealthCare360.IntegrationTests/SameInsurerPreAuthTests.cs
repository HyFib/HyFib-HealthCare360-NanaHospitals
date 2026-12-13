using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A patient may hold two policies with one insurer, or renew a policy during the stay. The insurer's approvals for the stay
/// are its own (another insurer's never apply): the one under the stay's own policy comes first, however new another is;
/// failing one, the insurer's newest approval under another of the patient's policies with it applies, under that policy,
/// which the final bill (and a claim made from it) then names, and the running bill says so. A final bill drafted before an
/// approval changed which policy and approval apply is not finalized as it was drafted.
/// </summary>
public sealed class SameInsurerPreAuthTests(HospitalServer server)
{
    private const string Accounts = "/api/v1/billing/ip-accounts";
    private const string PreAuths = "/api/v1/insurance/preauths";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The policy is renewed during the stay, and the insurer approves the stay under the renewed policy.</summary>
    [Fact]
    public async Task An_approval_under_the_renewed_policy_applies_under_that_policy_and_the_running_bill_says_so()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var desk = await server.SignInAsync(HospitalServer.Users.InsuranceDesk);
        var checker = await server.SignInAsync(HospitalServer.Users.SecondInsuranceDesk);
        var insurer = await BillingStay.InsurerAsync(server, "Renewal Health");
        PolicyDto? old = null;
        await using var stay = await BillingStay.AdmitAsync(server, PayerType.Insurance, insurer.Id, async patient => old = await server.VerifiedPolicyAsync(patient, insurer.Id));
        await stay.ChargeAsync(billing, (await BillingStay.ServiceAsync(server, "Debridement (renewal test)", 20_000m)).Id);
        var account = await stay.AccountAsync(billing);
        account.PolicyId.ShouldBe(old!.Id);

        // Renewed, and approved under the renewed policy.
        var renewed = await server.VerifiedPolicyAsync(stay.PatientId, insurer.Id);
        var auth = await PreAuthorisedAsync(desk, checker, renewed.Id, stay.AdmissionId, 12_000m);

        var running = await billing.GetAsync<RunningBill>($"{Accounts}/{account.Id}/running-bill");
        running.Insurance.ShouldNotBeNull().Note.ShouldNotBeNull().ShouldContain("not the stay's policy");

        var draft = await billing.PostAsync<BillDetail>($"{Accounts}/{account.Id}/final-bill");
        (draft.PayerId, draft.PolicyId, draft.PreAuthorizationId, draft.PayerAmount).ShouldBe(((Guid?)insurer.Id, (Guid?)renewed.Id, (Guid?)auth, 12_000m));
        await DiscardAsync(billing, draft);
    }

    /// <summary>
    /// Two policies with the insurer, and an approval under each: the one under the stay's own policy applies, though the
    /// other is newer; nothing is said on the running bill.
    /// </summary>
    [Fact]
    public async Task The_approval_under_the_stays_own_policy_comes_before_a_newer_one_under_another()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var desk = await server.SignInAsync(HospitalServer.Users.InsuranceDesk);
        var checker = await server.SignInAsync(HospitalServer.Users.SecondInsuranceDesk);
        var insurer = await BillingStay.InsurerAsync(server, "Twin Cover");
        PolicyDto? first = null;
        PolicyDto? second = null;
        await using var stay = await BillingStay.AdmitAsync(server, PayerType.Insurance, insurer.Id, async patient =>
        {
            first = await server.VerifiedPolicyAsync(patient, insurer.Id);
            second = await server.VerifiedPolicyAsync(patient, insurer.Id);
        });
        await stay.ChargeAsync(billing, (await BillingStay.ServiceAsync(server, "Debridement (two policies test)", 20_000m)).Id);
        var account = await stay.AccountAsync(billing);
        var own = account.PolicyId.ShouldNotBeNull();
        var other = own == first!.Id ? second!.Id : first.Id;

        var ownAuth = await PreAuthorisedAsync(desk, checker, own, stay.AdmissionId, 7_000m);
        await PreAuthorisedAsync(desk, checker, other, stay.AdmissionId, 5_000m);

        (await billing.GetAsync<RunningBill>($"{Accounts}/{account.Id}/running-bill")).Insurance.ShouldNotBeNull().Note.ShouldBeNull();
        var draft = await billing.PostAsync<BillDetail>($"{Accounts}/{account.Id}/final-bill");
        (draft.PolicyId, draft.PreAuthorizationId, draft.PayerAmount).ShouldBe(((Guid?)own, (Guid?)ownAuth, 7_000m));
        await DiscardAsync(billing, draft);
    }

    /// <summary>
    /// A final bill drafted before the insurer approved the stay (under the patient's other policy with it) names neither
    /// that policy nor the approval: it is refused at finalizing, and prepared again it names both.
    /// </summary>
    [Fact]
    public async Task A_final_bill_drafted_before_an_approval_changed_its_policy_is_not_finalized()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var desk = await server.SignInAsync(HospitalServer.Users.InsuranceDesk);
        var checker = await server.SignInAsync(HospitalServer.Users.SecondInsuranceDesk);
        var insurer = await BillingStay.InsurerAsync(server, "Late Approval");
        PolicyDto? first = null;
        await using var stay = await BillingStay.AdmitAsync(server, PayerType.Insurance, insurer.Id, async patient => first = await server.VerifiedPolicyAsync(patient, insurer.Id));
        await stay.ChargeAsync(billing, (await BillingStay.ServiceAsync(server, "Wound review (policy change test)", 9_000m)).Id);
        var account = await stay.AccountAsync(billing);
        var draft = await billing.PostAsync<BillDetail>($"{Accounts}/{account.Id}/final-bill");
        (draft.PolicyId, draft.PreAuthorizationId).ShouldBe(((Guid?)first!.Id, (Guid?)null));

        var renewed = await server.VerifiedPolicyAsync(stay.PatientId, insurer.Id);
        var auth = await PreAuthorisedAsync(desk, checker, renewed.Id, stay.AdmissionId, 4_000m);
        using (var refused = await billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("billing.final_bill_payer_changed");
        }

        var again = await billing.PostAsync<BillDetail>($"{Accounts}/{account.Id}/final-bill");
        (again.Id, again.PolicyId, again.PreAuthorizationId).ShouldBe((draft.Id, (Guid?)renewed.Id, (Guid?)auth));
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

    private static async Task DiscardAsync(ApiClient billing, BillDetail draft)
    {
        using var discarded = await billing.SendRawAsync(HttpMethod.Delete, $"/api/v1/billing/bills/{draft.Id}?version={draft.Version}");
        discarded.IsSuccessStatusCode.ShouldBeTrue(await discarded.Content.ReadAsStringAsync(Ct));
    }
}
