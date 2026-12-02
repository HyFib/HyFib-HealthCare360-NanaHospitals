using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// A refund goes back the way its money came in: cash only for cash paid, a card, UPI, wallet or gateway reversal only for
/// money paid that way, and a bank transfer or cheque to the patient for any of it. Write-offs are numbered apart from the
/// credit notes GSTR-1 reports.
/// </summary>
public sealed class RefundPayoutTests
{
    [Fact]
    public void Cash_is_not_paid_back_for_a_card_payment()
    {
        var refund = Refund(RefundPurpose.Bill, 1_000m);
        var cameIn = new Dictionary<PaymentMode, decimal> { [PaymentMode.Card] = 800m, [PaymentMode.Upi] = 200m };

        var refused = RefundPayouts.Refusal(refund, PaymentMode.Cash, cameIn).ShouldNotBeNull();

        refused.Code.ShouldBe("billing.refund_mode");
        refused.Message.ShouldBe("Nothing paid for this bill came in cash, so the ₹1,000.00 refund cannot go back that way. "
                                 + "Pay it back the way it came in: by card (₹800.00), by UPI (₹200.00); or into the patient's bank account, by bank transfer or cheque.");
    }

    [Fact]
    public void A_reversal_returns_no_more_than_came_in_that_way()
    {
        var refund = Refund(RefundPurpose.Deposit, 900m);
        var cameIn = new Dictionary<PaymentMode, decimal> { [PaymentMode.Card] = 800m, [PaymentMode.Cash] = 5_000m };

        RefundPayouts.Refusal(refund, PaymentMode.Card, cameIn).ShouldNotBeNull().Message
            .ShouldStartWith("Only ₹800.00 paid for this admission came by card, so the ₹900.00 refund cannot go back that way.");
        RefundPayouts.Refusal(refund, PaymentMode.Cash, cameIn).ShouldBeNull();
    }

    [Fact]
    public void A_bank_transfer_or_cheque_to_the_patient_returns_any_of_it()
    {
        var refund = Refund(RefundPurpose.Advance, 600m);
        var cameIn = new Dictionary<PaymentMode, decimal> { [PaymentMode.PaymentGateway] = 600m };

        RefundPayouts.Refusal(refund, PaymentMode.NetBanking, cameIn).ShouldBeNull();
        RefundPayouts.Refusal(refund, PaymentMode.Cheque, new Dictionary<PaymentMode, decimal>()).ShouldBeNull();
        RefundPayouts.Refusal(refund, PaymentMode.PaymentGateway, cameIn).ShouldBeNull();
        RefundPayouts.Refusal(refund, PaymentMode.Upi, cameIn).ShouldNotBeNull().Message
            .ShouldBe("Nothing paid for this advance came by UPI, so the ₹600.00 refund cannot go back that way. "
                      + "Pay it back the way it came in: online, through the payment gateway (₹600.00); or into the patient's bank account, by bank transfer or cheque.");
    }

    [Fact]
    public void A_write_off_is_numbered_apart_from_the_credit_notes_gstr1_reports()
    {
        var writeOff = BillingNumberSeries.WriteOff;

        writeOff.Key.ShouldNotBe(BillingNumberSeries.CreditNote.Key);
        writeOff.DefaultFormat.ShouldNotBe(BillingNumberSeries.CreditNote.DefaultFormat);
        writeOff.GstDocument.ShouldBeFalse();
        BillingNumberSeries.All.ShouldContain(writeOff);
    }

    private static Refund Refund(RefundPurpose purpose, decimal amount) =>
        Domain.Refund.Request(TestData.FacilityId, "NHRF2600001", purpose, TestData.PatientId, null, null, amount, "Paid twice", null, null, TestData.Now);
}
