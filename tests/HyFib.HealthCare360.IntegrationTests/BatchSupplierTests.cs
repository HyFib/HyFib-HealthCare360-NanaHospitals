using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Transfers;
using HyFib.HealthCare360.Modules.SupplyChain.Features.VendorAccounts;
using HyFib.HealthCare360.Platform.Approvals;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A batch keeps the supplier it was bought from (SC-6, SC-7). The same manufacturer's lot bought from two distributors is
/// two batches, each with its own supplier and goods receipt (before, the second receipt topped up the first supplier's
/// batch); and a batch moved by a two-step transfer arrives with its supplier, goods receipt and receipt date (before, it
/// arrived with none, as a one-step transfer did not). A purchase return (debit note) is checked against that supplier, so
/// before, a return to the wrong supplier passed.
/// </summary>
public sealed class BatchSupplierTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_same_lot_from_two_suppliers_is_two_batches_and_a_transfer_carries_its_supplier()
    {
        var administrator = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var central = await SupplyStock.NewStoreAsync(administrator, "Supplier store");
        var ward = await SupplyStock.NewStoreAsync(administrator, "Receiving store");
        var item = await SupplyStock.NewMedicineAsync(administrator, "Pantoprazole 40 mg");
        var (balaji, deccan) = (await SupplyStock.VendorAsync(administrator, "VEN-SBPD"), await SupplyStock.VendorAsync(administrator, "VEN-DPD"));
        var lot = $"PZ{SupplyStock.Letters(6)}";

        var fromBalaji = await SupplyStock.ReceiveAsync(server, administrator, central, item, balaji, lot, 10m);
        var fromDeccan = await SupplyStock.ReceiveAsync(server, administrator, central, item, deccan, lot, 6m);

        var batches = await SupplyStock.BatchesAsync(server, central, item);
        batches.Select(b => (b.BatchNumber, b.VendorId, b.GoodsReceiptId, b.QuantityOnHand))
            .ShouldBe([(lot, (Guid?)balaji, (Guid?)fromBalaji.Id, 10m), (lot, deccan, fromDeccan.Id, 6m)]);
        var deccansBatch = batches[1];

        // Deccan's batch goes to another store in two steps: dispatched by the administrator, received by the pharmacist.
        var transfer = await administrator.PostAsync<JsonElement>("/api/v1/inventory/transfers",
            new DispatchTransferRequest(central, ward, "For the wards", [new TransferLineInput(item, 6m, deccansBatch.Id)]));
        await pharmacist.PostAsync($"/api/v1/inventory/transfers/{transfer.GetProperty("id").GetGuid()}/receive", new ReceiveTransferRequest(null, null));

        var arrived = (await SupplyStock.BatchesAsync(server, ward, item)).ShouldHaveSingleItem();
        (arrived.BatchNumber, arrived.VendorId, arrived.GoodsReceiptId, arrived.ReceivedOn, arrived.QuantityOnHand)
            .ShouldBe((lot, (Guid?)deccan, (Guid?)fromDeccan.Id, deccansBatch.ReceivedOn, 6m));

        // Returned from the receiving store: to Deccan, who sold it, and not to Balaji.
        var toBalaji = new RaiseDebitNoteRequest(balaji, ward, null, null, "Damaged in transit", [new DebitNoteLineInput(arrived.Id, 2m)]);
        using (var wrong = await administrator.SendRawAsync(HttpMethod.Post, "/api/v1/purchase/debit-notes", toBalaji))
        {
            wrong.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            JsonDocument.Parse(await wrong.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString().ShouldBe("debit_note.other_supplier");
        }

        var asked = await administrator.PostAsync<ApprovalRequestDto>("/api/v1/purchase/debit-notes", toBalaji with { VendorId = deccan });
        asked.Status.ShouldBe(ApprovalStatus.Pending);
    }
}
