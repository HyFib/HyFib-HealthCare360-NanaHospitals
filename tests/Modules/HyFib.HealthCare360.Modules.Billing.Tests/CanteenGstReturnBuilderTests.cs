using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>Canteen bills (a return source beside Billing and the pharmacy) in the returns of their GSTIN.</summary>
public sealed class CanteenGstReturnBuilderTests
{
    private const string Hospital = "33AABCN1234F1Z3";

    private static GstReturnDocument Bill(string number, DateOnly date, bool cancelled, params GstReturnLine[] lines) =>
        new("canteen", Guid.NewGuid(), GstDocumentKind.Invoice, number, date, null, "Consumer", "33", lines.Sum(l => l.Taxable + l.Cgst + l.Sgst), cancelled, lines,
            "Canteen bills");

    private static GstReturnLine Line(decimal rate, decimal taxable, decimal cgst, decimal sgst) =>
        new("996332", "Meals", false, "NOS", 1m, rate, rate > 0m ? GstSupplyKind.Taxable : GstSupplyKind.Exempt, taxable, 0m, cgst, sgst);

    private static readonly IReadOnlyList<GstReturnDocument> Documents =
    [
        Bill("CAN26000001", new DateOnly(2026, 10, 6), false, Line(5m, 200m, 5m, 5m), Line(0m, 20m, 0m, 0m)),
        Bill("CAN26000002", new DateOnly(2026, 10, 7), false, Line(5m, 100m, 2.5m, 2.5m)),
        Bill("CAN26000003", new DateOnly(2026, 10, 7), true, Line(5m, 1000m, 25m, 25m)),
    ];

    [Fact]
    public void Canteen_sales_are_b2cs_by_rate_and_in_the_hsn_summary_and_the_cancelled_one_only_in_documents_issued()
    {
        var gstr1 = GstReturnBuilder.Gstr1(Hospital, 2026, 10, Documents);

        var row = gstr1.B2cs.ShouldHaveSingleItem();
        (row.InterState, row.PlaceOfSupply, row.Rate).ShouldBe((false, "33", 5m));
        row.Amounts.Taxable.ShouldBe(300m);
        row.Amounts.Cgst.ShouldBe(7.5m);
        row.Amounts.Sgst.ShouldBe(7.5m);
        gstr1.HsnB2c.Single(h => h.Rate == 5m).Amounts.Taxable.ShouldBe(300m);
        gstr1.Nil.ShouldHaveSingleItem().Exempt.ShouldBe(20m);
        var issued = gstr1.DocumentsIssued.ShouldHaveSingleItem();
        (issued.Total, issued.Cancelled, issued.Net).ShouldBe((3, 1, 2));
    }

    [Fact]
    public void Gstr3b_taxes_the_canteen_in_3_1_a_and_puts_the_exempt_line_in_nil_and_exempt()
    {
        var gstr3b = GstReturnBuilder.Gstr3b(GstReturnBuilder.Gstr1(Hospital, 2026, 10, Documents), []);

        gstr3b.OutwardTaxable.Taxable.ShouldBe(300m);
        gstr3b.OutwardTaxable.Cgst.ShouldBe(7.5m);
        gstr3b.OutwardTaxable.Sgst.ShouldBe(7.5m);
        gstr3b.NilAndExempt.ShouldBe(20m);
    }

    [Fact]
    public void A_canteen_sac_line_is_one_hsn_row_with_uqc_na_and_no_quantity_and_goods_keep_nos_and_the_quantity()
    {
        var service = new GstReturnLine("996333", "Meals", true, "NA", 0m, 5m, GstSupplyKind.Taxable, 200m, 0m, 5m, 5m);
        var goods = new GstReturnLine("220190", "Packed", false, "NOS", 4m, 5m, GstSupplyKind.Taxable, 100m, 0m, 2.5m, 2.5m);

        var gstr1 = GstReturnBuilder.Gstr1(Hospital, 2026, 10, [Bill("CAN26000001", new DateOnly(2026, 10, 6), false, service, goods)]);

        var sac = gstr1.HsnB2c.Single(h => h.Hsn == "996333");
        (sac.Uqc, sac.Quantity).ShouldBe(("NA", 0m));
        var hsn = gstr1.HsnB2c.Single(h => h.Hsn == "220190");
        (hsn.Uqc, hsn.Quantity).ShouldBe(("NOS", 4m));
    }
}
