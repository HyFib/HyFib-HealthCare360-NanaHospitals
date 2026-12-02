using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// Management's approval to discharge a stay with dues covers the dues it was given for. When the stay's charges change,
/// the approval is checked against the dues the change leaves: grown past those approved, it no longer clears the discharge,
/// so it is withdrawn and the discharge waits for a new one given for the dues as they are then. Dues no higher than those
/// approved leave it, as a day's charge reversed and charged again for less does, and so does any change after the patient
/// has left, when the approval has served its purpose.
/// </summary>
public sealed class DischargeWithDuesApprovalTests
{
    private static IpAccount Admitted() => IpAccount.Open(
        new PatientAdmitted(
            Guid.CreateVersion7(), "NHIP260000456", TestData.PatientId, Guid.CreateVersion7(), TestData.FacilityId, Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), Guid.CreateVersion7(), PayerType.Self, TestData.Now),
        payerId: null,
        tariffPlanId: Guid.CreateVersion7(),
        policyId: null);

    private static IpAccount Approved(decimal dues = 10_000m)
    {
        var account = Admitted();
        account.MarkDischargeInitiated(TestData.Now);
        account.ApproveDischargeWithDues(Guid.CreateVersion7(), "Patient to pay after the claim is settled", dues, TestData.Now).IsSuccess.ShouldBeTrue();
        return account;
    }

    [Fact]
    public void Dues_grown_past_those_approved_withdraw_the_approval()
    {
        var account = Approved();
        account.DischargeApprovedDues.ShouldBe(10_000m);

        account.RecheckDischargeWithDues(duesNow: 12_500m, duesBefore: 10_000m).ShouldBeTrue();

        (account.DischargeWithDuesApproved, account.DischargeApprovedBy, account.DischargeApprovalReason, account.DischargeApprovedAt, account.DischargeApprovedDues)
            .ShouldBe((false, (Guid?)null, (string?)null, (DateTimeOffset?)null, (decimal?)null));
        DischargeClearanceRules.Evaluate(new AdmissionBillingPosition(0, 0m, true, true, 12_500m, 0m, account.DischargeWithDuesApproved))
            .Cleared.ShouldBeFalse("₹12,500 is due and no approval covers it");
        account.RecheckDischargeWithDues(13_000m, 12_500m).ShouldBeFalse("nothing left to withdraw");
    }

    /// <summary>
    /// A day's bed charge reversed and charged again for a cheaper bed, a return, or a service charged after a payment brought
    /// the dues down: what the stay owes stays within what management approved.
    /// </summary>
    [Theory]
    [InlineData(10_000, 10_400)]
    [InlineData(9_200, 10_000)]
    [InlineData(9_500, 6_000)]
    public void Dues_no_higher_than_those_approved_leave_it(int now, int before)
    {
        var account = Approved();

        account.RecheckDischargeWithDues(now, before).ShouldBeFalse();

        account.DischargeWithDuesApproved.ShouldBeTrue();
        account.DischargeApprovedDues.ShouldBe(10_000m);
    }

    /// <summary>
    /// The approval covers the dues it was given for, not those of the last check: dues grown past them by anything else are
    /// not covered, even when the change being saved lowers them.
    /// </summary>
    [Fact]
    public void Dues_are_compared_with_those_approved()
    {
        var account = Approved();

        account.RecheckDischargeWithDues(duesNow: 11_500m, duesBefore: 12_000m).ShouldBeTrue();

        account.DischargeWithDuesApproved.ShouldBeFalse();
    }

    /// <summary>An approval recorded before its amount was kept covers what the stay owed before the change.</summary>
    [Fact]
    public void An_approval_without_its_amount_covers_the_dues_before_the_change()
    {
        var account = Approved();
        account.DischargeApprovedDues = null;

        account.RecheckDischargeWithDues(9_000m, 10_000m).ShouldBeFalse();
        account.RecheckDischargeWithDues(10_000m, 10_000m).ShouldBeFalse();
        account.DischargeWithDuesApproved.ShouldBeTrue();

        account.RecheckDischargeWithDues(10_250m, 10_000m).ShouldBeTrue();
        account.DischargeWithDuesApproved.ShouldBeFalse();
    }

    /// <summary>
    /// The clearance reads the approval with the dues it was given for: it clears the stay while the stay owes no more than
    /// them, however the dues grew past them (a payment reversed, a part-paid bill cancelled: nothing a charge changed, so the
    /// approval stands), and says what it was approved for and what is owed when it does not.
    /// </summary>
    [Fact]
    public void The_clearance_takes_an_approval_for_the_dues_it_was_given_for()
    {
        static AdmissionBillingPosition Position(decimal unbilled, decimal due, decimal? approvedDues) =>
            new(unbilled > 0 ? 1 : 0, unbilled, true, false, due, 0m, DischargeWithDuesApproved: true, DischargeApprovedDues: approvedDues);

        var within = DischargeClearanceRules.Evaluate(Position(600m, 400m, 1_000m));
        (within.Cleared, within.Outstanding, within.Reason).ShouldBe((true, 1_000m, "Discharge with dues approved by management."));
        Position(600m, 400m, 1_000m).ApprovalCoversDues.ShouldBeTrue();

        var past = DischargeClearanceRules.Evaluate(Position(600m, 1_400m, 1_000m));
        (past.Cleared, past.Outstanding).ShouldBe((false, 2_000m));
        past.Reason.ShouldBe("Discharge with dues was approved for ₹1,000.00; the stay owes ₹2,000.00 now. It needs a new approval.");
        Position(600m, 1_400m, 1_000m).ApprovalCoversDues.ShouldBeFalse();

        // An approval recorded before its amount was kept covers what the stay owes, as it did.
        DischargeClearanceRules.Evaluate(Position(600m, 1_400m, null)).Cleared.ShouldBeTrue();
        Position(600m, 1_400m, null).ApprovalCoversDues.ShouldBeTrue();
    }

    [Fact]
    public void After_the_patient_left_the_approval_stands()
    {
        var account = Approved();
        account.MarkDischarged(TestData.Now.AddHours(2), "Normal");

        account.RecheckDischargeWithDues(25_000m, 10_000m).ShouldBeFalse();

        account.DischargeWithDuesApproved.ShouldBeTrue();
    }

    /// <summary>
    /// The check is asked for once a unit of work, however many of the stay's charges change in it, and only while an
    /// approval stands and the patient is admitted.
    /// </summary>
    [Fact]
    public void Changed_charges_ask_for_the_check_once_while_an_approval_stands()
    {
        var admitted = Admitted();
        admitted.ChargesChanged();
        admitted.DomainEvents.ShouldBeEmpty("no approval to check");

        var approved = Approved();
        approved.ChargesChanged();
        approved.ChargesChanged();
        approved.DomainEvents.OfType<StayChargesChanged>().ShouldHaveSingleItem().AccountId.ShouldBe(approved.Id);

        approved.ClearDomainEvents();
        approved.MarkDischarged(TestData.Now.AddHours(2), "Normal");
        approved.ChargesChanged();
        approved.DomainEvents.ShouldBeEmpty("the patient has left");
    }
}
