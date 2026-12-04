using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Features.Canteen;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The canteen's day-end report for a past day shows each stock-tracked item's stock at the end of that day (SC-10,
/// CAN-04), worked back from the stock now through the bills, cancellations and stock movements since. Before, it showed
/// the stock now as that day's closing stock. Yesterday's bill is written straight to the database, as the counter could
/// only bill today.
/// </summary>
public sealed class CanteenClosingStockReportTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_past_day_s_report_shows_the_stock_that_day_closed_with()
    {
        var canteen = await server.SignInAsync(HospitalServer.Users.CanteenManager);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var yesterday = server.Today.AddDays(-1);
        var water = await canteen.PostAsync<MenuItemDto>("/api/v1/canteen/menu", new SaveMenuItemRequest(
            $"CW{Random.Shared.Next(10_000_000, 99_999_999)}", $"Packaged water 1 L {Random.Shared.Next(1000, 9999)}", MenuCategory.Packaged, 20m, 18m,
            "220190", true, true, true, TrackStock: true, 0, null, null));

        // Yesterday closed with 26 bottles, 4 of them sold that day.
        await YesterdayAsync(water.Id, yesterday, closedWith: 26, sold: 4);

        // Today: 10 more come in; a bill of 3 is cancelled (they go back) and another of 2 stands.
        await canteen.PostAsync<MenuItemDto>($"/api/v1/canteen/menu/{water.Id}/stock", new StockMovementRequest(StockMovementKind.Receipt, 10, "Morning delivery"));
        var cancelled = await SellAsync(canteen, water.Id, 3);
        await SellAsync(canteen, water.Id, 2);
        var asked = await canteen.PostAsync<ApprovalRequestDto>($"/api/v1/canteen/sales/{cancelled.Id}/cancel", new CancelSaleRequest("Billed twice by mistake"));
        await MakerChecker.ApproveAsync(accountant, asked);
        (await canteen.GetAsync<List<MenuItemDto>>("/api/v1/canteen/menu")).Single(m => m.Id == water.Id).StockOnHand.ShouldBe(26 + 10 - 2);

        var report = await accountant.GetAsync<DailySalesSummary>($"/api/v1/canteen/reports/daily?date={yesterday:yyyy-MM-dd}");
        var line = report.Items.Single(i => i.MenuItemId == water.Id);
        (line.QuantitySold, line.ClosingStock).ShouldBe((4, 26));

        var today = await accountant.GetAsync<DailySalesSummary>("/api/v1/canteen/reports/daily");
        today.Items.Single(i => i.MenuItemId == water.Id).ClosingStock.ShouldBe(34, "today's closing stock so far is the stock now");
    }

    private static async Task<CanteenSaleDto> SellAsync(ApiClient canteen, Guid itemId, int quantity) =>
        await canteen.PostAsync<CanteenSaleDto>("/api/v1/canteen/sales", new CreateSaleRequest(
            CanteenCustomerType.Visitor, "Visitor", null, null, null, CanteenPaymentMode.Cash, null, [new SaleLineInput(itemId, quantity)]));

    /// <summary>Yesterday's bill for <paramref name="sold"/> bottles, and the stock as it stood when the day closed.</summary>
    private async Task YesterdayAsync(Guid itemId, DateOnly yesterday, int closedWith, int sold)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var item = await db.Set<MenuItem>().IgnoreQueryFilters().SingleAsync(m => m.Id == itemId, Ct);
        var sale = new CanteenSale
        {
            FacilityId = item.FacilityId,
            BillNumber = "CLOSE" + Random.Shared.Next(10_000_000, 99_999_999),
            SoldAt = new DateTimeOffset(yesterday.ToDateTime(new TimeOnly(13, 0)), HospitalTimeZone.Zone.GetUtcOffset(yesterday.ToDateTime(new TimeOnly(13, 0)))),
            BusinessDate = yesterday,
            CustomerType = CanteenCustomerType.Visitor,
            PaymentMode = CanteenPaymentMode.Cash,
            Status = CanteenSaleStatus.Completed,
        };
        sale.ApplyTotals(CanteenBillCalculator.Calculate([new BillLineInput(item.Id, item.Name, sold, item.Price, item.GstRate, true, item.HsnSac ?? MenuItem.DefaultSac)]));
        db.Add(sale);
        item.StockOnHand = closedWith;
        await db.SaveChangesAsync(Ct);
    }
}
