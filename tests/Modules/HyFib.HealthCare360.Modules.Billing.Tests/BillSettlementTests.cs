using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.SharedKernel;
using static HyFib.HealthCare360.Modules.Billing.Tests.TestData;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// A bill is settled whatever settles it (BillPaid, which accrues doctors' fees where they are earned on payment): a payment,
/// the payer's cover at finalization, or a credit note or write-off clearing what the patient still owed.
/// </summary>
public sealed class BillSettlementTests
{
    [Fact]
    public void A_write_off_of_what_is_left_after_a_part_payment_settles_the_bill()
    {
        var bill = FinalizedBill(Charge(1_000m));
        bill.ApplyPayment(900m, allowExcess: false).IsSuccess.ShouldBeTrue();
        bill.DomainEvents.OfType<BillPaid>().ShouldBeEmpty();

        // A write-off is a credit of the bill (CreditNoteKind.WriteOff applies it the same way).
        bill.ApplyCredit(100m).IsSuccess.ShouldBeTrue();

        bill.Status.ShouldBe(BillStatus.Paid);
        bill.DomainEvents.OfType<BillPaid>().ShouldHaveSingleItem().BillId.ShouldBe(bill.Id);
    }

    [Fact]
    public void A_bill_owing_again_after_a_debit_note_is_settled_again_by_a_credit()
    {
        var bill = FinalizedBill(Charge(1_000m));
        bill.ApplyPayment(1_000m, allowExcess: false).IsSuccess.ShouldBeTrue();
        bill.ApplyDebit(200m, toPayer: false).IsSuccess.ShouldBeTrue();
        bill.Status.ShouldBe(BillStatus.PartiallyPaid);

        bill.ApplyCredit(200m).IsSuccess.ShouldBeTrue();

        bill.Status.ShouldBe(BillStatus.Paid);
        bill.DomainEvents.OfType<BillPaid>().Count().ShouldBe(2);
    }

    [Fact]
    public void A_credit_that_leaves_something_owing_does_not_settle_the_bill()
    {
        var bill = FinalizedBill(Charge(1_000m));

        bill.ApplyCredit(400m).IsSuccess.ShouldBeTrue();

        bill.Status.ShouldBe(BillStatus.Finalized);
        bill.DomainEvents.OfType<BillPaid>().ShouldBeEmpty();
    }

    [Fact]
    public void A_bill_born_settled_is_announced_finalized_then_paid()
    {
        var terms = new BillPayerTerms(PayerType.Corporate, Guid.CreateVersion7(), null, null, null, 0m, null);
        var bill = DraftBill(terms, Charge(2_500m));

        bill.Finalize("NHOB260000044", null, Now).IsSuccess.ShouldBeTrue();

        bill.DomainEvents.Where(e => e is BillFinalized or BillPaid).Select(e => e.GetType()).ShouldBe([typeof(BillFinalized), typeof(BillPaid)]);
    }
}
