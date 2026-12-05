using HyFib.HealthCare360.Tests;
namespace HyFib.HealthCare360.Modules.SupplyChain.Tests;

/// <summary>A goods receipt's rate against its purchase order's: above it, beyond the facility's tolerance, needs a second person.</summary>
public sealed class OrderRateTests
{
    [Theory]
    [InlineData(50, 50, 0, false)]
    [InlineData(49.99, 50, 0, false)]
    [InlineData(50.01, 50, 0, true)]
    [InlineData(52.5, 50, 5, false)]
    [InlineData(52.51, 50, 5, true)]
    [InlineData(51, 50, 0, true)]
    [InlineData(0.01, 0, 0, true)]
    public void A_rate_is_above_the_order_only_beyond_the_tolerance(double rate, double ordered, double tolerance, bool above) =>
        OrderRate.Exceeds(ExactDecimal.From(rate), ExactDecimal.From(ordered), ExactDecimal.From(tolerance)).ShouldBe(above);

    [Fact]
    public void A_negative_tolerance_is_no_tolerance() => OrderRate.Highest(50m, -10m).ShouldBe(50m);

    [Fact]
    public void The_highest_rate_is_worked_out_to_four_places() => OrderRate.Highest(33.3333m, 2.5m).ShouldBe(34.1666m);

    [Theory]
    [InlineData(100, 10, 10, 0, 90)]
    [InlineData(100, 0, 10, 0, 100)]
    [InlineData(105, 10, 10, 0, 94.5)]
    [InlineData(100, 0, 10, 1, 90.9091)]
    [InlineData(100, 10, 10, 1, 81.8182)]
    [InlineData(100, 100, 10, 0, 0)]
    [InlineData(80, 0, 0, 10, 0)]
    public void The_net_unit_cost_takes_off_the_discount_and_spreads_the_price_over_the_free_quantity(
        double rate, double discount, double quantity, double free, double expected) =>
        OrderRate.NetUnitCost(ExactDecimal.From(rate), ExactDecimal.From(discount), ExactDecimal.From(quantity), ExactDecimal.From(free)).ShouldBe(ExactDecimal.From(expected));

    [Fact]
    public void A_dropped_discount_is_above_the_order_although_the_rate_is_the_same()
    {
        var ordered = OrderRate.NetUnitCost(100m, 10m, 10m, 0m);
        var invoiced = OrderRate.NetUnitCost(100m, 0m, 10m, 0m);
        OrderRate.Exceeds(invoiced, ordered, 0m).ShouldBeTrue();
        OrderRate.Exceeds(invoiced, ordered, 12m).ShouldBeFalse("₹100 is within ₹90 plus 12%");
        OrderRate.Exceeds(invoiced, ordered, 11m).ShouldBeTrue("₹90 plus 11% is ₹99.90");
    }

    [Fact]
    public void A_higher_rate_with_a_larger_discount_costs_less_and_is_not_above_the_order()
    {
        var ordered = OrderRate.NetUnitCost(100m, 0m, 10m, 0m);
        var invoiced = OrderRate.NetUnitCost(105m, 10m, 10m, 0m);
        OrderRate.Exceeds(invoiced, ordered, 0m).ShouldBeFalse();
    }

    [Fact]
    public void A_smaller_free_quantity_than_the_order_promised_is_above_the_order()
    {
        // Ordered 10 and 1 free at ₹100; invoiced 10 with nothing free at the same rate.
        var ordered = OrderRate.NetUnitCost(100m, 0m, 10m, 1m);
        OrderRate.Exceeds(OrderRate.NetUnitCost(100m, 0m, 10m, 0m), ordered, 0m).ShouldBeTrue();

        // The same scheme on a part of the order (5 and half a pack free is not the scheme, 5 and 0.5 is).
        OrderRate.Exceeds(OrderRate.NetUnitCost(100m, 0m, 5m, 0.5m), ordered, 0m).ShouldBeFalse();
    }

    // Judge(orderRate, orderDiscount, orderQty, orderFree, receivedQty, receivedFree, rate, discount, qty, free, tolerance)

