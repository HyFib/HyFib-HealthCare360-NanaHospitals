using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Services;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.SupportServices.Tests;

/// <summary>The canteen's bills as documents of the GST returns.</summary>
public sealed class CanteenGstReturnTests
{
    private static readonly DateOnly Day = new(2026, 10, 6);
    private static readonly Guid Facility = Guid.NewGuid();

    private static CanteenSale Sale(string number, params (int Quantity, decimal Price, decimal GstRate)[] lines) => SaleWith(Facility, "996332", number, lines);

    private static CanteenSale SaleWith(Guid facility, string code, string number, params (int Quantity, decimal Price, decimal GstRate)[] lines)
    {
        var sale = new CanteenSale { Id = Guid.NewGuid(), FacilityId = facility, BillNumber = number, BusinessDate = Day, PaymentMode = CanteenPaymentMode.Cash };
        sale.ApplyTotals(CanteenBillCalculator.Calculate(
            lines.Select(l => new BillLineInput(Guid.NewGuid(), $"Item {l.GstRate}", l.Quantity, l.Price, l.GstRate, true, code)).ToList()));
        return sale;
    }

    [Fact]
    public void A_bill_is_a_consumer_invoice_in_the_hospitals_state_with_taxable_and_exempt_lines()
    {
        var sale = Sale("CAN26000001", (2, 105m, 5m), (1, 20m, 0m));

        var document = CanteenGstReturns.Documents([sale], _ => "33").ShouldHaveSingleItem();

        document.Kind.ShouldBe(GstDocumentKind.Invoice);
        document.BuyerGstin.ShouldBeNull();
        document.PlaceOfSupply.ShouldBe("33");
        document.Date.ShouldBe(Day);
        document.Series.ShouldBe("Canteen bills");
        document.IsCancelled.ShouldBeFalse();
        var taxable = document.Lines.Single(l => l.Rate == 5m);
        taxable.Supply.ShouldBe(GstSupplyKind.Taxable);
        taxable.Taxable.ShouldBe(200m);
        (taxable.Cgst + taxable.Sgst).ShouldBe(10m);
        var exempt = document.Lines.Single(l => l.Rate == 0m);
        exempt.Supply.ShouldBe(GstSupplyKind.Exempt);
        exempt.Hsn.ShouldBe("996332");
    }

    [Fact]
    public void A_cancelled_bill_is_marked_cancelled_so_it_counts_only_in_the_documents_issued()
    {
        var sale = Sale("CAN26000002", (1, 105m, 5m));
        sale.Cancel("Wrong order", null, null, null, null, Day, DateTimeOffset.UtcNow).IsSuccess.ShouldBeTrue();

        CanteenGstReturns.Documents([sale], _ => "33").ShouldHaveSingleItem().IsCancelled.ShouldBeTrue();
    }

    [Fact]
    public void A_sac_line_is_a_service_with_uqc_na_and_no_quantity_and_an_hsn_line_keeps_nos_and_the_quantity()
    {
        var service = SaleWith(Facility, MenuItem.DefaultSac, "CAN26000003", (3, 105m, 5m));
        var goods = SaleWith(Facility, "220190", "CAN26000004", (4, 20m, 0m));

        var documents = CanteenGstReturns.Documents([service, goods], _ => "33");

        var sac = documents.Single(d => d.Number == "CAN26000003").Lines.ShouldHaveSingleItem();
        (sac.Hsn, sac.IsService, sac.Uqc, sac.Quantity).ShouldBe((MenuItem.DefaultSac, true, "NA", 0m));
        var hsn = documents.Single(d => d.Number == "CAN26000004").Lines.ShouldHaveSingleItem();
        (hsn.Hsn, hsn.IsService, hsn.Uqc, hsn.Quantity).ShouldBe(("220190", false, "NOS", 4m));
    }

    [Fact]
    public void Each_bill_takes_the_state_of_its_own_facilitys_gstin_so_a_second_facility_can_be_left_out_by_gstin()
    {
        var other = Guid.NewGuid();
        var here = SaleWith(Facility, "996332", "CAN26000005", (1, 105m, 5m));
        var there = SaleWith(other, "996332", "CAN26000006", (1, 105m, 5m));

        var documents = CanteenGstReturns.Documents([here, there], f => f == Facility ? "33" : "29");

        documents.Single(d => d.Number == "CAN26000005").PlaceOfSupply.ShouldBe("33");
        documents.Single(d => d.Number == "CAN26000006").PlaceOfSupply.ShouldBe("29");
    }
}
