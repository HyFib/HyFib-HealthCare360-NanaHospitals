namespace HyFib.HealthCare360.Modules.SupplyChain.Tests;

public sealed class SupplierLedgerTests
{
    private static readonly DateOnly D1 = new(2026, 9, 1);

    private static SupplierMovement Move(int day, SupplierLedgerKind kind, string document, decimal amount) =>
        new(D1.AddDays(day), kind, document, null, amount);

    [Fact]
    public void Purchases_raise_and_returns_payments_and_reductions_lower_what_is_owed_with_a_running_balance()
    {
        var lines = SupplierLedger.Build(
            new VendorOpeningBalance { AsOf = D1, Amount = 1_000m },
            [
                Move(3, SupplierLedgerKind.Payment, "VP1", 500m),
                Move(1, SupplierLedgerKind.Purchase, "GRN1", 2_000m),
                Move(2, SupplierLedgerKind.PurchaseReturn, "DN1", 300m),
                Move(2, SupplierLedgerKind.PayableIncrease, "VPA1", 50m),
                Move(4, SupplierLedgerKind.PayableReduction, "VPA2", 25m),
            ]);

        lines.Select(l => l.Document).ShouldBe(["Opening balance", "GRN1", "VPA1", "DN1", "VP1", "VPA2"]);
        lines.Select(l => l.Balance).ShouldBe([1_000m, 3_000m, 3_050m, 2_750m, 2_250m, 2_225m]);
        lines.Sum(l => l.Credit).ShouldBe(3_050m);
        lines.Sum(l => l.Debit).ShouldBe(825m);
    }

    [Fact]
    public void Movements_before_the_opening_balance_date_are_already_in_it()
    {
        var lines = SupplierLedger.Build(
            new VendorOpeningBalance { AsOf = D1.AddDays(5), Amount = 100m },
            [Move(1, SupplierLedgerKind.Purchase, "OLD", 999m), Move(5, SupplierLedgerKind.Purchase, "NEW", 40m)]);

        lines.Select(l => l.Document).ShouldBe(["Opening balance", "NEW"]);
        lines[^1].Balance.ShouldBe(140m);
    }

    [Fact]
    public void An_advance_opening_balance_is_a_debit_and_goes_negative_until_purchases_catch_up()
    {
        var lines = SupplierLedger.Build(new VendorOpeningBalance { AsOf = D1, Amount = -200m }, [Move(0, SupplierLedgerKind.Purchase, "GRN1", 150m)]);

        lines[0].Debit.ShouldBe(200m);
        lines[0].Credit.ShouldBe(0m);
        lines[^1].Balance.ShouldBe(-50m);
    }

    [Fact]
    public void A_window_folds_what_came_before_into_a_balance_brought_forward()
    {
        var lines = SupplierLedger.Build(
            null,
            [Move(0, SupplierLedgerKind.Purchase, "GRN1", 100m), Move(10, SupplierLedgerKind.Purchase, "GRN2", 60m), Move(11, SupplierLedgerKind.Payment, "VP1", 30m)],
            from: D1.AddDays(5));

        lines.Select(l => l.Document).ShouldBe(["Balance brought forward", "GRN2", "VP1"]);
        lines.Select(l => l.Balance).ShouldBe([100m, 160m, 130m]);
    }

    [Fact]
    public void A_ledger_without_movements_or_opening_is_empty()
    {
        SupplierLedger.Build(null, []).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(100, new[] { 60, 40 }, true)]
    [InlineData(100, new[] { 60, 41 }, false)]
    [InlineData(100, new int[0], true)]
    [InlineData(0, new int[0], false)]
    [InlineData(100, new[] { 0 }, false)]
    public void A_payment_cannot_name_more_than_it_pays(int amount, int[] allocations, bool valid) =>
        VendorPayment.CheckAllocations(amount, allocations.Select(a => (decimal)a).ToList()).IsSuccess.ShouldBe(valid);

    [Fact]
    public void A_payment_is_cancelled_once()
    {
        var payment = new VendorPayment { Number = "NHVP26000001", Amount = 100m };
        var now = new DateTimeOffset(2026, 9, 2, 0, 0, 0, TimeSpan.Zero);

        payment.Cancel("wrong supplier", now).IsSuccess.ShouldBeTrue();
        payment.Status.ShouldBe(VendorPaymentStatus.Cancelled);
        payment.Cancel("again", now).Error!.Code.ShouldBe("vendor_payment.cancelled");
    }
}

public sealed class GstUqcTests
{
    [Theory]
    [InlineData("TAB", "TBS")]
    [InlineData("tablet", "TBS")]
    [InlineData("ML", "MLT")]
    [InlineData("BTL", "BTL")]
    [InlineData("STRIP", "NOS")]
    [InlineData("VIAL", "NOS")]
    [InlineData("", "NOS")]
    [InlineData(null, "NOS")]
    public void A_base_unit_stands_for_a_code_and_unknown_units_are_numbers(string? unit, string expected) => GstUqc.ForUnit(unit).ShouldBe(expected);

    [Fact]
    public void The_items_own_code_wins_and_an_unknown_one_is_ignored()
    {
        GstUqc.Resolve("PAC", "TAB").ShouldBe("PAC");
        GstUqc.Resolve("XXX", "TAB").ShouldBe("TBS");
        GstUqc.Resolve(null, "ML").ShouldBe("MLT");
    }

    [Fact]
    public void Every_mapped_unit_is_a_listed_code_and_the_list_has_no_duplicates()
    {
        GstUqc.All.Select(c => c.Code).ShouldBeUnique();
        foreach (var unit in new[] { "TAB", "ML", "L", "GM", "KG", "BTL", "BOX", "PKT", "TUBE", "ROLL", "SET", "PAIR", "M", "PCS", "UNIT", "BAG", "DOZ", "DRUM", "CAN", "CTN" })
        {
            GstUqc.IsValid(GstUqc.ForUnit(unit)).ShouldBeTrue(unit);
        }
    }
}
