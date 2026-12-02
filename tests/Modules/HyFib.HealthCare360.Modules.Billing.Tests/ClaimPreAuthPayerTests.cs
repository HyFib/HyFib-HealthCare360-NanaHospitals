using HyFib.HealthCare360.Modules.Billing.Services;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// A claim is its bill's payer's: of the pre-authorisation its bill names, it takes only one of that payer's, under the
/// bill's policy, never one of the insurer a stay had before it moved to this payer.
/// </summary>
public sealed class ClaimPreAuthPayerTests
{
    private static readonly Guid Insurer = Guid.NewGuid();
    private static readonly Guid FormerInsurer = Guid.NewGuid();
    private static readonly Guid Policy = Guid.NewGuid();
    private static readonly Guid OtherPolicy = Guid.NewGuid();

    [Fact]
    public void The_payers_own_pre_auth_under_the_bills_policy_is_the_claims() =>
        ClaimService.IsPayersPreAuth(Insurer, Policy, Insurer, Policy).ShouldBeTrue();

    [Fact]
    public void A_former_insurers_pre_auth_is_not_the_claims() =>
        ClaimService.IsPayersPreAuth(FormerInsurer, OtherPolicy, Insurer, Policy).ShouldBeFalse();

    [Fact]
    public void A_pre_auth_under_another_policy_than_the_bills_is_not_the_claims() =>
        ClaimService.IsPayersPreAuth(Insurer, OtherPolicy, Insurer, Policy).ShouldBeFalse();

    [Fact]
    public void On_a_bill_that_names_no_policy_of_its_payer_only_the_payers_pre_auth_is_the_claims()
    {
        ClaimService.IsPayersPreAuth(Insurer, OtherPolicy, Insurer, null).ShouldBeTrue();
        ClaimService.IsPayersPreAuth(FormerInsurer, OtherPolicy, Insurer, null).ShouldBeFalse();
    }
}
