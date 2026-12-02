using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Services;

namespace HyFib.HealthCare360.Modules.SupportServices.Tests;

/// <summary>
/// The canteen's day-end report shows each stock-tracked item's stock at the end of that day (SC-10, CAN-04), worked back
/// from its stock now. Before, a past day's report showed today's stock as that day's closing stock.
/// </summary>
public sealed class CanteenClosingStockTests
{
    private static readonly DateOnly Monday = new(2026, 11, 30);

    [Fact]
    public void A_past_day_s_closing_stock_is_worked_back_from_the_stock_now()
    {
        // Monday closed with 26 bottles. On Tuesday 10 more came in, 3 were sold on a bill later cancelled (they came back)
        // and 4 on another, and 1 was written off: 26 + 10 - 3 + 3 - 4 - 1 = 31 now.
        CanteenClosingStock.AtEndOfDay(stockNow: 31, soldAfter: 7, returnedAfter: 3, movedAfter: 10 - 1).ShouldBe(26);
    }

    [Fact]
    public void Today_s_closing_stock_is_the_stock_now() =>
        CanteenClosingStock.AtEndOfDay(stockNow: 31, soldAfter: 0, returnedAfter: 0, movedAfter: 0).ShouldBe(31);

    [Fact]
    public void The_report_shows_the_day_s_closing_stock_not_the_stock_now()
    {
        var water = new MenuItem { Code = "WTR1L", Name = "Packaged water 1 L", Category = MenuCategory.Packaged, Price = 20m, TrackStock = true, StockOnHand = 31 };
        var tea = new MenuItem { Code = "TEA", Name = "Masala tea", Category = MenuCategory.Beverages, Price = 15m, TrackStock = false };
        var sale = new CanteenSale { BillNumber = "NHCN2600000412", BusinessDate = Monday, Status = CanteenSaleStatus.Completed };
        sale.ApplyTotals(CanteenBillCalculator.Calculate(
            [new BillLineInput(water.Id, water.Name, 4, 20m, 18m, true, "220190"), new BillLineInput(tea.Id, tea.Name, 2, 15m, 5m, true, MenuItem.DefaultSac)]));
        var menu = new Dictionary<Guid, MenuItem> { [water.Id] = water, [tea.Id] = tea };

        var report = CanteenService.BuildDailySummary(Monday, [sale], menu, new Dictionary<Guid, int> { [water.Id] = 26 });

        report.Items.Single(i => i.MenuItemId == water.Id).ClosingStock.ShouldBe(26);
        report.Items.Single(i => i.MenuItemId == tea.Id).ClosingStock.ShouldBeNull("tea is not kept in stock");
    }
}
