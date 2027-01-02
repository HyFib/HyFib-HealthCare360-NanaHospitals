using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Purchase;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Platform.Approvals;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A supplier's bill gives the rate and the MRP of a strip, and the same medicine comes in strips of 10, 15 or 20. The size
/// is entered with the line, so the tablets in stock, their cost and their MRP are right whatever the item master says; the
/// second person who posts the receipt sees it; and a line received against an order keeps the order's packs.
/// </summary>
public sealed class PackSizeReceiptTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_strip_of_15_goes_into_stock_as_15_tablets_at_the_strips_price_and_the_checker_is_told()
    {
        var store = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacy = await SupplyStock.NewStoreAsync(store, "Strip pharmacy");
        var vendor = await SupplyStock.VendorAsync(store, "VEN-SBPD");
        // Kept in strips of 10, with an NPPA ceiling of 1.0604 a tablet: 15.91 for a strip of 15, to the paisa.
        var item = await StripsOfTenAsync(store, ceiling: 1.0604m);
        var lot = $"ST{SupplyStock.Letters(6)}";
        var today = server.Today;

        var created = await store.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, new CreateGoodsReceiptRequest(
            vendor, pharmacy, null, $"INV-{SupplyStock.Letters(10)}", today, today, null,
            [
                Line(item, $"{lot}A", today, 4m, 1m, 9m, 15.91m, unitsPerPack: 15m),
                Line(item, $"{lot}B", today, 2m, 0m, 6m, 10m, unitsPerPack: null),
            ],
            SendForApproval: true));

        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var asked = await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{created.ApprovalId}");
        var told = asked.Details.Single(d => d.Label == "Pack size different from the item master").Value;
        told.ShouldContain($"batch {lot}A: STRIP of 15, item master 10");
        told.ShouldNotContain($"{lot}B");
        await GoodsReceipts.ApproveAsync(admin, created.ApprovalId.ShouldNotBeNull());

        var receipt = await store.GetAsync<GoodsReceiptDetail>($"{GoodsReceipts.Path}/{created.Id}");
        receipt.Lines.OrderBy(l => l.BatchNumber).Select(l => (l.UnitsPerPack, l.BaseQuantity, l.UnitCost, l.PurchaseUnit))
            .ShouldBe([(15m, 75m, 0.48m, "STRIP"), (10m, 20m, 0.6m, "STRIP")]);

        // 4 strips and a free one are 75 tablets. Their MRP is the ceiling, not a rounding above it that could not be sold.
        var batches = (await SupplyStock.BatchesAsync(server, pharmacy, item)).OrderBy(b => b.BatchNumber).ToList();
        batches.Select(b => (b.QuantityOnHand, b.PurchaseRate, b.Mrp)).ShouldBe([(75m, 0.48m, 1.0604m), (20m, 0.6m, 1m)]);
    }

    [Fact]
    public async Task A_strip_above_the_ceiling_of_its_own_tablets_is_refused_and_so_is_an_empty_strip()
    {
        var store = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacy = await SupplyStock.NewStoreAsync(store, "Strip pharmacy");
        var vendor = await SupplyStock.VendorAsync(store, "VEN-SBPD");
        var item = await StripsOfTenAsync(store, ceiling: 1.0604m);
        var today = server.Today;

        CreateGoodsReceiptRequest Bill(decimal mrp, decimal units) => new(
            vendor, pharmacy, null, $"INV-{SupplyStock.Letters(10)}", today, today, null,
            [Line(item, "ST1", today, 1m, 0m, 5m, mrp, units)], SendForApproval: false);

        (await RefusedAsync(store, Bill(15.92m, 15m))).ShouldBe((HttpStatusCode.UnprocessableEntity, PriceCeiling.ReceiptCode));
        (await RefusedAsync(store, Bill(15.91m, 0m))).Status.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task What_was_ordered_in_strips_of_10_is_received_in_them()
    {
        var store = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var pharmacy = await SupplyStock.NewStoreAsync(store, "Strip pharmacy");
        var vendor = await SupplyStock.VendorAsync(store, "VEN-SBPD");
        var item = await StripsOfTenAsync(store, ceiling: null);
        var today = server.Today;
        var order = await store.PostAsync<DocumentCreated>("/api/v1/purchase/orders", new SavePurchaseOrderRequest(
            vendor, pharmacy, null, today.AddDays(7), null, null, [new PurchaseOrderLineInput(item, 5m, 0m, 6m, 0m, null)], null));
        await store.PostAsync($"/api/v1/purchase/orders/{order.Id}/submit");
        await admin.PostAsync($"/api/v1/purchase/orders/{order.Id}/approve");
        var ordered = (await store.GetAsync<PurchaseOrderDetail>($"/api/v1/purchase/orders/{order.Id}")).Lines.Single().Id;

        CreateGoodsReceiptRequest Against(decimal? units) => new(
            vendor, pharmacy, order.Id, $"INV-{SupplyStock.Letters(10)}", today, today, null,
            [Line(item, "ST1", today, 5m, 0m, 6m, 12m, units) with { PurchaseOrderLineId = ordered }], SendForApproval: false);

        (await RefusedAsync(store, Against(15m))).ShouldBe((HttpStatusCode.UnprocessableEntity, "grn.pack_differs_from_order"));
        (await store.PostAsync<GoodsReceiptCreated>(GoodsReceipts.Path, Against(10m))).Status.ShouldBe(GoodsReceiptStatus.Draft);
    }

    private static GoodsReceiptLineInput Line(Guid item, string batch, DateOnly today, decimal strips, decimal free, decimal rate, decimal mrp, decimal? unitsPerPack) =>
        new(item, null, batch, null, today.AddYears(2), strips, free, rate, mrp, 0m, 5m, AcceptShortExpiry: false, UnitsPerPack: unitsPerPack);

    private static async Task<Guid> StripsOfTenAsync(ApiClient store, decimal? ceiling) =>
        (await store.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{SupplyStock.Letters(10)}", Name: $"Metformin 500 mg {SupplyStock.Letters(6)}", GenericName: "Metformin", BrandName: null, Type: ItemType.Drug,
            CategoryId: null, Strength: "500 mg", DosageForm: "Tablet", PackSize: "Strip of 10", BaseUnit: "TAB", PurchaseUnit: "STRIP", PurchaseUnitFactor: 10,
            HsnCode: "300490", GstRate: 5m, Schedule: DrugSchedule.H, IsControlled: false, IsColdChain: false, VedClass: VedClass.Essential, ReorderLevel: 0,
            ReorderQuantity: 0, MinimumStock: 0, MaximumStock: 0, Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null,
            CeilingPrice: ceiling, CeilingNotification: ceiling is null ? null : "Test order")))
        .GetProperty("id").GetGuid();

    private static async Task<(HttpStatusCode Status, string? Code)> RefusedAsync(ApiClient api, CreateGoodsReceiptRequest request)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, GoodsReceipts.Path, request);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return (response.StatusCode, problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null);
    }
}
