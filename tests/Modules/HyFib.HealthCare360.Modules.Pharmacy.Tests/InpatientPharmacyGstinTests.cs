using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>
/// In-patient issues once the pharmacy has its own GSTIN: an issue to a ward is the pharmacy's tax invoice, its GST carved
/// out of the MRP charged; a ward return is its credit note, without GST once the time to reduce it has passed; and both
/// reach the day book as owed by the hospital, whose IP bill collects them. An issue under the hospital's GSTIN stays as it was.
/// </summary>
public sealed class InpatientPharmacyGstinTests
{
    private static readonly PharmacySeller Seller = new("33AABCP5678G1ZB", "Test Pharmacy LLP", "Test Pharmacy");
    private static readonly DateTimeOffset IssuedAt = new(2027, 1, 4, 6, 30, 0, TimeSpan.Zero);

    private static IpIssue Issue(PharmacySeller? seller)
    {
        var issue = new IpIssue
        {
            Number = "NHIPI27000001",
            PatientId = Guid.CreateVersion7(),
            IssuedAt = IssuedAt,
            Lines =
            [
                new IpIssueLine { ItemName = "Paracetamol 500", Quantity = 10, UnitMrp = 11.2m, UnitPrice = 11.2m, Amount = 112m, GstRate = 12m, HsnCode = "3004" },
                new IpIssueLine { ItemName = "Gauze roll", Quantity = 1, UnitMrp = 105m, UnitPrice = 105m, Amount = 105m, GstRate = 5m, HsnCode = "3005" },
            ],
        };
        issue.TotalAmount = issue.Lines.Sum(l => l.Amount);
        issue.IssueUnder(seller);
        return issue;
    }

    private static WardReturn Return(IpIssue issue, DateTimeOffset at)
    {
        var line = issue.Lines[0];
        var wardReturn = new WardReturn
        {
            Number = "NHWR27000001",
            IpIssueId = issue.Id,
            PatientId = issue.PatientId,
            ReturnedAt = at,
            CreditAmount = 56m,
            Lines = [new WardReturnLine { IpIssueLineId = line.Id, ItemName = line.ItemName, Quantity = 5, CreditAmount = 56m }],
        };
        wardReturn.CreditUnder(issue, DateOnly.FromDateTime(at.UtcDateTime));
        return wardReturn;
    }

    [Fact]
    public void An_issue_under_the_pharmacys_gstin_carves_its_gst_out_of_the_mrp_charged()
    {
        var issue = Issue(Seller);

        issue.IsPharmacyInvoice.ShouldBeTrue();
        (issue.SellerGstin, issue.SellerLegalName, issue.SellerTradeName).ShouldBe((Seller.Gstin, Seller.LegalName, Seller.TradeName));
        var tablets = issue.Lines[0];
        (tablets.TaxableAmount, tablets.CgstAmount, tablets.SgstAmount).ShouldBe((100m, 6m, 6m));
        var gauze = issue.Lines[1];
        (gauze.TaxableAmount, gauze.CgstAmount, gauze.SgstAmount).ShouldBe((100m, 2.5m, 2.5m));
        issue.TaxableAmount.ShouldBe(200m);
    }

    [Fact]
    public void An_issue_under_the_hospitals_gstin_carries_no_gst_of_the_pharmacys()
    {
        var issue = Issue(null);

        issue.IsPharmacyInvoice.ShouldBeFalse();
        issue.SellerGstin.ShouldBeNull();
        issue.Lines.ShouldAllBe(l => l.TaxableAmount == 0m && l.CgstAmount == 0m && l.SgstAmount == 0m);
    }

    [Fact]
    public void A_ward_return_is_the_issues_credit_note_at_the_issued_rate()
    {
        var issue = Issue(Seller);
        var wardReturn = Return(issue, IssuedAt.AddDays(2));

        wardReturn.SellerGstin.ShouldBe(Seller.Gstin);
        var line = wardReturn.Lines.Single();
        (line.GstRate, line.TaxableAmount, line.CgstAmount, line.SgstAmount).ShouldBe((12m, 50m, 3m, 3m));
    }

    [Fact]
    public void A_ward_return_after_the_time_to_reduce_gst_takes_back_the_value_only()
    {
        // Issued in January 2027 (FY 2026-27): its GST can be reduced up to 30 November 2027.
        var issue = Issue(Seller);
        var wardReturn = Return(issue, new DateTimeOffset(2027, 12, 1, 6, 30, 0, TimeSpan.Zero));

        var line = wardReturn.Lines.Single();
        (line.GstRate, line.TaxableAmount, line.CgstAmount, line.SgstAmount).ShouldBe((0m, 56m, 0m, 0m));
    }

    [Fact]
    public void A_ward_return_of_an_issue_under_the_hospitals_gstin_is_no_credit_note_of_the_pharmacys()
    {
        var wardReturn = Return(Issue(null), IssuedAt.AddDays(2));

        wardReturn.SellerGstin.ShouldBeNull();
        wardReturn.Lines.Single().TaxableAmount.ShouldBe(0m);
    }

    [Fact]
    public void The_day_book_has_the_pharmacys_issues_and_ward_returns_as_owed_by_the_hospital()
    {
        var own = Issue(Seller);
        var hospitals = Issue(null);
        var wardReturn = Return(own, IssuedAt.AddHours(3));

        var (invoices, returns) = PharmacyDayBook.Inpatient([own, hospitals], [wardReturn, Return(hospitals, IssuedAt.AddHours(4))], new Dictionary<Guid, string> { [own.Id] = own.Number });

        var invoice = invoices.ShouldHaveSingleItem();
        invoice.Number.ShouldBe(own.Number);
        invoice.SellerGstin.ShouldBe(Seller.Gstin);
        invoice.ChargedToHospital.ShouldBeTrue();
        invoice.Payments.ShouldBeEmpty();
        invoice.Total.ShouldBe(217m);
        invoice.OnAccount.ShouldBe(217m);

        var credit = returns.ShouldHaveSingleItem();
        credit.InvoiceNumber.ShouldBe(own.Number);
        credit.ChargedToHospital.ShouldBeTrue();
        credit.Total.ShouldBe(56m);
        credit.AgainstDue.ShouldBe(56m);
    }
}
