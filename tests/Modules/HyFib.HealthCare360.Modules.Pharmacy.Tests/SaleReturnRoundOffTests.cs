using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>
/// Returns of an invoice rounded to the rupee (review finding PH-1). The invoice's total is rounded and its lines are not,
/// so the lines of about half of all invoices come to a few paise more than the patient paid, and of the rest to less. Each
/// line comes back at its own share, so its credit note reverses exactly the GST the line was charged; the difference is the
/// return's round-off. A return of everything still out gives back what is left of the invoice, and no return gives back
/// more than is left: the return is planned, approved and made for the same amount, and never fails for want of paise.
/// </summary>
public sealed class SaleReturnRoundOffTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 5, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 2);
    private static readonly Guid Seller = Guid.CreateVersion7();

    private static PharmacySale Sale(IReadOnlyList<decimal> mrps, Func<decimal, SalePayment[]> payments, decimal gstRate = 12m, decimal discountPercent = 0m)
    {
        var sale = new PharmacySale { InvoiceNumber = "NHPH260000777", SoldAt = Now, PatientId = Guid.CreateVersion7(), SoldByUserId = Seller };
        foreach (var mrp in mrps)
        {
            var item = new PharmacySaleItem { ItemName = $"Medicine at {mrp}", BatchNumber = "RB1", UnitMrp = mrp, Quantity = 1, GstRate = gstRate };
            item.Price(discountPercent);
            sale.Items.Add(item);
        }

        var net = SalePricing.Total(sale.Items.Select(i => new SaleLinePrice(i.GrossAmount, i.DiscountAmount, i.TaxableAmount, i.CgstAmount, i.SgstAmount, i.NetAmount))).Net;
        sale.Complete(payments(net), creditAllowed: true, Now, Seller).IsSuccess.ShouldBeTrue();
        return sale;
    }

    private static SalePayment[] Cash(decimal amount) => [new SalePayment(PaymentMode.Cash, amount, null)];

    private static SalePayment[] OnAccount(decimal amount) => [new SalePayment(PaymentMode.Credit, amount, null)];

    /// <summary>Makes the return as the pharmacy does: each line for its own share, then the invoice for the whole.</summary>
    private static Result<(decimal AdjustedAgainstDue, IReadOnlyList<RefundPart> PaidBack)> Make(PharmacySale sale, SaleReturnPlan plan)
    {
        foreach (var line in plan.Lines)
        {
            line.Item.Return(line.Quantity, line.Refund).IsSuccess.ShouldBeTrue();
        }

        return sale.ApplyReturn(plan.Refund, Now.AddHours(1), Guid.CreateVersion7());
    }

    /// <summary>The GST the credit note of the plan reverses, line by line, as the e-invoice and the day book carve it.</summary>
    private static (decimal Taxable, decimal Cgst, decimal Sgst)[] CreditNote(SaleReturnPlan plan) =>
        [.. plan.Lines.Select(l => GstCalculator.FromInclusive(l.Refund, l.Item.GstRate)).Select(t => (t.Taxable, t.Cgst, t.Sgst))];

    private static (decimal Taxable, decimal Cgst, decimal Sgst)[] Charged(PharmacySale sale) =>
        [.. sale.Items.Select(i => (i.TaxableAmount, i.CgstAmount, i.SgstAmount))];

    [Fact]
    public void A_full_return_of_an_invoice_rounded_down_gives_back_what_was_paid_and_reverses_the_gst_charged()
    {
        // The line comes to ₹37.02, the invoice to ₹37.00, paid in cash.
        var sale = Sale([37.02m], Cash);
        (sale.NetAmount, sale.RoundOff, sale.PaidAmount).ShouldBe((37.00m, -0.02m, 37.00m));
        var cash = sale.Payments.Single();

        var plan = sale.PlanReturn([new ReturnInput(sale.Items[0].Id, 1, true)], Today).Value;

        plan.ShouldSatisfyAllConditions(
            p => p.Refund.ShouldBe(37.00m, "what the patient paid, not the line's ₹37.02"),
            p => p.Lines.Single().Refund.ShouldBe(37.02m, "the line at its own share"),
            p => p.RoundOff.ShouldBe(-0.02m, "the invoice's round-off, back with the last of it"),
            p => p.PaidBack.ShouldBe([new RefundPart(cash.Id, PaymentMode.Cash, 37.00m, null)]));
        CreditNote(plan).ShouldBe(Charged(sale), "the credit note reverses the GST the invoice charged, no more");
        var made = Make(sale, plan);
        made.IsSuccess.ShouldBeTrue(made.Error?.Message);
        made.Value.PaidBack.Sum(p => p.Amount).ShouldBe(37.00m);
        (sale.ReturnedAmount, sale.RefundedAmount, sale.ReturnableAmount, sale.Status).ShouldBe((37.00m, 37.00m, 0m, SaleStatus.Paid));
        sale.Items[0].RefundedAmount.ShouldBe(37.02m, "a line fully returned nets to nothing");
    }

    [Fact]
    public void A_full_return_of_an_invoice_rounded_up_gives_back_all_that_was_paid_and_reverses_the_gst_charged()
    {
        // The reviewer's case: a ₹99.50 line on a ₹100.00 invoice (rounded up at the 50-paise boundary) was charged
        // ₹10.66 of GST; a credit note for ₹100.00 on the line would reverse ₹10.71.
        var sale = Sale([99.50m], Cash);
        (sale.NetAmount, sale.RoundOff).ShouldBe((100.00m, 0.50m));
        (sale.Items[0].CgstAmount + sale.Items[0].SgstAmount).ShouldBe(10.66m);

        var plan = sale.PlanReturn([new ReturnInput(sale.Items[0].Id, 1, true)], Today).Value;

        (plan.Refund, plan.RoundOff, plan.Lines.Single().Refund, plan.PaidBackAmount).ShouldBe((100.00m, 0.50m, 99.50m, 100.00m));
        CreditNote(plan).ShouldBe(Charged(sale));
        Make(sale, plan).IsSuccess.ShouldBeTrue();
        (sale.RefundedAmount, sale.ReturnableAmount).ShouldBe((100.00m, 0m));
    }

    [Fact]
    public void Returns_of_each_line_of_a_rounded_invoice_give_back_exactly_what_was_paid()
    {
        // ₹20.01 and ₹17.01 come to ₹37.02; the invoice to ₹37.00.
        var sale = Sale([20.01m, 17.01m], Cash);

        // The first line on its own: its own refund, no round-off.
        var first = sale.PlanReturn([new ReturnInput(sale.Items[0].Id, 1, true)], Today).Value;
        (first.Refund, first.RoundOff).ShouldBe((20.01m, 0m));
        Make(sale, first).IsSuccess.ShouldBeTrue();

        // The last line brings back everything still out: what is left of the invoice, ₹16.99; the line at its ₹17.01.
        var last = sale.PlanReturn([new ReturnInput(sale.Items[1].Id, 1, true)], Today).Value;
        (last.Refund, last.Lines.Single().Refund, last.RoundOff).ShouldBe((16.99m, 17.01m, -0.02m));
        Make(sale, last).IsSuccess.ShouldBeTrue();

        sale.Payments.Where(p => p.IsRefund).Sum(p => p.Amount).ShouldBe(37.00m);
        sale.Items.Select(i => i.RefundedAmount).ShouldBe([20.01m, 17.01m], "each line nets to nothing");
    }

    [Fact]
    public void A_line_worth_more_than_is_left_of_the_invoice_gives_back_only_what_is_left()
    {
        // ₹37.01 and a tablet at ₹0.01 come to ₹37.02, the invoice to ₹37.00: the first line alone is worth more than was paid.
        var sale = Sale([37.01m, 0.01m], Cash);

        var plan = sale.PlanReturn([new ReturnInput(sale.Items[0].Id, 1, true)], Today).Value;
        (plan.Refund, plan.RoundOff).ShouldBe((37.00m, -0.01m));
        Make(sale, plan).IsSuccess.ShouldBeTrue();

        // Nothing is left to give back for the tablet: it comes back for nothing, and is made at once.
        var rest = sale.PlanReturn([new ReturnInput(sale.Items[1].Id, 1, true)], Today).Value;
        (rest.Refund, rest.RoundOff, rest.PaidBack.Count, rest.NeedsApproval).ShouldBe((0m, -0.01m, 0, false));
        Make(sale, rest).IsSuccess.ShouldBeTrue();
        sale.RefundedAmount.ShouldBe(37.00m);
    }

    [Fact]
    public void A_full_return_of_a_rounded_invoice_on_account_clears_the_balance_due_and_pays_nothing_back()
    {
        var sale = Sale([37.02m], OnAccount);
        (sale.PaidAmount, sale.DueAmount).ShouldBe((0m, 37.00m));

        var plan = sale.PlanReturn([new ReturnInput(sale.Items[0].Id, 1, true)], Today).Value;

        plan.ShouldSatisfyAllConditions(
            p => p.Refund.ShouldBe(37.00m),
            p => p.AgainstDue.ShouldBe(37.00m),
            p => p.PaidBack.ShouldBeEmpty(),
            p => p.NeedsApproval.ShouldBeFalse("restocked and set wholly against the due, it is made at once"));
        var made = Make(sale, plan);
        made.IsSuccess.ShouldBeTrue(made.Error?.Message);
        (sale.DueAmount, sale.Status).ShouldBe((0m, SaleStatus.Paid));
    }

    [Fact]
    public void Partial_returns_against_the_due_and_then_in_money_land_on_what_was_paid()
    {
        // ₹50.37 and ₹49.88 come to ₹100.25, the invoice to ₹100.00: ₹60 in cash, ₹40 on account.
        var sale = Sale([50.37m, 49.88m], net => [new SalePayment(PaymentMode.Cash, 60m, null), new SalePayment(PaymentMode.Credit, net - 60m, null)]);
        (sale.PaidAmount, sale.DueAmount, sale.RoundOff).ShouldBe((60m, 40m, -0.25m));

        // The first line: its own share, ₹40.00 of it off the balance due and the rest paid back.
        var first = sale.PlanReturn([new ReturnInput(sale.Items[0].Id, 1, true)], Today).Value;
        (first.Refund, first.RoundOff, first.AgainstDue, first.PaidBackAmount).ShouldBe((50.37m, 0m, 40m, 10.37m));
        Make(sale, first).IsSuccess.ShouldBeTrue();

        // The second: what is left, ₹49.63, all of it paid back; its line at its own ₹49.88.
        var last = sale.PlanReturn([new ReturnInput(sale.Items[1].Id, 1, true)], Today).Value;
        (last.Refund, last.RoundOff, last.AgainstDue, last.PaidBackAmount).ShouldBe((49.63m, -0.25m, 0m, 49.63m));
        Make(sale, last).IsSuccess.ShouldBeTrue();

        (sale.RefundedAmount, sale.DueAmount, sale.ReturnableAmount).ShouldBe((60m, 0m, 0m));
        CreditNote(first).Concat(CreditNote(last)).ShouldBe(Charged(sale));
    }

    [Fact]
    public void A_discounted_invoice_comes_back_at_its_discounted_lines_and_reverses_their_gst()
    {
        // 10% off two lines: their nets after the discount, the invoice rounded to the rupee.
        var sale = Sale([50.40m, 24.92m], Cash, discountPercent: 10m);
        sale.RoundOff.ShouldBe(68.00m - sale.Items.Sum(i => i.NetAmount));

        var plan = sale.PlanReturn([.. sale.Items.Select(i => new ReturnInput(i.Id, 1, true))], Today).Value;

        plan.Lines.Select(l => l.Refund).ShouldBe(sale.Items.Select(i => i.NetAmount), "each line at its net after the discount");
        (plan.Refund, plan.RoundOff).ShouldBe((sale.NetAmount, sale.RoundOff));
        CreditNote(plan).ShouldBe(Charged(sale));
    }

    [Fact]
    public void A_zero_rated_line_comes_back_with_no_gst_and_the_round_off_on_its_own()
    {
        // A nil-rated line (0%) at ₹12.40 beside a 12% line at ₹25.35: ₹37.75, the invoice ₹38.00.
        var sale = new PharmacySale { InvoiceNumber = "NHPH260000778", SoldAt = Now, PatientId = Guid.CreateVersion7(), SoldByUserId = Seller };
        foreach (var (mrp, rate) in new[] { (12.40m, 0m), (25.35m, 12m) })
        {
            var item = new PharmacySaleItem { ItemName = $"Medicine at {mrp}", BatchNumber = "RB1", UnitMrp = mrp, Quantity = 1, GstRate = rate };
            item.Price(0);
            sale.Items.Add(item);
        }

        sale.Complete([new SalePayment(PaymentMode.Cash, 38.00m, null)], creditAllowed: true, Now, Seller).IsSuccess.ShouldBeTrue();
        sale.RoundOff.ShouldBe(0.25m);

        var plan = sale.PlanReturn([.. sale.Items.Select(i => new ReturnInput(i.Id, 1, true))], Today).Value;

        (plan.Refund, plan.RoundOff).ShouldBe((38.00m, 0.25m));
        CreditNote(plan).ShouldBe(Charged(sale));
        CreditNote(plan)[0].ShouldBe((12.40m, 0m, 0m), "nothing to reverse on the nil-rated line");
    }

    [Fact]
    public void The_round_off_is_what_is_left_less_the_lines_and_never_more_than_is_left()
    {
        // Everything back: whatever is left, up or down.
        SalePricing.ReturnRoundOff(lines: 99.50m, left: 100.00m, everything: true).ShouldBe(0.50m);
        SalePricing.ReturnRoundOff(lines: 37.02m, left: 37.00m, everything: true).ShouldBe(-0.02m);

        // Not everything: the lines' own shares, unless that is more than is left.
        SalePricing.ReturnRoundOff(lines: 12.50m, left: 37.00m, everything: false).ShouldBe(0m);
        SalePricing.ReturnRoundOff(lines: 37.01m, left: 37.00m, everything: false).ShouldBe(-0.01m);

        // Never less than nothing back.
        SalePricing.ReturnRoundOff(lines: 5.00m, left: -1m, everything: true).ShouldBe(-5.00m);
    }

    [Fact]
    public void The_day_book_carries_the_returns_round_off_so_their_total_is_what_was_given_back()
    {
        var sale = Sale([99.50m], Cash);
        var plan = sale.PlanReturn([new ReturnInput(sale.Items[0].Id, 1, true)], Today).Value;
        var applied = Make(sale, plan).Value;
        var saleReturn = new PharmacySaleReturn
        {
            ReturnNumber = "NHPR260000009",
            SaleId = sale.Id,
            RefundAmount = plan.Refund,
            RoundOff = plan.RoundOff,
            CashRefund = applied.PaidBack.Sum(p => p.Amount),
            Items = [new PharmacySaleReturnItem { SaleItemId = sale.Items[0].Id, RefundAmount = plan.Lines[0].Refund, Quantity = 1 }],
        };

        var day = PharmacyDayBook.Day(Today, [], [saleReturn], new Dictionary<Guid, decimal> { [sale.Items[0].Id] = 12m }, []);

        day.Returns.RoundOff.ShouldBe(0.50m);
        day.Returns.Tax.Sum(t => t.Cgst + t.Sgst).ShouldBe(10.66m);
        (day.Returns.Total, day.Returns.OnAccount).ShouldBe((100.00m, 0m));
    }
}
