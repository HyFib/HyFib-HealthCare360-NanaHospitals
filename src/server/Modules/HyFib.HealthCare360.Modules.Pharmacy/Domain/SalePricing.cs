using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Domain;

public enum PaymentMode
{
    Cash = 0,
    Card,
    Upi,

    /// <summary>Amount put on the patient's account (staff, corporate or trusted patients) — collected later.</summary>
    Credit,
}

public enum SaleStatus
{
    Paid = 0,
    PartiallyPaid,
    Credit,
    Cancelled,
}

/// <summary>One payment split at the counter (card/UPI carry the terminal or UPI reference).</summary>
/// <param name="TerminalSaleId">
/// A card or UPI payment taken on the hospital's terminal (<c>ICounterTerminal</c>): its reference, approval code and card's
/// last four digits come from the terminal, not from the counter.
/// </param>
public sealed record SalePayment(PaymentMode Mode, decimal Amount, string? Reference, Guid? TerminalSaleId = null);

public sealed record SaleLinePrice(decimal Gross, decimal Discount, decimal Taxable, decimal Cgst, decimal Sgst, decimal Net, decimal Igst = 0);

public sealed record SaleTotals(decimal Gross, decimal Discount, decimal Taxable, decimal Cgst, decimal Sgst, decimal RoundOff, decimal Net, decimal Igst = 0);

public sealed record Settlement(decimal Paid, decimal Due, SaleStatus Status);

/// <summary>
/// Retail pricing for the pharmacy counter (pure, unit-tested). Medicines sell at MRP, which already includes
/// GST, so tax is carved out of the discounted MRP value and split CGST/SGST (<see cref="Money.SplitGst"/>);
/// the invoice total is rounded to the rupee with a printed round-off.
/// </summary>
public static class SalePricing
{
    /// <summary>A line at MRP; GST in it is IGST when the goods are delivered in another state (IGST Act s.10).</summary>
    public static SaleLinePrice PriceLine(decimal unitMrp, decimal quantity, decimal gstRate, decimal discountPercent, bool interState = false)
    {
        var priced = GstCalculator.PriceInclusive(quantity, unitMrp, discountPercent, gstRate, interState);
        return new SaleLinePrice(priced.Gross, priced.Discount, priced.Tax.Taxable, priced.Tax.Cgst, priced.Tax.Sgst, priced.Net, priced.Tax.Igst);
    }

    public static SaleTotals Total(IEnumerable<SaleLinePrice> lines)
    {
        var list = lines.ToList();
        var net = list.Sum(l => l.Net);
        var (rounded, roundOff) = GstCalculator.RoundToRupee(net);
        return new SaleTotals(list.Sum(l => l.Gross), list.Sum(l => l.Discount), list.Sum(l => l.Taxable), list.Sum(l => l.Cgst), list.Sum(l => l.Sgst),
            roundOff, rounded, list.Sum(l => l.Igst));
    }

    /// <summary>
    /// Validates the payment split for a bill: every amount positive, the split adding up exactly to the bill (the
    /// counter gives change outside the system), and credit only for registered patients.
    /// </summary>
    public static Result<Settlement> Settle(decimal payable, IReadOnlyList<SalePayment> payments, bool creditAllowed)
    {
        if (payable == 0 && payments.Count == 0)
        {
            return new Settlement(0, 0, SaleStatus.Paid);
        }

        if (payments.Count == 0)
        {
            return Error.Field("payments", "Record how the bill is paid.");
        }

        if (payments.Any(p => p.Amount <= 0))
        {
            return Error.Field("payments", "Each payment must be more than zero.");
        }

        if (!creditAllowed && payments.Any(p => p.Mode == PaymentMode.Credit))
        {
            return Error.Rule("payment.credit_not_allowed", "Credit is allowed only for registered patients.");
        }

        var total = payments.Sum(p => p.Amount);
        if (total != payable)
        {
            return Error.Rule("payment.mismatch", $"Payments of Rs.{Money.FormatInr(total)} must add up to the bill amount of Rs.{Money.FormatInr(payable)}.");
        }

        var paid = payments.Where(p => p.Mode != PaymentMode.Credit).Sum(p => p.Amount);
        return new Settlement(paid, payable - paid, StatusFor(paid, payable - paid));
    }

    public static SaleStatus StatusFor(decimal paid, decimal due) =>
        due <= 0 ? SaleStatus.Paid : paid <= 0 ? SaleStatus.Credit : SaleStatus.PartiallyPaid;

    /// <summary>
    /// Refund for returning part of a line. The last return of a line refunds exactly what is left, so repeated
    /// partial returns never drift by a paisa from what the patient paid.
    /// </summary>
    public static decimal RefundFor(decimal lineNet, decimal lineQuantity, decimal alreadyReturnedQuantity, decimal alreadyRefunded, decimal returnQuantity)
    {
        if (lineQuantity <= 0 || returnQuantity <= 0)
        {
            return 0;
        }

        return alreadyReturnedQuantity + returnQuantity >= lineQuantity
            ? lineNet - alreadyRefunded
            : Money.Round(lineNet * returnQuantity / lineQuantity);
    }

    /// <summary>
    /// The refunds of a return's lines, worked out over the whole invoice. The invoice was rounded to the rupee and its lines
    /// were not (<see cref="Total"/>): the lines of an invoice rounded down come to more than it charged, of one rounded up to
    /// less. So a return of everything still out gives back <paramref name="left"/>, what is left of the invoice, its
    /// round-off with it; and no return gives back more than that. The difference is carried by the line refunded most (the
    /// next ones too when it has too little), so the lines still add up to the return.
    /// </summary>
    /// <param name="lineRefunds">Each line's own refund (<see cref="RefundFor"/>).</param>
    /// <param name="left">What is left of the invoice to give back: paid and not paid back yet, and still due.</param>
    /// <param name="everything">The return brings back every unit of the invoice still out.</param>
    public static IReadOnlyList<decimal> ReturnRefunds(IReadOnlyList<decimal> lineRefunds, decimal left, bool everything)
    {
        ArgumentNullException.ThrowIfNull(lineRefunds);
        var refunds = lineRefunds.ToArray();
        if (refunds.Length == 0)
        {
            return refunds;
        }

        var asked = refunds.Sum();
        var difference = Math.Max(everything ? left : Math.Min(asked, left), 0m) - asked;
        var mostFirst = Enumerable.Range(0, refunds.Length).OrderByDescending(i => refunds[i]).ThenBy(i => i).ToList();
        if (difference > 0)
        {
            refunds[mostFirst[0]] += difference;
        }

        foreach (var i in mostFirst)
        {
            if (difference >= 0)
            {
                break;
            }

            var taken = Math.Min(refunds[i], -difference);
            refunds[i] -= taken;
            difference += taken;
        }

        return refunds;
    }
}
