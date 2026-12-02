namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>
/// Returns of an invoice rounded to the rupee (review finding PH-1). The invoice's total is rounded and its lines are not,
/// so the lines of about half of all invoices come to a few paise more than the patient paid. A return of everything still
/// out gives back what is left of the invoice, its round-off with it, and no return gives back more than is left: the
/// return is planned, approved and made for the same amount, and never fails at the approval for want of paise.
/// </summary>
public sealed class SaleReturnRoundOffTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 5, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 2);
    private static readonly Guid Seller = Guid.CreateVersion7();

    private static PharmacySale Sale(IReadOnlyList<decimal> mrps, Func<decimal, SalePayment[]> payments)
    {
        var sale = new PharmacySale { InvoiceNumber = "NHPH260000777", SoldAt = Now, PatientId = Guid.CreateVersion7(), SoldByUserId = Seller };
        foreach (var mrp in mrps)
        {
            var item = new PharmacySaleItem { ItemName = $"Medicine at {mrp}", BatchNumber = "RB1", UnitMrp = mrp, Quantity = 1, GstRate = 12 };
            item.Price(0);
            sale.Items.Add(item);
        }

        var net = SalePricing.Total(sale.Items.Select(i => new SaleLinePrice(i.GrossAmount, i.DiscountAmount, i.TaxableAmount, i.CgstAmount, i.SgstAmount, i.NetAmount))).Net;
        sale.Complete(payments(net), creditAllowed: true, Now, Seller).IsSuccess.ShouldBeTrue();
        return sale;
    }

    private static SalePayment[] Cash(decimal amount) => [new SalePayment(PaymentMode.Cash, amount, null)];

    private static SalePayment[] OnAccount(decimal amount) => [new SalePayment(PaymentMode.Credit, amount, null)];

    /// <summary>Makes the return as the pharmacy does: each line for the refund planned for it, then the invoice for the whole.</summary>
    private static Result<(decimal AdjustedAgainstDue, IReadOnlyList<RefundPart> PaidBack)> Make(PharmacySale sale, SaleReturnPlan plan)
    {
        foreach (var line in plan.Lines)
        {
            line.Item.Return(line.Quantity, line.Refund).IsSuccess.ShouldBeTrue();
        }

        return sale.ApplyReturn(plan.Refund, Now.AddHours(1), Guid.CreateVersion7());
    }

    [Fact]
    public void A_full_return_of_an_invoice_rounded_down_gives_back_what_was_paid_and_is_made()
    {
        // The line comes to ₹37.02, the invoice to ₹37.00, paid in cash.
        var sale = Sale([37.02m], Cash);
        (sale.NetAmount, sale.RoundOff, sale.PaidAmount).ShouldBe((37.00m, -0.02m, 37.00m));
        var cash = sale.Payments.Single();

        var plan = sale.PlanReturn([new ReturnInput(sale.Items[0].Id, 1, true)], Today).Value;

        plan.ShouldSatisfyAllConditions(
            p => p.Refund.ShouldBe(37.00m, "what the patient paid, not the line's ₹37.02"),
            p => p.Lines.Single().Refund.ShouldBe(37.00m, "the lines add up to the return"),
            p => p.PaidBack.ShouldBe([new RefundPart(cash.Id, PaymentMode.Cash, 37.00m, null)]));
        var made = Make(sale, plan);
        made.IsSuccess.ShouldBeTrue(made.Error?.Message);
        made.Value.PaidBack.Sum(p => p.Amount).ShouldBe(37.00m);
        (sale.ReturnedAmount, sale.RefundedAmount, sale.ReturnableAmount, sale.Status).ShouldBe((37.00m, 37.00m, 0m, SaleStatus.Paid));
    }

    [Fact]
    public void A_full_return_of_an_invoice_rounded_up_gives_back_all_that_was_paid()
    {
        // The line comes to ₹36.98 and the invoice to ₹37.00: the patient paid the round-off, and has it back.
        var sale = Sale([36.98m], Cash);
        sale.RoundOff.ShouldBe(0.02m);

        var plan = sale.PlanReturn([new ReturnInput(sale.Items[0].Id, 1, true)], Today).Value;

        (plan.Refund, plan.PaidBackAmount).ShouldBe((37.00m, 37.00m));
        Make(sale, plan).IsSuccess.ShouldBeTrue();
        (sale.RefundedAmount, sale.ReturnableAmount).ShouldBe((37.00m, 0m));
    }

    [Fact]
    public void Returns_of_each_line_of_a_rounded_invoice_give_back_exactly_what_was_paid()
    {
        // ₹20.01 and ₹17.01 come to ₹37.02; the invoice to ₹37.00.
        var sale = Sale([20.01m, 17.01m], Cash);

        // The first line on its own: its own refund, as before.
        var first = sale.PlanReturn([new ReturnInput(sale.Items[0].Id, 1, true)], Today).Value;
        first.Refund.ShouldBe(20.01m);
        Make(sale, first).IsSuccess.ShouldBeTrue();

        // The last line brings back everything still out: what is left of the invoice, ₹16.99, not the line's ₹17.01.
        var last = sale.PlanReturn([new ReturnInput(sale.Items[1].Id, 1, true)], Today).Value;
        (last.Refund, last.Lines.Single().Refund).ShouldBe((16.99m, 16.99m));
        Make(sale, last).IsSuccess.ShouldBeTrue();

        sale.Payments.Where(p => p.IsRefund).Sum(p => p.Amount).ShouldBe(37.00m);
        sale.Items[1].RefundedAmount.ShouldBe(16.99m, "the line records what it gave back");
    }

    [Fact]
    public void A_line_worth_more_than_is_left_of_the_invoice_gives_back_only_what_is_left()
    {
        // ₹37.01 and a tablet at ₹0.01 come to ₹37.02, the invoice to ₹37.00: the first line alone is worth more than was paid.
        var sale = Sale([37.01m, 0.01m], Cash);

        var plan = sale.PlanReturn([new ReturnInput(sale.Items[0].Id, 1, true)], Today).Value;
        plan.Refund.ShouldBe(37.00m);
        Make(sale, plan).IsSuccess.ShouldBeTrue();

        // Nothing is left to give back for the tablet: it comes back for nothing, and is made at once.
        var rest = sale.PlanReturn([new ReturnInput(sale.Items[1].Id, 1, true)], Today).Value;
        (rest.Refund, rest.PaidBack.Count, rest.NeedsApproval).ShouldBe((0m, 0, false));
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
    public void The_round_off_is_carried_by_the_line_refunded_most_and_the_lines_add_up_to_the_return()
    {
        // Everything back, the invoice rounded up: the line refunded most carries the paise.
        SalePricing.ReturnRefunds([10.00m, 26.98m], left: 37.00m, everything: true).ShouldBe([10.00m, 27.00m]);

        // Rounded down: taken from the line refunded most.
        SalePricing.ReturnRefunds([20.01m, 17.01m], left: 37.00m, everything: true).ShouldBe([19.99m, 17.01m]);

        // More than is left, not everything back: taken from the most, then the next, never below nothing.
        SalePricing.ReturnRefunds([0.30m, 0.20m], left: 0.40m, everything: false).ShouldBe([0.20m, 0.20m]);
        SalePricing.ReturnRefunds([0.30m, 0.20m], left: 0.10m, everything: false).ShouldBe([0.00m, 0.10m]);

        // Within what is left, a return that leaves something out keeps each line's own refund.
        SalePricing.ReturnRefunds([12.50m], left: 37.00m, everything: false).ShouldBe([12.50m]);

        // A return can never give back less than nothing, whatever is left.
        SalePricing.ReturnRefunds([5.00m], left: -1m, everything: true).ShouldBe([0m]);
    }
}
