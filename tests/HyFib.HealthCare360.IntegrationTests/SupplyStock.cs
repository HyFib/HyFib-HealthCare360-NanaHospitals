using System.Text.Json;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Stock for a supply-chain test of its own: a new store (so no other test's count or stock stands in its way), a new
/// medicine, and goods received into the store from a seeded supplier through a goods receipt someone else posts.
/// </summary>
internal static class SupplyStock
{
    public static async Task<Guid> NewStoreAsync(ApiClient admin, string name) =>
        (await admin.PostAsync<JsonElement>("/api/v1/inventory/stores",
            new SaveStoreRequest($"T{Letters(7)}", $"{name} {Letters(4)}", StoreType.Pharmacy, null, null, null, true, null)))
        .GetProperty("id").GetGuid();

    public static async Task<Guid> NewMedicineAsync(ApiClient admin, string name, bool coldChain = false) =>
        (await admin.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: $"{name} {Letters(6)}", GenericName: name, BrandName: null, Type: ItemType.Drug, CategoryId: null,
            Strength: null, DosageForm: "Injection", PackSize: "1 vial", BaseUnit: "VIAL", PurchaseUnit: "VIAL", PurchaseUnitFactor: 1, HsnCode: "300490",
            GstRate: 5m, Schedule: DrugSchedule.H, IsControlled: false, IsColdChain: coldChain, VedClass: VedClass.Essential, ReorderLevel: 0,
            ReorderQuantity: 0, MinimumStock: 0, MaximumStock: 0, Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null)))
        .GetProperty("id").GetGuid();

    public static async Task<Guid> VendorAsync(ApiClient api, string code) =>
        (await api.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == code).Id;

    /// <summary>A goods receipt of the lot from the supplier, entered by <paramref name="store"/> and posted by someone else.</summary>
    public static async Task<GoodsReceiptCreated> ReceiveAsync(
        HospitalServer server, ApiClient store, Guid storeId, Guid itemId, Guid vendorId, string lot, decimal units, decimal mrp = 120m)
    {
        var today = server.Today;
        return await GoodsReceipts.IntoStockAsync(server, store, new CreateGoodsReceiptRequest(
            vendorId, storeId, null, $"INV-{Letters(10)}", today, today, null,
            [new GoodsReceiptLineInput(itemId, null, lot, null, today.AddYears(2), units, 0m, 80m, mrp, 0m, null, AcceptShortExpiry: false)],
            SendForApproval: true));
    }

    /// <summary>The item's batch rows in the store as the database keeps them.</summary>
    public static async Task<List<StockBatch>> BatchesAsync(HospitalServer server, Guid storeId, Guid itemId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<StockBatch>().IgnoreQueryFilters().AsNoTracking()
            .Where(b => b.StoreId == storeId && b.ItemId == itemId).OrderBy(b => b.CreatedAt).ToListAsync(TestContext.Current.CancellationToken);
    }

    public static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))));
}
