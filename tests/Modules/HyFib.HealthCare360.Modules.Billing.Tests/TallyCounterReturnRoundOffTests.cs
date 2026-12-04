using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Integrations;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// A pharmacy return's round-off in its own Credit Note (pharmacy review finding PH-1). Each line comes back at its own
/// share, so the return's GST is what the lines were charged; the invoice's rounding to the rupee comes back as the
/// return's round-off, reversed on the round-off ledger, and nothing of it is left against the customer's account.
/// </summary>
public sealed class TallyCounterReturnRoundOffTests
{
    private static readonly DateOnly Day = new(2026, 12, 2);
    private static readonly DateTimeOffset Noon = new(2026, 12, 2, 6, 30, 0, TimeSpan.Zero);

    private static AccountingVoucher CreditNote(CounterReturn credit)
    {
        var day = new TallyDayBook(Day, [], [], [], [], [], [], []) with
        {
            FacilityCode = "NH",
            CounterInvoices = [new CounterInvoicesDay(TallyCounters.Pharmacy, Day, [], [credit], [])],
        };
        return TallyVoucherBuilder.Build(day, new TallyLedgerMap()).Single(v => v.Number == credit.Number);
    }

    private static decimal Signed(AccountingVoucher voucher, string ledger) =>
        voucher.Entries.Where(e => e.LedgerName == ledger).Sum(e => e.IsDebit ? e.Amount : -e.Amount);

    private static void ShouldBalance(AccountingVoucher voucher) =>
        voucher.Entries.Where(e => e.IsDebit).Sum(e => e.Amount).ShouldBe(voucher.Entries.Where(e => !e.IsDebit).Sum(e => e.Amount));

    [Fact]
    public void A_full_return_of_an_invoice_rounded_down_reverses_its_round_off_and_leaves_nothing_against_the_customer()
    {
        // The lines came to ₹10.40 (₹9.29 and 12% GST), the invoice to ₹10.00, paid in cash; all of it back.
        var credit = new CounterReturn("NHPR260000101", Noon, "NHPH260000101", null, "Walk-in", null,
            [new CounterTaxLine(12m, 9.29m, 0.56m, 0.55m)], [new CounterPayment(CounterPaymentMode.Cash, 10.00m)], RoundOff: -0.40m);
        (credit.Total, credit.AgainstDue).ShouldBe((10.00m, 0m));

        var voucher = CreditNote(credit);

        ShouldBalance(voucher);
        Signed(voucher, "Round Off").ShouldBe(-0.40m, "the invoice's −₹0.40 round-off, turned round");
        Signed(voucher, "Pharmacy Receivables").ShouldBe(0m);
        Signed(voucher, "Cash").ShouldBe(-10.00m);
        Signed(voucher, "Pharmacy Sales @ 12%").ShouldBe(9.29m);
    }

    [Fact]
    public void A_full_return_of_an_invoice_rounded_up_reverses_its_round_off_and_leaves_nothing_against_the_customer()
    {
        // The lines came to ₹9.60 (₹8.57 and 12% GST), the invoice to ₹10.00, paid in cash; all of it back.
        var credit = new CounterReturn("NHPR260000102", Noon, "NHPH260000102", null, "Walk-in", null,
            [new CounterTaxLine(12m, 8.57m, 0.52m, 0.51m)], [new CounterPayment(CounterPaymentMode.Cash, 10.00m)], RoundOff: 0.40m);
        (credit.Total, credit.AgainstDue).ShouldBe((10.00m, 0m));

        var voucher = CreditNote(credit);

        ShouldBalance(voucher);
        Signed(voucher, "Round Off").ShouldBe(0.40m, "the invoice's +₹0.40 round-off, turned round");
        Signed(voucher, "Pharmacy Receivables").ShouldBe(0m);
        Signed(voucher, "Cash").ShouldBe(-10.00m);
    }
}
