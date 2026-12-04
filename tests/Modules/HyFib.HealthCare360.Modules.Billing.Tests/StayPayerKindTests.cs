using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// A stay moved to another kind of payer waits for a second person, as a visit's payer does: the staff and charity plans
/// are concessions nobody verifies, so one IP desk user may not put a stay on them, even on the plan their kind of payer
/// resolves to. Within one kind, a new payer still brings its own plan at once (its cover verified by a second person).
/// </summary>
public sealed class StayPayerKindTests
{
    private static readonly Guid General = Guid.Parse("0f000000-0000-0000-0000-000000000001");
    private static readonly Guid StaffPlan = Guid.Parse("0f000000-0000-0000-0000-000000000002");
    private static readonly Guid StarPlan = Guid.Parse("0f000000-0000-0000-0000-000000000003");
    private static readonly Guid CarePlan = Guid.Parse("0f000000-0000-0000-0000-000000000004");
    private static readonly Guid Star = Guid.Parse("0f100000-0000-0000-0000-000000000001");
    private static readonly Guid Care = Guid.Parse("0f100000-0000-0000-0000-000000000002");

    private static readonly StayPayerTerms SelfPay = new(PayerType.Self, null, null, General);

    [Theory]
    [InlineData(PayerType.Staff)]
    [InlineData(PayerType.Charity)]
    public void A_stay_put_on_staff_or_charity_waits_even_on_the_plan_its_kind_resolves_to(PayerType kind)
    {
        // The staff (or charity) plan is the one its kind of payer resolves to: before, that alone made the change at once.
        StayPlanApprovals.AtOnce(SelfPay, new StayPayerTerms(kind, null, null, StaffPlan), StaffPlan).ShouldBeFalse();

        // Its kind resolving to the hospital's general plan changes nothing: the payer still changes kind.
        StayPlanApprovals.AtOnce(SelfPay, new StayPayerTerms(kind, null, null, General), General).ShouldBeFalse();
    }

    [Fact]
    public void Every_change_of_kind_waits_and_back_to_self_pay_too()
    {
        var staff = new StayPayerTerms(PayerType.Staff, null, null, StaffPlan);
        StayPlanApprovals.AtOnce(staff, SelfPay, General).ShouldBeFalse("off the staff plan to self-pay is another kind of payer");

        var insured = new StayPayerTerms(PayerType.Insurance, Star, null, StarPlan);
        StayPlanApprovals.AtOnce(insured, SelfPay, General).ShouldBeFalse("insurer to self-pay");
        StayPlanApprovals.AtOnce(insured, new StayPayerTerms(PayerType.Corporate, Care, null, CarePlan), CarePlan).ShouldBeFalse("insurer to company");
    }

    [Fact]
    public void Within_one_kind_a_new_payer_brings_its_own_plan_at_once()
    {
        var star = new StayPayerTerms(PayerType.Insurance, Star, null, StarPlan);
        StayPlanApprovals.AtOnce(star, new StayPayerTerms(PayerType.Insurance, Care, null, CarePlan), CarePlan).ShouldBeTrue();
        StayPlanApprovals.AtOnce(star, new StayPayerTerms(PayerType.Insurance, Care, null, StarPlan), CarePlan).ShouldBeFalse("keeping the old payer's plan waits");
        StayPlanApprovals.AtOnce(SelfPay, SelfPay with { TariffPlanId = StaffPlan }, General).ShouldBeFalse("the staff plan for a self-paying stay waits");
    }
}
