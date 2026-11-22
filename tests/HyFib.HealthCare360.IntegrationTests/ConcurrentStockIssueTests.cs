using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Indents;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stock;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Transfers;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Stock issued from the same batch by several clients at once: indents issued to a sub-store against their reservations,
/// indents issued to a department (an Issue movement, as consumption), and transfers out, asking for more in total than is on
/// hand. Issues lock the store and item (<c>StockService.LockAsync</c>), so the stock never goes negative, no request is lost
/// to a conflict (every refusal is "not enough stock"), what succeeded is exactly what left the batch, and the ledger's
/// balances follow one another.
/// </summary>
public sealed class ConcurrentStockIssueTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Issues_and_transfers_out_of_one_batch_at_once_never_take_more_than_is_on_hand()
    {
        const decimal onHand = 100m;
        const int subStoreIndents = 4;
        const decimal subStoreQuantity = 15m;
        const int departmentIndents = 2;
        const decimal departmentQuantity = 5m;
        const int transfers = 4;
        const decimal transferQuantity = 25m;
        const decimal reserved = subStoreIndents * subStoreQuantity + departmentIndents * departmentQuantity;

        var store = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var other = await server.SignInAsync(HospitalServer.Users.Admin);
        var central = await StoreAsync(store, "CS");
        var icu = await StoreAsync(store, "ICUS");
        var pharmacy = await StoreAsync(store, "OPPH");
        var department = (await store.GetAsync<List<LookupItem>>("/api/v1/masters/lookups/departments")).Single(d => d.Code == "GM").Id;
        var item = await MedicineAsync(store);
        await ReceiveAsync(store, central, item, onHand);
        var batch = await BatchAsync(store, central, item);
        batch.OnHand.ShouldBe(onHand);

        // Four indents of 15 for the ICU sub-store and two of 5 for a department are raised and approved: 70 of the 100 are
        // reserved for them, leaving 30 for anything else.
        var toSubStore = new List<(Guid Indent, Guid Line)>();
        for (var i = 0; i < subStoreIndents; i++)
        {
            toSubStore.Add(await ApprovedIndentAsync(store, other, central, icu, null, item, subStoreQuantity));
        }

        var toDepartment = new List<(Guid Indent, Guid Line)>();
        for (var i = 0; i < departmentIndents; i++)
        {
            toDepartment.Add(await ApprovedIndentAsync(store, other, central, null, department, item, departmentQuantity));
        }

        // Together: the six indents issued (the transfers of the sub-store's and the department's consumption) and four transfers
        // of 25 dispatched: 170 asked for, 100 on hand, 70 of it reserved, so one transfer of 25 fits in what is left.
        var indentAttempts = toSubStore.Concat(toDepartment).Select(l => (l, Quantity: toSubStore.Contains(l) ? subStoreQuantity : departmentQuantity))
            .Select(x => AttemptAsync(other, $"/api/v1/inventory/indents/{x.l.Indent}/issue", x.Quantity,
                new IssueIndentRequest([new IndentIssueLineInput(x.l.Line, x.Quantity, null)], "Ward nurse", null))).ToList();
        var transferAttempts = Enumerable.Range(0, transfers).Select(_ => AttemptAsync(store, "/api/v1/inventory/transfers", transferQuantity,
            new DispatchTransferRequest(central, pharmacy, null, [new TransferLineInput(item, transferQuantity, null)]))).ToList();
        var indentResults = await Task.WhenAll(indentAttempts);
        var transferResults = await Task.WhenAll(transferAttempts);
        var results = indentResults.Concat(transferResults).ToList();

        // Every indent has its stock reserved, so each is issued. A transfer is made, or refused for want of stock: never a
        // server error, and never a conflict (the lock serialises them; a race lost to the batch's version would be a 409).
        indentResults.ShouldAllBe(r => Made(r.Status), string.Join(", ", indentResults.Select(r => $"{r.Status} {r.Code}")));
        transferResults.ShouldAllBe(r => Made(r.Status) || r.Code == "stock.insufficient",
            string.Join(", ", transferResults.Select(r => $"{r.Status} {r.Code}")));
        transferResults.Count(r => Made(r.Status)).ShouldBe(1, "30 were left unreserved: one transfer of 25 fits");
        var succeeded = results.Where(r => Made(r.Status)).Sum(r => r.Quantity);
        succeeded.ShouldBe(reserved + transferQuantity);

        var after = await BatchAsync(store, central, item);
        after.OnHand.ShouldBe(onHand - succeeded);
        after.OnHand.ShouldBeGreaterThanOrEqualTo(0m);

        // The ledger balances: the receipt, then each outward row takes its quantity off the balance before it, and none is negative.
        var ledger = await LedgerAsync(item, central);
        ledger.ShouldAllBe(l => l.BalanceAfter >= 0m);
        ledger.Select(l => l.BalanceAfter).Distinct().Count().ShouldBe(ledger.Count, "two movements never left the same balance");
        ledger.Count(l => l.MovementType == StockMovementType.Issue).ShouldBe(departmentIndents, "the departments' indents are issues, not transfers");
        var chain = ledger.OrderByDescending(l => l.BalanceAfter).ToList();
        (chain[0].MovementType, chain[0].BalanceAfter).ShouldBe((StockMovementType.Grn, onHand));
        for (var i = 1; i < chain.Count; i++)
        {
            chain[i].Quantity.ShouldBeLessThan(0m);
            (chain[i - 1].BalanceAfter + chain[i].Quantity).ShouldBe(chain[i].BalanceAfter);
        }

        (-ledger.Where(l => l.Quantity < 0m).Sum(l => l.Quantity)).ShouldBe(succeeded);
        chain[^1].BalanceAfter.ShouldBe(after.OnHand);
    }

    private static bool Made(HttpStatusCode status) => (int)status is >= 200 and < 300;

    /// <summary>An indent for the item raised by one user and approved by another, which reserves its quantity.</summary>
    private static async Task<(Guid Indent, Guid Line)> ApprovedIndentAsync(ApiClient raiser, ApiClient approver, Guid from, Guid? to, Guid? department, Guid item, decimal quantity)
    {
        var id = (await raiser.PostAsync<JsonElement>("/api/v1/inventory/indents",
            new CreateIndentRequest(from, to, department, IndentPriority.Routine, null, [new IndentLineInput(item, quantity, null)]))).GetProperty("id").GetGuid();
        await approver.PostAsync($"/api/v1/inventory/indents/{id}/approve", new ApproveIndentRequest(null));
        return (id, (await approver.GetAsync<IndentDetail>($"/api/v1/inventory/indents/{id}")).Lines.Single().Id);
    }

    private static async Task<(decimal Quantity, HttpStatusCode Status, string? Code)> AttemptAsync(ApiClient api, string path, decimal quantity, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        if (response.IsSuccessStatusCode)
        {
            return (quantity, response.StatusCode, null);
        }

        var text = await response.Content.ReadAsStringAsync(Ct);
        using var problem = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
        return (quantity, response.StatusCode,
            problem.RootElement.ValueKind == JsonValueKind.Object && problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null);
    }

    private static async Task<Guid> StoreAsync(ApiClient api, string code) =>
        (await api.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == code).Id;

    private static async Task<Guid> MedicineAsync(ApiClient store) =>
        (await store.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: $"Paracetamol 500 mg Tablet {Letters(6)}", GenericName: "Paracetamol", BrandName: null, Type: ItemType.Drug,
            CategoryId: null, Strength: "500 mg", DosageForm: null, PackSize: null, BaseUnit: "TAB", PurchaseUnit: "TAB", PurchaseUnitFactor: 1, HsnCode: "300490",
            GstRate: 5m, Schedule: DrugSchedule.Otc, IsControlled: false, IsColdChain: false, VedClass: VedClass.Essential, ReorderLevel: 0, ReorderQuantity: 0,
            MinimumStock: 0, MaximumStock: 0, Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null)))
        .GetProperty("id").GetGuid();

    private async Task ReceiveAsync(ApiClient store, Guid storeId, Guid itemId, decimal units)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var vendor = (await store.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD").Id;
        await GoodsReceipts.IntoStockAsync(server, store, new CreateGoodsReceiptRequest(
            vendor, storeId, null, $"INV-{Letters(10)}", today, today, null,
            [new GoodsReceiptLineInput(itemId, null, $"B{Letters(8)}", null, today.AddYears(2), units, 0m, 10m, 20m, 0m, null, AcceptShortExpiry: false)],
            SendForApproval: true));
    }

    private static async Task<BatchStock> BatchAsync(ApiClient api, Guid storeId, Guid itemId) =>
        (await api.GetAsync<List<BatchStock>>($"/api/v1/inventory/stock/batches?storeId={storeId}&itemId={itemId}&includeEmpty=true")).ShouldHaveSingleItem();

    private async Task<List<StockLedgerEntry>> LedgerAsync(Guid itemId, Guid storeId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<StockLedgerEntry>().IgnoreQueryFilters().AsNoTracking()
            .Where(l => l.ItemId == itemId && l.StoreId == storeId).OrderBy(l => l.OccurredAt).ThenBy(l => l.Id).ToListAsync(Ct);
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))));
}
