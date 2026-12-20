using System.Text.Json;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Purchase;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The pharmacy converts a purchase order into a purchase entry (a goods receipt against the order): the orders ready to
/// convert are listed together, one order line can come in two batches on one supplier invoice, and the order's page lists
/// the purchase entries made from it.
/// </summary>
public sealed class PurchaseOrderConversionTests(HospitalServer server)
{
    private const string Orders = "/api/v1/purchase/orders";

    [Fact]
    public async Task An_approved_order_is_ready_to_convert_and_one_line_can_come_in_two_batches()
    {
        // The hospital administrator holds the store keeper's permissions and raises the order; the administrator who set
        // the hospital up approves it and, as the second person, posts the purchase entry.
        var storeKeeper = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var approver = await server.SignInAsync(HospitalServer.Users.Admin);
        var today = server.Today;
        var suffix = Letters(6);
        var store = (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/stores",
            new SaveStoreRequest($"PC{suffix}", $"Main pharmacy {suffix}", StoreType.Pharmacy, null, null, null, true, null))).GetProperty("id").GetGuid();
        var paracetamol = await MedicineAsync(storeKeeper, $"Paracetamol 500 mg tablet {suffix}");
        var pantoprazole = await MedicineAsync(storeKeeper, $"Pantoprazole 40 mg tablet {suffix}");
        var vendor = (await storeKeeper.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD");

        // Two orders into the store: one approved, one still a draft.
        var approved = await OrderAsync(storeKeeper, vendor.Id, store, [
            new PurchaseOrderLineInput(paracetamol, 10m, 1m, 20m, 0m, null),
            new PurchaseOrderLineInput(pantoprazole, 5m, 0m, 50m, 0m, null),
        ]);
        await storeKeeper.PostAsync($"{Orders}/{approved}/submit");
        await approver.PostAsync($"{Orders}/{approved}/approve");
        var draft = await OrderAsync(storeKeeper, vendor.Id, store, [new PurchaseOrderLineInput(paracetamol, 3m, 0m, 20m, 0m, null)]);

        // Ready to convert lists the approved order and not the draft.
        var ready = await ReadyAsync(storeKeeper, store);
        ready.ShouldContain(approved);
        ready.ShouldNotContain(draft);

        // The supplier invoices paracetamol in two batches (6 + 4 packs, the free pack with the first) and three of the
        // five packs of pantoprazole: one purchase entry, three lines, two of them on the same order line.
        var order = await storeKeeper.GetAsync<PurchaseOrderDetail>($"{Orders}/{approved}");
        var paracetamolLine = order.Lines.Single(l => l.ItemId == paracetamol).Id;
        var pantoprazoleLine = order.Lines.Single(l => l.ItemId == pantoprazole).Id;
        var invoice = $"INV-{Letters(10)}";
        var entry = await GoodsReceipts.IntoStockAsync(server, storeKeeper, new CreateGoodsReceiptRequest(
            vendor.Id, store, approved, invoice, today, today, null,
            [
                Line(paracetamol, paracetamolLine, $"PA{suffix}", today.AddDays(400), packs: 6m, free: 1m, rate: 20m, mrp: 30m),
                Line(paracetamol, paracetamolLine, $"PB{suffix}", today.AddDays(500), packs: 4m, free: 0m, rate: 20m, mrp: 30m),
                Line(pantoprazole, pantoprazoleLine, $"PN{suffix}", today.AddDays(450), packs: 3m, free: 0m, rate: 50m, mrp: 80m),
            ],
            SendForApproval: true));

        // Paracetamol is received in full across both batches; pantoprazole is partly received, so the order is partly
        // received and still ready to convert for the balance.
        order = await storeKeeper.GetAsync<PurchaseOrderDetail>($"{Orders}/{approved}");
        order.Status.ShouldBe(PurchaseOrderStatus.PartiallyReceived);
        order.Lines.Single(l => l.Id == paracetamolLine).PendingQuantity.ShouldBe(0m);
        order.Lines.Single(l => l.Id == paracetamolLine).ReceivedFreeQuantity.ShouldBe(1m);
        order.Lines.Single(l => l.Id == pantoprazoleLine).PendingQuantity.ShouldBe(2m);
        (await ReadyAsync(storeKeeper, store)).ShouldContain(approved);

        // The order's purchase entries: this one only.
        var entries = await storeKeeper.GetAsync<PagedResult<GoodsReceiptListItem>>($"{GoodsReceipts.Path}?purchaseOrderId={approved}");
        var listed = entries.Items.ShouldHaveSingleItem();
        (listed.Id, listed.VendorInvoiceNumber, listed.Status, listed.PurchaseOrderId).ShouldBe((entry.Id, invoice, GoodsReceiptStatus.Posted, (Guid?)approved));
        (await storeKeeper.GetAsync<PagedResult<GoodsReceiptListItem>>($"{GoodsReceipts.Path}?purchaseOrderId={draft}")).Items.ShouldBeEmpty();

        // The balance comes on a second invoice; the order closes and is no longer ready to convert.
        await GoodsReceipts.IntoStockAsync(server, storeKeeper, new CreateGoodsReceiptRequest(
            vendor.Id, store, approved, $"INV-{Letters(10)}", today, today, null,
            [Line(pantoprazole, pantoprazoleLine, $"PM{suffix}", today.AddDays(450), packs: 2m, free: 0m, rate: 50m, mrp: 80m)],
            SendForApproval: true));
        (await storeKeeper.GetAsync<PurchaseOrderDetail>($"{Orders}/{approved}")).Status.ShouldBe(PurchaseOrderStatus.Closed);
        (await ReadyAsync(storeKeeper, store)).ShouldNotContain(approved);
        (await storeKeeper.GetAsync<PagedResult<GoodsReceiptListItem>>($"{GoodsReceipts.Path}?purchaseOrderId={approved}")).Items.Count.ShouldBe(2);
    }

