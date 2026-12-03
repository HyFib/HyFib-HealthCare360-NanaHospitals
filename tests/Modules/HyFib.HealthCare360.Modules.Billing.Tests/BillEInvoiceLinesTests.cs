using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// A B2B bill with a return on it gets its IRN: the portal takes no negative line, so each return is netted into the line
/// that charged what came back, the lines still add up to the bill, and a line that came back whole leaves the invoice.
/// </summary>
public sealed class BillEInvoiceLinesTests
{
    private const string Hospital = "33AABCN1234F1Z3";

    private static readonly EInvoiceSeller Seller = new(
        Hospital, "Nana Hospitals Private Limited",
        new Address { Line1 = "12 Anna Salai", Line2 = "Teynampet", City = "Chennai", State = "Tamil Nadu", PinCode = "600018" },
        "+914424340000", "accounts@nanahospitals.in");

    private static readonly Guid Gloves = Guid.CreateVersion7();
    private static readonly Guid Dressing = Guid.CreateVersion7();

    [Fact]
    public void A_return_is_netted_into_the_line_of_the_charge_it_names_and_the_portal_takes_the_bill()
    {
        // Ten boxes at ₹50 less 10 %, GST at 18 %; two came back unused, credited as they were charged.
        var sold = Line(Gloves, "Surgical gloves (box)", 10m, 50m, 10m, 18m, 1);
        var back = Line(Gloves, "Returned: Surgical gloves (box)", -2m, 50m, -10m, 18m, 2);
        var dressing = Line(Dressing, "Dressing — minor", 1m, 250m, 0m, 0m, 3, sac: "999312");

        var (items, problem) = BillEInvoiceLines.Of([sold, back, dressing], new Dictionary<Guid, Guid> { [back.ChargeId] = sold.ChargeId });

        problem.ShouldBeNull();
        items.Select(i => (i.Description, i.Quantity, i.TotalAmount, i.Discount, i.AssessableValue, i.Cgst, i.Sgst, i.TotalItemValue)).ShouldBe(
        [
            ("Surgical gloves (box)", 8m, 400m, 40m, 360m, 32.40m, 32.40m, 424.80m),
            ("Dressing — minor", 1m, 250m, 0m, 250m, 0m, 0m, 250m),
        ]);

        // What the bill comes to is what its lines come to, and the portal finds nothing to refuse.
        var total = new[] { sold, back, dressing }.Sum(l => l.NetAmount);
        items.Sum(i => i.TotalItemValue).ShouldBe(total);
        InvoiceRegistrationPayload.Build(Seller, Invoice(items, total)).Problems.ShouldBeEmpty();
    }

    [Fact]
    public void A_return_that_names_no_charge_is_netted_into_a_line_of_the_same_service_at_the_same_price_and_rate()
    {
        var sold = Line(Gloves, "Surgical gloves (box)", 4m, 50m, 0m, 18m, 1);
        var back = Line(Gloves, "Returned: Surgical gloves (box)", -1m, 50m, 0m, 18m, 2);

        var (items, problem) = BillEInvoiceLines.Of([sold, back], new Dictionary<Guid, Guid>());

        problem.ShouldBeNull();
        items.ShouldHaveSingleItem().Quantity.ShouldBe(3m);
    }

    [Fact]
    public void A_line_that_came_back_whole_leaves_the_invoice()
    {
        var sold = Line(Gloves, "Surgical gloves (box)", 2m, 50m, 0m, 18m, 1);
        var back = Line(Gloves, "Returned: Surgical gloves (box)", -2m, 50m, 0m, 18m, 2);
        var dressing = Line(Dressing, "Dressing — minor", 1m, 250m, 0m, 18m, 3, sac: "999312");

        var (items, problem) = BillEInvoiceLines.Of([sold, back, dressing], new Dictionary<Guid, Guid> { [back.ChargeId] = sold.ChargeId });

        problem.ShouldBeNull();
        items.ShouldHaveSingleItem().Description.ShouldBe("Dressing — minor");
    }

