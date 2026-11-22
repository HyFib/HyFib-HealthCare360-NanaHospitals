namespace HyFib.HealthCare360.Modules.SupplyChain.Domain;

/// <summary>
/// A goods receipt's price against the purchase order's, as what each unit received costs once the line's discount and any
/// free quantity are taken off (the net unit cost): invoiced above the ordered one, beyond the facility's tolerance, it is
/// entered only when a second person accepts it. A lower cost is always accepted, so a higher rate hidden by a larger
/// discount passes and a lower rate with the discount dropped does not.
/// </summary>
public static class OrderRate
{
    /// <summary>
    /// A receipt line judged against its order line: the costs compared, the free quantity taken beyond what the order still
    /// promised, what the line comes to above the order, and whether a second person must accept it (<see cref="Needed"/>).
    /// </summary>
    public sealed record Judgement(decimal OrderNetCost, decimal NetCost, decimal FreeBeyondOrder, decimal Excess, bool Needed, string Why);

    public const string ErrorCode = "grn.rate_above_order";

    /// <summary>
    /// What one unit received costs: the rate less the line's discount percent, spread over the quantity and the free
    /// (scheme) quantity that came with it, to four places. A smaller free quantity than the order promised raises it.
    /// </summary>
    public static decimal NetUnitCost(decimal rate, decimal discountPercent, decimal quantity, decimal freeQuantity)
    {
        var units = quantity + freeQuantity;
        var paid = rate * (1 - Math.Clamp(discountPercent, 0m, 100m) / 100m) * quantity;
        return units <= 0m ? 0m : Math.Round(paid / units, 4, MidpointRounding.AwayFromZero);
    }

    /// <summary>The highest cost received without approval: the ordered cost plus the tolerance, to four places.</summary>
    public static decimal Highest(decimal orderCost, decimal tolerancePercent) =>
        Math.Round(orderCost * (1 + Math.Max(tolerancePercent, 0) / 100m), 4, MidpointRounding.AwayFromZero);

    public static bool Exceeds(decimal cost, decimal orderCost, decimal tolerancePercent) =>
        Math.Round(cost, 4, MidpointRounding.AwayFromZero) > Highest(orderCost, tolerancePercent);

    /// <summary>
    /// Judges one receipt line against its order line. The rate and discount are compared on every receipt. The free quantity is
    /// credited only up to what the order line still promises (its free quantity less what has been received free), and a
    /// shortfall in it is judged when this receipt completes the line's billed quantity, on the line's cumulative receipts (a
    /// part-delivery is never refused for free goods still to come) and is a variance on its own, whatever this receipt's rate.
    /// The received quantities are everything already received or entered against the line. Free goods beyond what the order promises need the same
    /// approval: they are never taken into stock silently.
    /// </summary>
    public static Judgement Judge(
        decimal orderRate, decimal orderDiscountPercent, decimal orderQuantity, decimal orderFreeQuantity,
        decimal receivedQuantity, decimal receivedFreeQuantity,
        decimal rate, decimal discountPercent, decimal quantity, decimal freeQuantity, decimal tolerancePercent)
    {
        var billed = rate * (1 - Math.Clamp(discountPercent, 0m, 100m) / 100m);
        var orderBilled = orderRate * (1 - Math.Clamp(orderDiscountPercent, 0m, 100m) / 100m);
        var promised = Math.Max(orderFreeQuantity - receivedFreeQuantity, 0m);
        var beyond = Math.Max(freeQuantity - promised, 0m);
        var completes = quantity > 0m && receivedQuantity + quantity >= orderQuantity;
        var credited = Math.Min(receivedFreeQuantity + freeQuantity, orderFreeQuantity);

        var orderCost = completes
            ? NetUnitCost(orderRate, orderDiscountPercent, orderQuantity, orderFreeQuantity)
            : Math.Round(orderBilled, 4, MidpointRounding.AwayFromZero);
        var cost = completes
            ? NetUnitCost(rate, discountPercent, receivedQuantity + quantity, credited)
            : Math.Round(billed, 4, MidpointRounding.AwayFromZero);
        var costly = Exceeds(cost, orderCost, tolerancePercent);

        var shortfall = completes ? Math.Max(orderFreeQuantity - credited, 0m) : 0m;
        var excess = Math.Max(billed - orderBilled, 0m) * quantity + shortfall * orderCost;

        // A free-goods shortfall is a variance on its own: a cheaper last lot never hides it.
        var why = new List<string>();
        var rateAbove = Math.Round(billed, 4, MidpointRounding.AwayFromZero) > Math.Round(orderBilled, 4, MidpointRounding.AwayFromZero);
        if (costly && (rateAbove || shortfall <= 0m))
        {
            why.Add("priced above the order");
        }

        if (shortfall > 0m)
        {
            why.Add("free goods short of what the order promised");
        }

        if (beyond > 0m)
        {
            why.Add("free goods beyond what the order promised");
        }

        return new Judgement(orderCost, cost, beyond, Math.Round(excess, 2, MidpointRounding.AwayFromZero), costly || beyond > 0m || shortfall > 0m, string.Join("; ", why));
    }
}