    private static async Task<Guid> OrderAsync(ApiClient storeKeeper, Guid vendorId, Guid storeId, PurchaseOrderLineInput[] lines) =>
        (await storeKeeper.PostAsync<DocumentCreated>(Orders, new SavePurchaseOrderRequest(vendorId, storeId, null, null, null, "For the pharmacy", lines, null))).Id;

    private static async Task<List<Guid>> ReadyAsync(ApiClient reader, Guid storeId) =>
        (await reader.GetAsync<PagedResult<PurchaseOrderListItem>>($"{Orders}?receivable=true&storeId={storeId}&pageSize=100"))
        .Items.Select(o => o.Id).ToList();

    /// <summary>Store keeper: adds a Schedule H medicine, counted in tablets and bought in strips of 10.</summary>
    private static async Task<Guid> MedicineAsync(ApiClient storeKeeper, string name) =>
        (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: name, GenericName: null, BrandName: null, Type: ItemType.Drug, CategoryId: null, Strength: null,
            DosageForm: null, PackSize: "STRIP of 10", BaseUnit: "TAB", PurchaseUnit: "STRIP", PurchaseUnitFactor: 10, HsnCode: null,
            GstRate: 5m, Schedule: DrugSchedule.H, IsControlled: false, IsColdChain: false, VedClass: VedClass.Essential, ReorderLevel: 0,
            ReorderQuantity: 0, MinimumStock: 0, MaximumStock: 0, Manufacturer: null, Barcode: null, IsActive: true, Version: null)))
        .GetProperty("id").GetGuid();

    private static GoodsReceiptLineInput Line(Guid itemId, Guid orderLineId, string batch, DateOnly expiry, decimal packs, decimal free, decimal rate, decimal mrp) =>
        new(itemId, orderLineId, batch, null, expiry, packs, free, rate, mrp, 0m, null, AcceptShortExpiry: false);

    private static string Letters(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('A' + Random.Shared.Next(26)))]);
}
