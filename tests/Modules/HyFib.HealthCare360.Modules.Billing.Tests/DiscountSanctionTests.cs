using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.SharedKernel;
using static HyFib.HealthCare360.Modules.Billing.Tests.TestData;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// A discount an approver sanctioned holds for the bill as it was approved: once a service is added or removed, the package
/// cover of a service changes, or the payer or package changes, the rupees sanctioned no longer cover the discount, which
/// then needs approving again. Re-applying the discounts on the bill as approved keeps the sanction.
/// </summary>
public sealed class DiscountSanctionTests
{
    private static readonly Guid Approver = Guid.CreateVersion7();

    [Fact]
    public void A_service_added_after_the_approval_lapses_it()
    {
        var bill = Sanctioned(out _);

        bill.AddCharge(Charge(300m), isPayerPayable: true, null).IsSuccess.ShouldBeTrue();

        (bill.ApprovedDiscountAmount, bill.DiscountApprovedBy).ShouldBe((0m, null));
    }

    [Fact]
    public void A_service_removed_after_the_approval_lapses_it()
    {
        var bill = Sanctioned(out var cheaper);

        bill.RemoveLine(cheaper.Id).IsSuccess.ShouldBeTrue();

        // Otherwise the ₹500 sanctioned on ₹1,500 of services could be given on what is left: half of it, not a third.
        (bill.ApprovedDiscountAmount, bill.DiscountApprovedBy).ShouldBe((0m, null));
    }

    [Fact]
    public void A_change_of_payer_or_package_or_of_a_services_package_cover_lapses_it()
    {
        var payer = Sanctioned(out _);
        payer.ApplyPayerTerms(new BillPayerTerms(PayerType.Corporate, Guid.CreateVersion7(), null, null, null, 0m, null)).IsSuccess.ShouldBeTrue();
        payer.ApprovedDiscountAmount.ShouldBe(0m);

        var package = Sanctioned(out _);
        package.UsePackage(Guid.CreateVersion7()).IsSuccess.ShouldBeTrue();
        package.ApprovedDiscountAmount.ShouldBe(0m);

        var cover = Sanctioned(out var line);
        cover.ApplyPackageCoverage(new Dictionary<Guid, decimal> { [line.Id] = 100m });
        cover.ApprovedDiscountAmount.ShouldBe(0m);
    }

    [Fact]
    public void The_bill_as_approved_keeps_it()
    {
        var bill = Sanctioned(out _);

        // The same payer, no package cover, the discount re-applied: still the bill that was approved.
        bill.ApplyPayerTerms(bill.GetPayerTerms()).IsSuccess.ShouldBeTrue();
        bill.ApplyPackageCoverage(new Dictionary<Guid, decimal>());
        bill.SetUserDiscounts(null, 500m, new Dictionary<Guid, decimal>(), "Staff relative").IsSuccess.ShouldBeTrue();
        bill.Recalculate();

        (bill.ApprovedDiscountAmount, bill.DiscountApprovedBy).ShouldBe((500m, Approver));
    }

    /// <summary>A draft of ₹1,500 of services with a ₹500 discount an approver sanctioned; <paramref name="cheaper"/> is its ₹500 line.</summary>
    private static Bill Sanctioned(out BillLine cheaper)
    {
        var bill = DraftBill(null, Charge(1_000m), Charge(500m));
        bill.SetUserDiscounts(null, 500m, new Dictionary<Guid, decimal>(), "Staff relative").IsSuccess.ShouldBeTrue();
        bill.Recalculate();
        bill.RecordDiscountApproval(Approver, 500m);
        cheaper = bill.Lines.Single(l => l.GrossAmount == 500m);
        return bill;
    }
}