    [Fact]
    public void A_part_delivery_of_a_scheme_line_is_not_refused_for_free_goods_still_to_come()
    {
        // 100 + 10 free at ₹100: 60 + 10 free, then 40 + 0, are exactly the order.
        OrderRate.Judge(100m, 0m, 100m, 10m, 0m, 0m, 100m, 0m, 60m, 10m, 0m).Needed.ShouldBeFalse();
        OrderRate.Judge(100m, 0m, 100m, 10m, 60m, 10m, 100m, 0m, 40m, 0m, 0m).Needed.ShouldBeFalse();

        // The free goods may also come last.
        OrderRate.Judge(100m, 0m, 100m, 10m, 0m, 0m, 100m, 0m, 60m, 0m, 0m).Needed.ShouldBeFalse();
        OrderRate.Judge(100m, 0m, 100m, 10m, 60m, 0m, 100m, 0m, 40m, 10m, 0m).Needed.ShouldBeFalse();
    }

    [Fact]
    public void A_pro_rata_part_delivery_with_free_goods_passes()
    {
        OrderRate.Judge(100m, 0m, 100m, 10m, 0m, 0m, 100m, 0m, 55m, 5m, 0m).Needed.ShouldBeFalse();
        OrderRate.Judge(100m, 0m, 100m, 10m, 55m, 5m, 100m, 0m, 45m, 5m, 0m).Needed.ShouldBeFalse();
    }

    [Fact]
    public void The_last_receipt_that_leaves_the_free_goods_short_needs_approval()
    {
        var judged = OrderRate.Judge(100m, 0m, 100m, 10m, 60m, 10m, 100m, 0m, 40m, 5m, 0m);
        judged.Needed.ShouldBeTrue("15 free is more than the 10 promised");
        var shortfall = OrderRate.Judge(100m, 0m, 100m, 10m, 60m, 5m, 100m, 0m, 40m, 0m, 0m);
        shortfall.Needed.ShouldBeTrue();
        shortfall.Why.ShouldContain("short");
    }

    [Fact]
    public void Free_goods_beyond_the_order_hide_a_higher_rate_no_longer()
    {
        // Ordered 100 at ₹100 with nothing free, invoiced as 100 + 10 free at ₹110: ₹110 a unit with the free goods not credited.
        var judged = OrderRate.Judge(100m, 0m, 100m, 0m, 0m, 0m, 110m, 0m, 100m, 10m, 0m);
        judged.Needed.ShouldBeTrue();
        judged.NetCost.ShouldBe(110m);
        judged.FreeBeyondOrder.ShouldBe(10m);
        judged.Excess.ShouldBe(1000m);
    }

    [Fact]
    public void Free_goods_beyond_the_order_alone_need_approval_at_the_same_rate()
    {
        var judged = OrderRate.Judge(100m, 0m, 100m, 0m, 0m, 0m, 100m, 0m, 100m, 10m, 0m);
        judged.Needed.ShouldBeTrue();
        judged.FreeBeyondOrder.ShouldBe(10m);
        judged.Why.ShouldContain("beyond");

        // Within what the order still promises, none.
        OrderRate.Judge(100m, 0m, 100m, 10m, 50m, 8m, 100m, 0m, 50m, 2m, 0m).Needed.ShouldBeFalse();
        OrderRate.Judge(100m, 0m, 100m, 10m, 50m, 8m, 100m, 0m, 50m, 3m, 0m).Needed.ShouldBeTrue();
    }

    [Fact]
    public void A_higher_rate_on_a_part_delivery_needs_approval_and_the_tolerance_applies()
    {
        OrderRate.Judge(100m, 0m, 100m, 0m, 0m, 0m, 105m, 0m, 40m, 0m, 0m).Needed.ShouldBeTrue();
        OrderRate.Judge(100m, 0m, 100m, 0m, 0m, 0m, 105m, 0m, 40m, 0m, 5m).Needed.ShouldBeFalse();
    }

    [Fact]
    public void A_cheaper_last_lot_does_not_hide_a_free_goods_shortfall()
    {
        // Ordered 100 + 10 free at ₹100; 99 received with nothing free; the last unit at ₹90.90 withholds all 10 free units.
        var judged = OrderRate.Judge(100m, 0m, 100m, 10m, 99m, 0m, 90.90m, 0m, 1m, 0m, 0m);
        judged.Needed.ShouldBeTrue();
        judged.Why.ShouldContain("short");
        judged.Excess.ShouldBe(909.09m);
    }
}
