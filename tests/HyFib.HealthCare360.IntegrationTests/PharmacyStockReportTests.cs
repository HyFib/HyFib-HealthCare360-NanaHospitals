using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Purchase;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Reports;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stock;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Transfers;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A pharmacy store's stock reports (PH-04) on real stock: medicines received on goods receipts with chosen batches and
/// expiry dates, then the stock of each store, the reorder report, near-expiry stock inside the chosen window and expired
/// stock, as the pharmacist reads them through the API. The stores and medicines are the test's own, so no other test's
/// stock reaches the reports read here.
/// </summary>
public sealed class PharmacyStockReportTests(HospitalServer server)
{
    private const string Reports = "/api/v1/inventory/reports";

    [Fact]
    public async Task A_pharmacy_stores_stock_reorder_near_expiry_and_expired_reports_show_its_own_batches()
    {
        // The demonstration seed has no store keeper account. The hospital administrator holds the store keeper's and the
        // purchase approver's permissions and plays both parts; the pharmacist reads the reports.
        var storeKeeper = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var today = server.Today;
        var suffix = Letters(6);

        var store = await StoreAsync(storeKeeper, $"PH{suffix}", $"Ward pharmacy {suffix}");
        var otherStore = await StoreAsync(storeKeeper, $"PX{suffix}", $"Day-care pharmacy {suffix}");

        // Four medicines, each bought in packs of 10. Adrenaline is vital, ceftriaxone and amoxicillin essential, the
        // vitamin desirable.
        var adrenaline = await MedicineAsync(storeKeeper, $"Adrenaline 1 mg/ml injection {suffix}", VedClass.Vital, "AMP", "BOX", reorderLevel: 50, reorderQuantity: 100, maximum: 200);
        var ceftriaxone = await MedicineAsync(storeKeeper, $"Ceftriaxone 1 g injection {suffix}", VedClass.Essential, "VIAL", "BOX", reorderLevel: 40, reorderQuantity: 50, maximum: 0);
        var amoxicillin = await MedicineAsync(storeKeeper, $"Amoxicillin 500 mg capsule {suffix}", VedClass.Essential, "CAP", "STRIP", reorderLevel: 20, reorderQuantity: 50, maximum: 300);
        var vitamin = await MedicineAsync(storeKeeper, $"Vitamin B complex tablet {suffix}", VedClass.Desirable, "TAB", "STRIP", reorderLevel: 100, reorderQuantity: 200, maximum: 500);
        Guid[] ours = [adrenaline, ceftriaxone, amoxicillin, vitamin];

        // Two months ago the pharmacy received short-dated stock, accepted as such: vitamins that have since expired, and
        // some that expire today, and ceftriaxone that expires in 20 days.
        var vendor = (await storeKeeper.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD");
        await ReceiveAsync(storeKeeper, vendor.Id, store, today.AddDays(-60),
            Line(vitamin, $"VX{suffix}", today.AddDays(-5), packs: 6, rate: 20m, mrp: 30m),
            Line(vitamin, $"VT{suffix}", today, packs: 3, rate: 20m, mrp: 30m),
            Line(ceftriaxone, $"CN{suffix}", today.AddDays(20), packs: 2, rate: 600m, mrp: 800m));

        // Today it receives fresh adrenaline, amoxicillin and vitamins, and ceftriaxone expiring in 60 and 75 days.
        await ReceiveAsync(storeKeeper, vendor.Id, store, today,
            Line(adrenaline, $"AF{suffix}", today.AddDays(400), packs: 3, rate: 500m, mrp: 700m),
            Line(amoxicillin, $"MF{suffix}", today.AddDays(500), packs: 10, rate: 50m, mrp: 80m),
            Line(vitamin, $"VF{suffix}", today.AddDays(300), packs: 5, rate: 20m, mrp: 30m),
            Line(ceftriaxone, $"CE{suffix}", today.AddDays(60), packs: 1, rate: 600m, mrp: 800m),
            Line(ceftriaxone, $"CL{suffix}", today.AddDays(75), packs: 1, rate: 600m, mrp: 800m));

        // ------------------------------------------------------------------ stock per store

        // The store's stock, item by item, in base units: expired stock is on hand but not available, and an item is below
        // its reorder level when what is available is at or under it.
        var stock = (await pharmacist.GetAsync<PagedResult<StockSummaryRow>>($"/api/v1/inventory/stock?storeId={store}&pageSize=200"))
            .Items.Where(r => ours.Contains(r.ItemId)).ToDictionary(r => r.ItemId);
        stock.Count.ShouldBe(4);
        Position(stock[adrenaline]).ShouldBe((30m, 0m, 30m, 0m, today.AddDays(400), 1500m, true));
        Position(stock[ceftriaxone]).ShouldBe((40m, 0m, 40m, 0m, today.AddDays(20), 2400m, true), "at the level counts as below it");
        Position(stock[amoxicillin]).ShouldBe((100m, 0m, 100m, 0m, today.AddDays(500), 500m, false));
        Position(stock[vitamin]).ShouldBe((140m, 0m, 80m, 60m, today.AddDays(-5), 280m, true), "the expired 60 tablets are on hand but not available");

        // The other store holds none of it.
        (await pharmacist.GetAsync<PagedResult<StockSummaryRow>>($"/api/v1/inventory/stock?storeId={otherStore}&pageSize=200"))
            .Items.ShouldNotContain(r => ours.Contains(r.ItemId));

        // ------------------------------------------------------------------ near-expiry and expired stock

        // Near-expiry inside a 60-day window: the batches that expire from today up to the 60th day, soonest first. The
        // batch expiring on day 75, the fresh stock and the batch already expired are not in it.
        var nearExpiry = await pharmacist.GetAsync<ExpiryReport>($"{Reports}/near-expiry?storeId={store}&days=60");
        nearExpiry.AsOf.ShouldBe(today);
        nearExpiry.WithinDays.ShouldBe(60);
        nearExpiry.Batches.Select(b => (b.BatchNumber, b.ItemId, b.ExpiryDate, b.DaysToExpiry, b.Quantity)).ToArray().ShouldBe([
            ($"VT{suffix}", vitamin, today, 0, 30m),
            ($"CN{suffix}", ceftriaxone, today.AddDays(20), 20, 20m),
            ($"CE{suffix}", ceftriaxone, today.AddDays(60), 60, 10m),
        ]);
        nearExpiry.Batches.ShouldAllBe(b => b.StoreId == store);
        nearExpiry.Batches.Select(b => (b.ValueAtCost, b.ValueAtMrp)).ToArray().ShouldBe([(60m, 90m), (1200m, 1600m), (600m, 800m)]);
        (nearExpiry.BatchCount, nearExpiry.ValueAtCost, nearExpiry.ValueAtMrp).ShouldBe((3, 1860m, 2490m));

        // The default window is 90 days: it takes the batch expiring on day 75 too. The narrowest window is a day.
        var nearExpiryDefault = await pharmacist.GetAsync<ExpiryReport>($"{Reports}/near-expiry?storeId={store}");
        nearExpiryDefault.WithinDays.ShouldBe(InventoryReportService.DefaultNearExpiryDays);
        nearExpiryDefault.Batches.Select(b => b.BatchNumber).ShouldBe([$"VT{suffix}", $"CN{suffix}", $"CE{suffix}", $"CL{suffix}"]);

        // The store overview's card has the same 90 days, at cost and at MRP.
        var overview = await pharmacist.GetAsync<InventorySummary>($"{Reports}/summary?storeId={store}");
        (overview.NearExpiryBatches, overview.NearExpiryValue, overview.NearExpiryValueAtMrp).ShouldBe((4, 2460m, 3290m));

        var nearExpiryNarrowest = await pharmacist.GetAsync<ExpiryReport>($"{Reports}/near-expiry?storeId={store}&days=0");
        nearExpiryNarrowest.WithinDays.ShouldBe(1);
        nearExpiryNarrowest.Batches.Select(b => b.BatchNumber).ShouldBe([$"VT{suffix}"]);

        // Expired: the batch whose expiry day has passed, still holding stock. One that expires today is still usable.
        var expired = await pharmacist.GetAsync<ExpiryReport>($"{Reports}/expired?storeId={store}");
        var expiredBatch = expired.Batches.ShouldHaveSingleItem();
        (expiredBatch.BatchNumber, expiredBatch.ItemId, expiredBatch.ExpiryDate, expiredBatch.DaysToExpiry, expiredBatch.Quantity)
            .ShouldBe(($"VX{suffix}", vitamin, today.AddDays(-5), -5, 60m));
        (expired.BatchCount, expired.ValueAtCost, expired.ValueAtMrp).ShouldBe((1, 120m, 180m));

        // The list's Export is the near-expiry report without what has expired: the same batches, quantities and values, for the
        // pharmacist too. Asked for the pharmacy stores with no store named, it has them as well; left as it was, the report
        // also lists the expired batch.
        var listed = await ReportedAsync(pharmacist, $"storeId={store}&days=60&show=notYetExpired");
        listed.ShouldBe(nearExpiry.Batches.Select(b => (b.BatchNumber, b.Quantity, b.ValueAtCost, b.ValueAtMrp)).ToArray());
        (await ReportedAsync(pharmacist, "storeType=pharmacy&days=60&show=notYetExpired"))
            .Where(b => b.Batch.EndsWith(suffix, StringComparison.Ordinal)).ToArray().ShouldBe(listed);
        (await ReportedAsync(pharmacist, $"storeId={store}&days=60")).Select(b => b.Batch).ShouldBe([$"VX{suffix}", $"VT{suffix}", $"CN{suffix}", $"CE{suffix}"]);
        using (var excel = await pharmacist.SendRawAsync(HttpMethod.Get, $"/api/v1/analytics/reports/near-expiry-stock/export?format=xlsx&storeId={store}&days=60&show=notYetExpired"))
        {
            excel.StatusCode.ShouldBe(HttpStatusCode.OK);
            excel.Content.Headers.ContentType?.MediaType.ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        }

        // The other store has nothing near expiry or expired of ours.
        (await pharmacist.GetAsync<ExpiryReport>($"{Reports}/near-expiry?storeId={otherStore}&days=730")).Batches.ShouldNotContain(b => ours.Contains(b.ItemId));
        (await pharmacist.GetAsync<ExpiryReport>($"{Reports}/expired?storeId={otherStore}")).Batches.ShouldNotContain(b => ours.Contains(b.ItemId));

        // ------------------------------------------------------------------ reorder

        // Reorder: adrenaline (30 available) and the vitamin (80: the expired batch does not count) are under their levels,
        // ceftriaxone (40) is at its level, amoxicillin (100) is above its level. Each is topped up to its maximum (with no
        // maximum, ceftriaxone to its level plus its reorder quantity) in whole packs; vital first, then essential, then
        // desirable.
        var reorder = await ReorderAsync(pharmacist, store, ours);
        reorder.Select(r => (r.ItemId, r.Available, r.OnOrder, r.SuggestedQuantity, r.SuggestedPurchaseUnits, r.LastUnitCost)).ToArray().ShouldBe([
            (adrenaline, 30m, 0m, 170m, 17m, (decimal?)50m),
            (ceftriaxone, 40m, 0m, 50m, 5m, (decimal?)60m),
            (vitamin, 80m, 0m, 420m, 42m, (decimal?)2m),
        ]);

        // The store keeper orders ceftriaxone. A submitted order is not yet on order; once approved, its pack of 10 counts,
        // and 50 is above the level, so ceftriaxone leaves the report.
        var order = await storeKeeper.PostAsync<DocumentCreated>("/api/v1/purchase/orders", new SavePurchaseOrderRequest(
            vendor.Id, store, null, today.AddDays(7), null, "Ceftriaxone for the ward", [new PurchaseOrderLineInput(ceftriaxone, 1m, 0m, 600m, 0m, null)], null));
        await storeKeeper.PostAsync($"/api/v1/purchase/orders/{order.Id}/submit");
        (await ReorderAsync(pharmacist, store, ours)).Select(r => r.ItemId).ShouldBe([adrenaline, ceftriaxone, vitamin]);

        // Someone other than whoever raised the order approves it.
        var approver = await server.SignInAsync(HospitalServer.Users.Admin);
        await approver.PostAsync($"/api/v1/purchase/orders/{order.Id}/approve");
        (await ReorderAsync(pharmacist, store, ours)).Select(r => r.ItemId).ShouldBe([adrenaline, vitamin]);

        // The stock screen's flag follows the same rule: ceftriaxone, now on order, is no longer below its level there either,
        // and the screen filtered to items below reorder lists what the report lists.
        var onOrder = await StockAsync(pharmacist, store, ours);
        (onOrder[ceftriaxone].BelowReorder, onOrder[ceftriaxone].OnOrder).ShouldBe((false, 10m));
        (await BelowReorderAsync(pharmacist, store, ours)).ShouldBe([adrenaline, vitamin], ignoreOrder: true);

        // A recalled batch is blocked: its stock is on hand but not usable, so amoxicillin falls under its level on the
        // screen and in the report alike.
        var recalled = (await storeKeeper.GetAsync<List<BatchStock>>($"/api/v1/inventory/stock/batches?storeId={store}&itemId={amoxicillin}")).Single();
        await storeKeeper.PostAsync($"/api/v1/inventory/stock/batches/{recalled.BatchId}/block", new BlockBatchRequest("Manufacturer's recall of the batch"));
        var blocked = await StockAsync(pharmacist, store, ours);
        (blocked[amoxicillin].OnHand, blocked[amoxicillin].Available, blocked[amoxicillin].BlockedQuantity, blocked[amoxicillin].BelowReorder)
            .ShouldBe((100m, 0m, 100m, true));
        (await ReorderAsync(pharmacist, store, ours)).Select(r => r.ItemId).ShouldBe([adrenaline, amoxicillin, vitamin]);
        (await BelowReorderAsync(pharmacist, store, ours)).ShouldBe([adrenaline, amoxicillin, vitamin], ignoreOrder: true);
        await storeKeeper.PostAsync($"/api/v1/inventory/stock/batches/{recalled.BatchId}/unblock", new UnblockBatchRequest(null));

        // A store holding none of them lists all four below reorder, as its report does, though it has no stock rows.
        (await BelowReorderAsync(pharmacist, otherStore, ours)).ShouldBe([adrenaline, amoxicillin, ceftriaxone, vitamin], ignoreOrder: true);

        // In the other store, which holds none of them, all four are due at their full top-up; the order is for the first
        // store, so it does not count there.
        (await ReorderAsync(pharmacist, otherStore, ours)).Select(r => (r.ItemId, r.Available, r.OnOrder, r.SuggestedQuantity)).ToArray().ShouldBe([
            (adrenaline, 0m, 0m, 200m),
            (amoxicillin, 0m, 0m, 300m),
            (ceftriaxone, 0m, 0m, 90m),
            (vitamin, 0m, 0m, 500m),
        ]);

        // One click turns the store's report into a requisition, for the suggested packs.
        var requisition = await storeKeeper.PostAsync<DocumentCreated>($"/api/v1/purchase/requisitions/from-reorder?storeId={store}");
        var lines = (await storeKeeper.GetAsync<RequisitionDetail>($"/api/v1/purchase/requisitions/{requisition.Id}")).Lines;
        lines.Where(l => ours.Contains(l.ItemId)).Select(l => (l.ItemId, l.Quantity)).ToArray().ShouldBe([(adrenaline, 17m), (vitamin, 42m)], ignoreOrder: true);
    }

    [Fact]
    public async Task The_stock_ledger_adds_up_everything_its_filters_match_and_downloads_the_same_movements()
    {
        const string ledger = "/api/v1/inventory/stock/ledger";
        var storeKeeper = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var today = server.Today;
        var suffix = Letters(6);
        var store = await StoreAsync(storeKeeper, $"PL{suffix}", $"Ledger pharmacy {suffix}");
        var ward = await StoreAsync(storeKeeper, $"PW{suffix}", $"Ward stock {suffix}");
        var vitamin = await MedicineAsync(storeKeeper, $"Vitamin C tablet {suffix}", VedClass.Desirable, "TAB", "STRIP", reorderLevel: 0, reorderQuantity: 0, maximum: 0);
        var antacid = await MedicineAsync(storeKeeper, $"Antacid tablet {suffix}", VedClass.Desirable, "TAB", "STRIP", reorderLevel: 0, reorderQuantity: 0, maximum: 0);
        var vendor = (await storeKeeper.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD");
        await ReceiveAsync(storeKeeper, vendor.Id, store, today,
            Line(vitamin, $"LA{suffix}", today.AddDays(200), packs: 3, rate: 20m, mrp: 60m),
            Line(vitamin, $"LB{suffix}", today.AddDays(400), packs: 2, rate: 40m, mrp: 60m),
            Line(antacid, $"LC{suffix}", today.AddDays(400), packs: 1, rate: 10m, mrp: 30m));
        await storeKeeper.PostAsync("/api/v1/inventory/transfers", new DispatchTransferRequest(store, ward, null, [new TransferLineInput(vitamin, 10m, null)]));

        // One item: 30 tablets at 2.00 and 20 at 4.00 came in, and 10 of the first went to the ward.
        var one = await pharmacist.GetAsync<LedgerTotals>($"{ledger}/totals?storeId={store}&itemId={vitamin}");
        one.ShouldBe(new LedgerTotals(3, 1, 50m, 10m, 140m, 20m));

        // The whole store, one batch, one kind of movement, and a day with none.
        (await pharmacist.GetAsync<LedgerTotals>($"{ledger}/totals?storeId={store}")).ShouldBe(new LedgerTotals(4, 2, 60m, 10m, 150m, 20m));
        (await pharmacist.GetAsync<LedgerTotals>($"{ledger}/totals?storeId={store}&search=lb{suffix}")).ShouldBe(new LedgerTotals(1, 1, 20m, 0m, 80m, 0m));
        (await pharmacist.GetAsync<LedgerTotals>($"{ledger}/totals?storeId={store}&movement=TransferOut")).ShouldBe(new LedgerTotals(1, 1, 0m, 10m, 0m, 20m));
        var before = today.AddDays(-3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        (await pharmacist.GetAsync<LedgerTotals>($"{ledger}/totals?storeId={store}&from={before}&to={before}")).ShouldBe(new LedgerTotals(0, 0, 0m, 0m, 0m, 0m));

        // The file has every movement of the item and the same totals.
        using var file = await pharmacist.SendRawAsync(HttpMethod.Get, $"{ledger}/export?storeId={store}&itemId={vitamin}");
        file.StatusCode.ShouldBe(HttpStatusCode.OK);
        file.Content.Headers.ContentType?.MediaType.ShouldBe("text/csv");
        var lines = (await file.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        lines.Length.ShouldBe(5);
        lines[^2].ShouldContain($"LA{suffix}");
        lines[^2].ShouldContain($"Transfer out,Ward stock {suffix},,10,40,2.00,,20.00,");
        lines[^1].ShouldBe("Total,,,,,,,,,50,10,,,140.00,20.00,,,");

        // A year at a time.
        using var tooLong = await pharmacist.SendRawAsync(HttpMethod.Get, $"{ledger}/export?from=2024-01-01&to=2026-01-01");
        tooLong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---------------------------------------------------------------------- steps

    /// <summary>Store keeper: opens a pharmacy store of the signed-in facility.</summary>
    private static async Task<Guid> StoreAsync(ApiClient storeKeeper, string code, string name) =>
        (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/stores", new SaveStoreRequest(code, name, StoreType.Pharmacy, null, null, null, true, null)))
        .GetProperty("id").GetGuid();

    /// <summary>Store keeper: adds a Schedule H medicine, counted in its base unit and bought in packs of 10.</summary>
    private static async Task<Guid> MedicineAsync(
        ApiClient storeKeeper, string name, VedClass ved, string baseUnit, string purchaseUnit, decimal reorderLevel, decimal reorderQuantity, decimal maximum) =>
        (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: name, GenericName: null, BrandName: null, Type: ItemType.Drug, CategoryId: null, Strength: null,
            DosageForm: null, PackSize: $"{purchaseUnit} of 10", BaseUnit: baseUnit, PurchaseUnit: purchaseUnit, PurchaseUnitFactor: 10, HsnCode: null,
            GstRate: 5m, Schedule: DrugSchedule.H, IsControlled: false, IsColdChain: false, VedClass: ved, ReorderLevel: reorderLevel,
            ReorderQuantity: reorderQuantity, MinimumStock: 0, MaximumStock: maximum, Manufacturer: null, Barcode: null, IsActive: true, Version: null)))
        .GetProperty("id").GetGuid();

    /// <summary>A received line: packs of 10 at a rate and MRP per pack; short-dated stock is accepted knowingly.</summary>
    private static GoodsReceiptLineInput Line(Guid itemId, string batch, DateOnly expiry, decimal packs, decimal rate, decimal mrp) =>
        new(itemId, null, batch, null, expiry, packs, 0m, rate, mrp, 0m, null, AcceptShortExpiry: true);

    /// <summary>Store keeper: receives a vendor invoice into the store on a day; someone else approves it into stock.</summary>
    private async Task ReceiveAsync(ApiClient storeKeeper, Guid vendorId, Guid storeId, DateOnly receivedOn, params GoodsReceiptLineInput[] lines) =>
        await GoodsReceipts.IntoStockAsync(server, storeKeeper, new CreateGoodsReceiptRequest(
            vendorId, storeId, null, $"INV-{Letters(10)}", receivedOn, receivedOn, null, lines, SendForApproval: true));

    /// <summary>On hand, reserved, available, expired, nearest expiry, value at cost and the below-reorder flag of a stock row.</summary>
    private static (decimal, decimal, decimal, decimal, DateOnly, decimal, bool) Position(StockSummaryRow row) =>
        (row.OnHand, row.Reserved, row.Available, row.ExpiredQuantity, row.NearestExpiry.ShouldNotBeNull(), row.ValueAtCost, row.BelowReorder);

    /// <summary>The store's stock rows of the test's own medicines.</summary>
    private static async Task<Dictionary<Guid, StockSummaryRow>> StockAsync(ApiClient pharmacist, Guid storeId, Guid[] ours) =>
        (await pharmacist.GetAsync<PagedResult<StockSummaryRow>>($"/api/v1/inventory/stock?storeId={storeId}&pageSize=200"))
        .Items.Where(r => ours.Contains(r.ItemId)).ToDictionary(r => r.ItemId);

    /// <summary>The stock screen filtered to items below reorder, cut down to the test's own medicines.</summary>
    private static async Task<List<Guid>> BelowReorderAsync(ApiClient pharmacist, Guid storeId, Guid[] ours)
    {
        var rows = (await pharmacist.GetAsync<PagedResult<StockSummaryRow>>($"/api/v1/inventory/stock?storeId={storeId}&belowReorder=true&pageSize=200"))
            .Items.Where(r => ours.Contains(r.ItemId)).ToList();
        rows.ShouldAllBe(r => r.BelowReorder);
        return rows.Select(r => r.ItemId).ToList();
    }

    /// <summary>The store's reorder report, cut down to the test's own medicines (every active item has a row in a store without it).</summary>
    private static async Task<List<ReorderRow>> ReorderAsync(ApiClient pharmacist, Guid storeId, Guid[] ours) =>
        (await pharmacist.GetAsync<List<ReorderRow>>($"{Reports}/reorder?storeId={storeId}")).Where(r => ours.Contains(r.ItemId)).ToList();

    /// <summary>The rows of the near-expiry report as its export writes them: batch, quantity, value at cost and value at MRP.</summary>
    private static async Task<(string Batch, decimal Quantity, decimal Cost, decimal Mrp)[]> ReportedAsync(ApiClient client, string inputs)
    {
        var report = await client.GetAsync<JsonElement>($"/api/v1/analytics/reports/near-expiry-stock/run?{inputs}&pageSize=500");
        var columns = report.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()).ToList();
        return report.GetProperty("rows").EnumerateArray()
            .Select(r => (
                r[columns.IndexOf("batch")].GetString()!, r[columns.IndexOf("quantity")].GetDecimal(),
                r[columns.IndexOf("valueAtCost")].GetDecimal(), r[columns.IndexOf("valueAtMrp")].GetDecimal()))
            .ToArray();
    }

    private static string Letters(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('A' + Random.Shared.Next(26)))]);
}
