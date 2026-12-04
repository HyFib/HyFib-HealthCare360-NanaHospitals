namespace HyFib.HealthCare360.Modules.SupplyChain.Tests;

/// <summary>
/// Maker-checker on a purchase order (SC-3, T3): the makers are whoever raised it, changed its draft or submitted it, and
/// none of them approves it. The hospital administrator holds both purchase.manage and purchase.approve, so before, an
/// administrator could rewrite a store keeper's draft (vendor, rates, quantities) and approve it, the order checked only
/// against who raised it.
/// </summary>
public sealed class PurchaseOrderMakerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid StoreKeeper = Guid.CreateVersion7();
    private static readonly Guid Administrator = Guid.CreateVersion7();
    private static readonly Guid SecondApprover = Guid.CreateVersion7();

    private static PurchaseOrder Draft()
    {
        var order = new PurchaseOrder { Number = "NHPO26000101", CreatedBy = StoreKeeper };
        order.Lines.Add(new PurchaseOrderLine { ItemName = "Ceftriaxone 1 g", PurchaseUnit = "VIAL", Quantity = 50, Rate = 42m, GstRate = 12 });
        order.Recalculate();
        return order;
    }

    [Fact]
    public void Whoever_changed_the_draft_cannot_approve_it_though_another_submitted_it()
    {
        var order = Draft();
        order.RecordEdit(Administrator);
        order.Submit(StoreKeeper, Now).IsSuccess.ShouldBeTrue();

        var refused = order.Approve(Administrator, Now);

        refused.Error!.Code.ShouldBe("po.approve_own");
        refused.Error.Message.ShouldBe("You changed this purchase order, so someone else must approve it.");
        order.Status.ShouldBe(PurchaseOrderStatus.Submitted);
        order.Approve(SecondApprover, Now).IsSuccess.ShouldBeTrue();
        order.ApprovedByUserId.ShouldBe(SecondApprover);
    }

    [Fact]
    public void Whoever_submitted_the_order_cannot_approve_it()
    {
        var order = Draft();
        order.Submit(Administrator, Now).IsSuccess.ShouldBeTrue();

        order.Approve(Administrator, Now).Error!.Message.ShouldBe("You submitted this purchase order, so someone else must approve it.");
        order.SubmittedByUserIds.ShouldBe([Administrator]);
    }

    [Fact]
    public void Whoever_submitted_the_order_before_it_was_sent_back_stays_a_maker_after_another_resubmits_it()
    {
        var order = Draft();
        order.Submit(Administrator, Now).IsSuccess.ShouldBeTrue();
        order.ReturnToDraft("Add the free quantity the vendor offered").IsSuccess.ShouldBeTrue();

        order.Submit(StoreKeeper, Now).IsSuccess.ShouldBeTrue();

        order.SubmittedByUserIds.ShouldBe([Administrator, StoreKeeper]);
        order.Approve(Administrator, Now).Error!.Message.ShouldBe("You submitted this purchase order, so someone else must approve it.");
        order.Approve(SecondApprover, Now).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Whoever_raised_the_order_still_cannot_approve_it()
    {
        var order = Draft();
        order.Submit(Administrator, Now).IsSuccess.ShouldBeTrue();

        order.Approve(StoreKeeper, Now).Error!.Message.ShouldBe("You raised this purchase order, so someone else must approve it.");
    }

    [Fact]
    public void An_edit_after_the_order_was_sent_back_makes_a_maker_of_the_approver_who_sent_it_back()
    {
        var order = Draft();
        order.Submit(StoreKeeper, Now).IsSuccess.ShouldBeTrue();
        order.ReturnToDraft("Rate is above the rate contract").IsSuccess.ShouldBeTrue();
        order.MakerPart(Administrator).ShouldBeNull("sending an order back for correction changes nothing on it");

        order.RecordEdit(Administrator);
        order.Submit(StoreKeeper, Now).IsSuccess.ShouldBeTrue();

        order.Approve(Administrator, Now).Error!.Code.ShouldBe("po.approve_own");
    }

    [Fact]
    public void Each_maker_is_kept_once_and_a_later_maker_does_not_take_an_earlier_one_off()
    {
        var order = Draft();
        order.RecordEdit(Administrator);
        order.RecordEdit(SecondApprover);
        order.RecordEdit(Administrator);
        order.RecordEdit(null);

        order.EditedByUserIds.ShouldBe([Administrator, SecondApprover]);
        order.MakerPart(Administrator).ShouldBe("changed");
        order.MakerPart(SecondApprover).ShouldBe("changed");
        order.MakerPart(Guid.CreateVersion7()).ShouldBeNull();
        order.MakerPart(null).ShouldBeNull();
    }
}
