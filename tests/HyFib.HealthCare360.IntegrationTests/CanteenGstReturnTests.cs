using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Features.Canteen;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The canteen's sales in the GST returns over the real API: a bill is a B2CS supply by rate and in the HSN summary of
/// GSTR-1, and in 3.1(a) of GSTR-3B with its tax; an exempt item goes to the exempt supplies; a bill cancelled (with the
/// money given back) is counted only among the documents issued; an earlier month does not move.
/// </summary>
public sealed class CanteenGstReturnTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Canteen_sales_reach_gstr1_and_gstr3b_in_their_month_only()
    {
        await using var gst = await server.EInvoicingAsync(EInvoicing.Today().AddDays(-1), Ct);
        var canteen = await server.SignInAsync(HospitalServer.Users.CanteenManager);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var today = EInvoicing.Today();
        var month = $"{today:yyyy-MM}";
        var earlier = $"{today.AddMonths(-2):yyyy-MM}";
        var taxableBefore = await accountant.GetAsync<Gstr1Return>($"/api/v1/billing/gst-returns/gstr1?month={month}");
        var gstr3bBefore = await accountant.GetAsync<Gstr3bReturn>($"/api/v1/billing/gst-returns/gstr3b?month={month}");
        var earlierBefore = await accountant.GetAsync<Gstr1Return>($"/api/v1/billing/gst-returns/gstr1?month={earlier}");

        var meals = await ItemAsync(canteen, 105m, 5m);
        var water = await ItemAsync(canteen, 20m, 0m);
        var sold = await canteen.PostAsync<CanteenSaleDto>("/api/v1/canteen/sales", new CreateSaleRequest(
            CanteenCustomerType.Visitor, null, null, null, null, CanteenPaymentMode.Cash, null, [new SaleLineInput(meals.Id, 2)]));
        var exempt = await canteen.PostAsync<CanteenSaleDto>("/api/v1/canteen/sales", new CreateSaleRequest(
            CanteenCustomerType.Visitor, null, null, null, null, CanteenPaymentMode.Cash, null, [new SaleLineInput(water.Id, 1)]));
        var refunded = await canteen.PostAsync<CanteenSaleDto>("/api/v1/canteen/sales", new CreateSaleRequest(
            CanteenCustomerType.Visitor, null, null, null, null, CanteenPaymentMode.Cash, null, [new SaleLineInput(meals.Id, 3)]));
        var asked = await canteen.PostAsync<ApprovalRequestDto>($"/api/v1/canteen/sales/{refunded.Id}/cancel", new CancelSaleRequest("Customer left without the order"));
        await MakerChecker.ApproveAsync(accountant, await accountant.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}"));

        // GSTR-1: the sold bill's taxable value and tax are in B2CS at 5% and in the HSN summary; the refunded bill adds nothing.
        var gstr1 = await accountant.GetAsync<Gstr1Return>($"/api/v1/billing/gst-returns/gstr1?month={month}");
        B2cs(gstr1).ShouldBe(B2cs(taxableBefore).Plus(new GstReturnAmounts(sold.TaxableAmount, 0m, sold.CgstAmount, sold.SgstAmount, 0m)));
        sold.CgstAmount.ShouldBeGreaterThan(0m);
        Hsn(gstr1).ShouldBe(Hsn(taxableBefore).Plus(new GstReturnAmounts(sold.TaxableAmount, 0m, sold.CgstAmount, sold.SgstAmount, 0m)));
        Exempt(gstr1).ShouldBe(Exempt(taxableBefore) + exempt.TaxableAmount);
        var issued = gstr1.DocumentsIssued.Single(d => d.Series == "Canteen bills");
        var issuedBefore = taxableBefore.DocumentsIssued.SingleOrDefault(d => d.Series == "Canteen bills");
        (issued.Total - (issuedBefore?.Total ?? 0), issued.Cancelled - (issuedBefore?.Cancelled ?? 0)).ShouldBe((3, 1));

        // GSTR-3B 3.1(a) carries the same taxable value and tax, 3.1(c) the exempt item.
        var gstr3b = await accountant.GetAsync<Gstr3bReturn>($"/api/v1/billing/gst-returns/gstr3b?month={month}");
        gstr3b.OutwardTaxable.ShouldBe(gstr3bBefore.OutwardTaxable.Plus(new GstReturnAmounts(sold.TaxableAmount, 0m, sold.CgstAmount, sold.SgstAmount, 0m)));
        gstr3b.NilAndExempt.ShouldBe(gstr3bBefore.NilAndExempt + exempt.TaxableAmount);

        // An earlier month is unchanged.
        var earlierAfter = await accountant.GetAsync<Gstr1Return>($"/api/v1/billing/gst-returns/gstr1?month={earlier}");
        B2cs(earlierAfter).ShouldBe(B2cs(earlierBefore));
        earlierAfter.DocumentsIssued.ShouldBe(earlierBefore.DocumentsIssued);
    }

    [Fact]
    public async Task A_second_facility_under_another_gstin_is_left_out_of_the_first_facilitys_return()
    {
        await using var gst = await server.EInvoicingAsync(EInvoicing.Today().AddDays(-1), Ct);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var today = EInvoicing.Today();
        var month = $"{today:yyyy-MM}";
        var before = await accountant.GetAsync<Gstr1Return>($"/api/v1/billing/gst-returns/gstr1?month={month}");

        Guid sisterId;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var sister = new Facility
            {
                Code = "G" + Random.Shared.Next(10_000, 99_999),
                Name = "Nana Hospitals, Bengaluru",
                Gstin = "29AABCN1234F1Z4",
                Address = new Address { City = "Bengaluru", State = "Karnataka", Country = "India" },
            };
            db.Add(sister);
            await db.SaveChangesAsync(Ct);
            var sale = new CanteenSale { Id = Guid.NewGuid(), FacilityId = sister.Id, BillNumber = "GSTX" + Random.Shared.Next(10_000_000, 99_999_999), BusinessDate = today, PaymentMode = CanteenPaymentMode.Cash };
            sale.ApplyTotals(CanteenBillCalculator.Calculate([new HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen.BillLineInput(Guid.NewGuid(), "Sister meals", 2, 105m, 5m, true, MenuItem.DefaultSac)]));
            db.Add(sale);
            await db.SaveChangesAsync(Ct);
            sisterId = sister.Id;
        }

        try
        {
            var after = await accountant.GetAsync<Gstr1Return>($"/api/v1/billing/gst-returns/gstr1?month={month}");
            B2cs(after).ShouldBe(B2cs(before));
            Hsn(after).ShouldBe(Hsn(before));
            after.DocumentsIssued.ShouldBe(before.DocumentsIssued);
        }
        finally
        {
            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<Facility>().Where(f => f.Id == sisterId).ExecuteUpdateAsync(s => s.SetProperty(f => f.IsDeleted, true), CancellationToken.None)).ShouldBe(1);
        }
    }

    private static GstReturnAmounts B2cs(Gstr1Return r) =>
        r.B2cs.Where(row => row.Rate == 5m && !row.InterState).Aggregate(GstReturnAmounts.Zero, (sum, row) => sum.Plus(row.Amounts));

    private static GstReturnAmounts Hsn(Gstr1Return r) =>
        r.HsnB2c.Where(row => row.Hsn == MenuItem.DefaultSac && row.Rate == 5m).Aggregate(GstReturnAmounts.Zero, (sum, row) => sum.Plus(row.Amounts));

    private static decimal Exempt(Gstr1Return r) => r.Nil.Where(n => n.SupplyType.EndsWith("B2C", StringComparison.Ordinal)).Sum(n => n.Exempt);

    private static async Task<MenuItemDto> ItemAsync(ApiClient canteen, decimal price, decimal gstRate) =>
        await canteen.PostAsync<MenuItemDto>("/api/v1/canteen/menu", new SaveMenuItemRequest(
            $"CG{Random.Shared.Next(10_000_000, 99_999_999)}", $"Canteen item {Random.Shared.Next(1000, 9999)}", MenuCategory.Meals, price, gstRate, null, true, true, true,
            false, 0, null, null));
}
