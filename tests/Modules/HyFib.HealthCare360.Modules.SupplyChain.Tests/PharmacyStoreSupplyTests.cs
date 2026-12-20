using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.SupplyChain.Tests;

/// <summary>
/// Goods out of a pharmacy store to the hospital's own use, once the pharmacy has its own GSTIN, are its invoice to the
/// hospital at 110% of cost with GST on top (CGST Rules, rule 30); goods sent back into the pharmacy are its credit note.
/// </summary>
public sealed class PharmacyStoreSupplyTests
{
    private const string Pharmacy = "33AABCP5678G1ZB";
    private static readonly Guid Gloves = Guid.CreateVersion7();
    private static readonly Guid Saline = Guid.CreateVersion7();

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void Goods_cross_registrations_only_between_a_pharmacy_store_and_another(bool fromPharmacy, bool toPharmacy, bool crosses) =>
        PharmacyStoreSupplies.Crosses(fromPharmacy, toPharmacy).ShouldBe(crosses);

    [Fact]
    public void Goods_are_valued_at_cost_and_ten_per_cent_with_gst_on_top()
    {
        var tax = PharmacyStoreSupplies.Price(1_000m, 12m);
        (tax.Taxable, tax.Cgst, tax.Sgst, tax.Igst).ShouldBe((1_100m, 66m, 66m, 0m));
    }

    [Fact]
    public void An_issue_slip_under_the_pharmacys_gstin_is_its_invoice_line_by_line()
    {
        var slip = new IndentIssue
        {
            Number = "NHIS270000001",
            Lines =
            [
                new IndentIssueLine { ItemId = Gloves, ItemName = "Gloves", Quantity = 10, UnitCost = 50m, Value = 500m },
                new IndentIssueLine { ItemId = Saline, ItemName = "Saline", Quantity = 4, UnitCost = 25m, Value = 100m },
            ],
        };

        slip.InvoiceUnder(Pharmacy, new Dictionary<Guid, (string?, decimal)> { [Gloves] = ("4015", 12m), [Saline] = ("3004", 5m) });

        slip.SellerGstin.ShouldBe(Pharmacy);
        var gloves = slip.Lines[0];
        (gloves.HsnCode, gloves.GstRate, gloves.TaxableAmount, gloves.CgstAmount, gloves.SgstAmount).ShouldBe(("4015", 12m, 550m, 33m, 33m));
        var saline = slip.Lines[1];
        (saline.TaxableAmount, saline.CgstAmount, saline.SgstAmount).ShouldBe((110m, 2.75m, 2.75m));
        slip.InvoiceAmount.ShouldBe(731.50m);
    }

    [Fact]
    public void A_slip_that_stays_with_the_hospital_carries_no_tax()
    {
        var slip = new IndentIssue { Lines = [new IndentIssueLine { ItemId = Gloves, Value = 500m }] };

        slip.InvoiceUnder(null, new Dictionary<Guid, (string?, decimal)> { [Gloves] = ("4015", 12m) });

        slip.SellerGstin.ShouldBeNull();
        slip.InvoiceAmount.ShouldBe(0m);
    }

    [Fact]
    public void A_transfer_back_into_the_pharmacy_is_its_credit_note_on_what_arrived()
    {
        var transfer = new StockTransfer
        {
            Number = "NHST270000001",
            Lines = [new StockTransferLine { ItemId = Gloves, ItemName = "Gloves", Quantity = 10, ReceivedQuantity = 8, PurchaseRate = 50m, GstRate = 12m }],
        };

        transfer.InvoiceUnder(Pharmacy, isReturn: true, new Dictionary<Guid, string?> { [Gloves] = "4015" });

        transfer.IsPharmacyReturn.ShouldBeTrue();
        var line = transfer.Lines.Single();
        (line.HsnCode, line.TaxableAmount, line.CgstAmount, line.SgstAmount).ShouldBe(("4015", 440m, 26.40m, 26.40m));
    }
}
