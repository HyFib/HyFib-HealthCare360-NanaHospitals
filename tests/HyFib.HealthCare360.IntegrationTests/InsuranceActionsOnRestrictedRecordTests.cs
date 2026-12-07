using HyFib.HealthCare360.Modules.Billing;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Opening a policy names its insured patient, so it opens a restricted (VIP) patient's record as opening the record does
/// (EHR-07): <c>GET /api/v1/insurance/policies/{id}</c> is refused to a user who may not open the record, and a
/// break-the-glass grant, or the restricted-read permission, lets them through. The staff app opens a policy only from the
/// stay's bill, which already checks (PatientAccessGuardTests, the baseline).
/// </summary>
public sealed class InsuranceActionsOnRestrictedRecordTests(HospitalServer server)
{
    public static TheoryData<string> Actions => ["get-policy"];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        action.ShouldBe("get-policy");
        var policy = await RestrictedPolicyAsync();
        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "insurance " + action, BillingPermissions.PoliciesManage);
        var before = await RestrictedRecordActors.FootprintAsync(server, policy.PatientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, HttpMethod.Get, $"/api/v1/insurance/policies/{policy.Id}");
        (await RestrictedRecordActors.FootprintAsync(server, policy.PatientId)).ShouldBe(before);

        await RestrictedRecordActors.BreakGlassAsync(user, policy.PatientId);
        (await user.GetAsync<PolicyDto>($"/api/v1/insurance/policies/{policy.Id}")).ShouldSatisfyAllConditions(
            p => p.Id.ShouldBe(policy.Id), p => p.PatientId.ShouldBe(policy.PatientId), p => p.PolicyNumberMasked.ShouldBe(policy.PolicyNumberMasked));

        var another = await RestrictedPolicyAsync();
        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "insurance " + action, BillingPermissions.PoliciesManage);
        (await mayOpen.GetAsync<PolicyDto>($"/api/v1/insurance/policies/{another.Id}")).Id.ShouldBe(another.Id);
    }

    /// <summary>A patient's policy, recorded by the billing desk, then the patient made restricted (VIP).</summary>
    private async Task<PolicyDto> RestrictedPolicyAsync()
    {
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var insurer = await BillingStay.InsurerAsync(server, "Restricted policy insurer");
        var policy = await server.VerifiedPolicyAsync(patient.Id, insurer.Id);
        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        return policy;
    }
}
