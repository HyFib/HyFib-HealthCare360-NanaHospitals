using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Adjustments;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stock;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Transfers;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The same lot bought from two suppliers is two batch rows (SC-7), and on the shelf one lot. The batch list and the count
/// sheet name each row's supplier; an issue pinned to one row (a scanned strip, a picked batch) takes what that row lacks
/// from the lot's other row; and a recall of the lot holds every row of it. Before, a scan was refused "insufficient
/// (batch X)" while the other supplier's row had the stock, the count sheet showed two lines alike, and a recall held one
/// row while the other stayed issuable.
/// </summary>
public sealed class SplitLotTests(HospitalServer server)
{
    [Fact]
    public async Task A_lot_from_two_suppliers_is_told_apart_issued_and_recalled_as_one_lot()
    {
        var administrator = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var store = await SupplyStock.NewStoreAsync(administrator, "Split lot store");
        var ward = await SupplyStock.NewStoreAsync(administrator, "Split lot ward");
        var item = await SupplyStock.NewMedicineAsync(administrator, "Amoxicillin 500 mg");
        var vendors = (await administrator.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items;
        var (balaji, deccan) = (vendors.Single(v => v.Code == "VEN-SBPD"), vendors.Single(v => v.Code == "VEN-DPD"));
        var lot = $"AX{SupplyStock.Letters(6)}";
        await SupplyStock.ReceiveAsync(server, administrator, store, item, balaji.Id, lot, 10m);
        await SupplyStock.ReceiveAsync(server, administrator, store, item, deccan.Id, lot, 6m);
        var balajis = (await SupplyStock.BatchesAsync(server, store, item)).Single(b => b.VendorId == balaji.Id);

        // The batch list and the count sheet tell the two rows apart by their supplier.
        (await administrator.GetAsync<List<BatchStock>>($"/api/v1/inventory/stock/batches?storeId={store}&itemId={item}"))
            .Select(b => (b.BatchNumber, b.Supplier)).ShouldBe([(lot, balaji.Name), (lot, deccan.Name)], ignoreOrder: true);
        var count = await administrator.PostAsync<JsonElement>("/api/v1/inventory/counts", new StartCountRequest(store, null, null, null));
        var countId = count.GetProperty("id").GetGuid();
        (await administrator.GetAsync<CountDetail>($"/api/v1/inventory/counts/{countId}")).Lines
            .Select(l => (l.BatchNumber, l.Supplier)).ShouldBe([(lot, balaji.Name), (lot, deccan.Name)], ignoreOrder: true);
        await administrator.PostAsync($"/api/v1/inventory/counts/{countId}/cancel");

        // 14 sent on from the lot with Balaji's row picked, as a scan picks one: its 10, and 4 of Deccan's.
        await administrator.PostAsync<JsonElement>("/api/v1/inventory/transfers",
            new DispatchTransferRequest(store, ward, "For the wards", [new TransferLineInput(item, 14m, balajis.Id)]));
        (await SupplyStock.BatchesAsync(server, store, item)).Select(b => (b.VendorId, b.QuantityOnHand))
            .ShouldBe([((Guid?)balaji.Id, 0m), (deccan.Id, 2m)]);

        // A recall of the lot, asked for on Balaji's row (empty by now), holds Deccan's too: a recall is for the whole lot,
        // its empty rows included, without being asked.
        await administrator.PostAsync($"/api/v1/inventory/stock/batches/{balajis.Id}/block", new BlockBatchRequest("Recall notice 31/2026", Recall: true));
        (await SupplyStock.BatchesAsync(server, store, item)).ShouldAllBe(b => b.IsBlocked && b.IsRecalled);
    }

    [Fact]
    public async Task A_recalled_lot_received_again_from_another_supplier_is_held_with_it()
    {
        var administrator = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var store = await SupplyStock.NewStoreAsync(administrator, "Recall store");
        var ward = await SupplyStock.NewStoreAsync(administrator, "Recall ward");
        var item = await SupplyStock.NewMedicineAsync(administrator, "Ondansetron 4 mg");
        var (balaji, deccan) = (await SupplyStock.VendorAsync(administrator, "VEN-SBPD"), await SupplyStock.VendorAsync(administrator, "VEN-DPD"));
        var lot = $"ON{SupplyStock.Letters(6)}";
        await SupplyStock.ReceiveAsync(server, administrator, store, item, balaji, lot, 10m);
        var balajis = (await SupplyStock.BatchesAsync(server, store, item)).Single();

        // The manufacturer recalls the lot.
        await administrator.PostAsync($"/api/v1/inventory/stock/batches/{balajis.Id}/block", new BlockBatchRequest("Recall notice 44/2026", Recall: true));

        // The same lot then comes in from another supplier, its expiry entered otherwise: a row of its own, held with the lot.
        // Before, it was a new row, unheld, and issued.
        var today = server.Today;
        await GoodsReceipts.IntoStockAsync(server, administrator, new CreateGoodsReceiptRequest(
            deccan, store, null, $"INV-{SupplyStock.Letters(10)}", today, today, null,
            [new GoodsReceiptLineInput(item, null, lot, null, today.AddYears(3), 6m, 0m, 80m, 120m, 0m, null, AcceptShortExpiry: false)],
            SendForApproval: true));

        var deccans = (await SupplyStock.BatchesAsync(server, store, item)).Single(b => b.VendorId == deccan);
        (deccans.IsBlocked, deccans.IsRecalled, deccans.BlockReason).ShouldBe((true, true, "Recall notice 44/2026"));
        using var issue = await administrator.SendRawAsync(HttpMethod.Post, "/api/v1/inventory/transfers",
            new DispatchTransferRequest(store, ward, "For the wards", [new TransferLineInput(item, 1m, null)]));
        issue.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, "nothing of a recalled lot is issued");
    }
}