    [Fact]
    public void A_return_no_line_of_the_bill_charged_is_what_the_portal_would_refuse()
    {
        var dressing = Line(Dressing, "Dressing — minor", 1m, 250m, 0m, 18m, 1, sac: "999312");
        var back = Line(Gloves, "Returned: Surgical gloves (box)", -1m, 50m, 0m, 18m, 2);

        var (items, problem) = BillEInvoiceLines.Of([dressing, back], new Dictionary<Guid, Guid>());

        problem.ShouldBe("Returned: Surgical gloves (box) came back, and no line of this bill charged it: the portal takes no negative quantities or amounts. Credit it on the bill that charged it.");
        items.ShouldHaveSingleItem().Description.ShouldBe("Dressing — minor");
    }

    [Fact]
    public void A_return_at_another_price_than_its_charge_is_not_netted_but_reported()
    {
        var sold = Line(Gloves, "Surgical gloves (box)", 4m, 50m, 0m, 18m, 1);
        var back = Line(Gloves, "Returned: Surgical gloves (box)", -1m, 45m, 0m, 18m, 2);

        var (items, problem) = BillEInvoiceLines.Of([sold, back], new Dictionary<Guid, Guid> { [back.ChargeId] = sold.ChargeId });

        problem.ShouldBe("Returned: Surgical gloves (box) came back at ₹45.00 a unit, but was charged at ₹50.00: credit it with a credit note.");
        items.ShouldHaveSingleItem().Quantity.ShouldBe(4m);
    }

    [Fact]
    public void A_line_whose_whole_quantity_came_back_with_an_amount_left_is_reported()
    {
        // Two boxes sold, both returned, but credited at less than they were charged: ₹10 of the line is left with no quantity.
        var sold = Line(Gloves, "Surgical gloves (box)", 2m, 50m, 0m, 0m, 1);
        var back = Line(Gloves, "Returned: Surgical gloves (box)", -2m, 50m, 0m, 0m, 2);
        back.GrossAmount = -90m;
        back.TaxableAmount = -90m;
        back.NetAmount = -90m;

        var (_, problem) = BillEInvoiceLines.Of([sold, back], new Dictionary<Guid, Guid> { [back.ChargeId] = sold.ChargeId });

        problem.ShouldBe("All of Surgical gloves (box) came back, but ₹10.00 of it is still charged: the portal takes no amount without a quantity. Credit what is left with a credit note.");
    }

    /// <summary>
    /// A bill line of <paramref name="quantity"/> at <paramref name="unitPrice"/>, less <paramref name="discountPercent"/> %,
    /// with GST at <paramref name="rate"/> % split into CGST and SGST (a return has a negative quantity and amounts).
    /// </summary>
    private static BillLine Line(Guid service, string description, decimal quantity, decimal unitPrice, decimal discountPercent, decimal rate, int order, string sac = "999316")
    {
        var gross = quantity * unitPrice;
        var taxable = Money.Round(gross * (100m - Math.Abs(discountPercent)) / 100m);
        var half = Money.Round(taxable * rate / 200m);
        return new BillLine
        {
            ChargeId = Guid.CreateVersion7(),
            ServiceItemId = service,
            ServiceCode = "SVC",
            Description = description,
            Category = ServiceCategory.Consumable,
            SacCode = sac,
            Quantity = quantity,
            UnitPrice = unitPrice,
            GrossAmount = gross,
            TaxRate = rate,
            TaxableAmount = taxable,
            CgstAmount = half,
            SgstAmount = half,
            TaxAmount = half * 2,
            NetAmount = taxable + (half * 2),
            SortOrder = order,
        };
    }

    private static EInvoiceDocument Invoice(IReadOnlyList<EInvoiceItem> items, decimal total) =>
        new("bill", Guid.CreateVersion7(), Guid.CreateVersion7(), "NHIB260000123", new DateOnly(2026, 11, 24),
            new EInvoiceBuyer("33AAACH7409R1Z8", "Sree Health Insurance Ltd", "5 Gandhi Road, Madurai 625001", null, null),
            "33", items, 0m, total, false);
}
