using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaymentMode = HyFib.HealthCare360.Modules.Pharmacy.Domain.PaymentMode;
using SalePayment = HyFib.HealthCare360.Modules.Pharmacy.Domain.SalePayment;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The server keeps batches in expiry order (PH-01 to PH-03, SRS revision 2.3). On a counter sale, an OP dispensing and an
/// issue to the ward, a batch the screen names is refused while a usable batch of the medicine in the store expires earlier
/// and has stock the issue leaves behind (422 <c>stock.expiry_order</c>, naming it), judged by the line's shelf-life rule.
/// With the pharmacist's reason the later batch goes, and the reason is audited. Before this, the server took any batch the
/// screen named, so a screen that picked batches out of order went unnoticed.
/// </summary>
public sealed class BatchExpiryOrderTests(HospitalServer server)
{
    private const string Reason = "The patient asked for the strip from the box already opened";
    private const decimal Mrp = 30m;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_counter_sale_of_a_later_batch_is_refused_while_an_earlier_one_has_stock_and_goes_with_a_reason_audited()
    {
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var store = await StoreAsync(storeKeeper, "OPPH");
        var item = await TabletAsync(storeKeeper);
        var earlier = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddDays(200), 5m);
        var later = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddYears(2), 5m);
        const string path = "/api/v1/pharmacy/sales/counter";

        // Naming the later batch is refused, naming the earlier one and what it has left; nothing moves.
        ShouldName(await RefusedAsync(pharmacist, path, Sale(store, new CounterSaleLine(item, 1m, later.BatchId))), item, later, earlier, 5m);
        (await AvailableAsync(pharmacist, store, item, earlier, later)).ShouldBe((5m, 5m));

        // With the reason it goes, and the reason is audited against the batch given, with the batch passed over.
        await pharmacist.PostAsync<PharmacySaleCreated>(path, Sale(store, new CounterSaleLine(item, 1m, later.BatchId, Reason)));
        var audit = (await AuditsAsync(later.BatchId)).ShouldHaveSingleItem();
        audit.Severity.ShouldBe(AuditSeverity.Warning);
        audit.Summary.ShouldNotBeNull().ShouldContain(Reason);
        audit.Summary.ShouldContain(earlier.BatchNumber);

        // The earlier batch needs no reason; nor does the later one in a sale that takes what the earlier one has left,
        // whichever line comes first, nor once nothing earlier is left.
        await pharmacist.PostAsync<PharmacySaleCreated>(path, Sale(store, new CounterSaleLine(item, 1m, earlier.BatchId)));
        await pharmacist.PostAsync<PharmacySaleCreated>(path, Sale(store, new CounterSaleLine(item, 1m, later.BatchId), new CounterSaleLine(item, 4m, earlier.BatchId)));
        await pharmacist.PostAsync<PharmacySaleCreated>(path, Sale(store, new CounterSaleLine(item, 1m, later.BatchId)));
        (await AvailableAsync(pharmacist, store, item, earlier, later)).ShouldBe((0m, 2m));
        (await AuditsAsync(later.BatchId)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task On_dispensing_a_later_batch_is_refused_for_an_earlier_one_that_lasts_the_course_and_not_for_one_that_does_not()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var store = await StoreAsync(storeKeeper, "OPPH");
        var name = $"Cetirizine 10 mg Tablet {Letters(6)}";
        var item = await TabletAsync(storeKeeper, name, "Cetirizine", "10 mg");

        // Three batches: one expiring in 10 days, before the 15-day course ends; one in 200 days; one in two years.
        var shortDated = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddDays(10), 10m);
        var earlier = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddDays(200), 10m);
        var later = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddYears(2), 10m);
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;
        var signed = await SignedAsync(doctor, patient, new PrescriptionItemRequest(
            item, name, "Cetirizine", "10 mg", "Tablet", "Oral", "1 tablet", DoseFrequency.OD, null, null, 15, 15m, null, false, null));
        var listed = (await pharmacist.GetAsync<PagedResult<QueueListItem>>($"/api/v1/pharmacy/queue?search={signed.PrescriptionNumber}")).Items.ShouldHaveSingleItem();
        var entry = await pharmacist.GetAsync<QueueEntryDetail>($"/api/v1/pharmacy/queue/{listed.Id}?storeId={store}");
        var line = entry.Lines.ShouldHaveSingleItem();
        var path = $"/api/v1/pharmacy/queue/{entry.Id}/dispense";
        DispenseRequest Dispense(Guid batchId, string? reason = null) => new(
            store, [new DispenseLineRequest(line.Id, item, 1m, batchId, null, false, LaterBatchReason: reason)], null, 0m,
            [new SalePayment(PaymentMode.Cash, Mrp, null)], false);

        // The later batch is refused for the earlier one, which lasts the course; the batch that does not last it is not named.
        ShouldName(await RefusedAsync(pharmacist, path, Dispense(later.BatchId)), item, later, earlier, 10m);

        // With the reason it goes, audited. The earlier batch goes without one, though the short-dated batch expires before it.
        await pharmacist.PostAsync<PharmacySaleCreated>(path, Dispense(later.BatchId, Reason));
        (await AuditsAsync(later.BatchId)).ShouldHaveSingleItem().Summary.ShouldNotBeNull().ShouldContain(Reason);
        await pharmacist.PostAsync<PharmacySaleCreated>(path, Dispense(earlier.BatchId));
        (await AuditsAsync(earlier.BatchId)).ShouldBeEmpty();
        (await AvailableAsync(pharmacist, store, item, shortDated, earlier)).ShouldBe((10m, 9m));
    }

    [Fact]
    public async Task An_issue_to_the_ward_of_a_later_batch_is_refused_while_an_earlier_one_has_stock_and_goes_with_a_reason_audited()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var store = await StoreAsync(storeKeeper, "IPPH");
        var item = await TabletAsync(storeKeeper);
        var earlier = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddDays(200), 5m);
        var later = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddYears(2), 5m);
        const string path = "/api/v1/pharmacy/ip-issues";
        IpIssueRequest Issue(string? reason = null) => new(
            store, null, null, patient.Id, stay.Id, null, [new IpIssueLineInput(item, 1m, later.BatchId, null, null, null, false, LaterBatchReason: reason)],
            ConfirmControlledDrugs: false);

        ShouldName(await RefusedAsync(pharmacist, path, Issue()), item, later, earlier, 5m);
        (await AvailableAsync(pharmacist, store, item, earlier, later)).ShouldBe((5m, 5m));

        await pharmacist.PostAsync<IpIssueCreated>(path, Issue(Reason));
        (await AuditsAsync(later.BatchId)).ShouldHaveSingleItem().Summary.ShouldNotBeNull().ShouldContain(Reason);
        (await AvailableAsync(pharmacist, store, item, earlier, later)).ShouldBe((5m, 4m));
    }

    /// <summary>The refusal names the line's item and batch, and the earlier batch with what it has left, in data and in words.</summary>
    private static void ShouldName(JsonElement problem, Guid item, BatchStock named, BatchStock earlier, decimal left)
    {
        problem.GetProperty("code").GetString().ShouldBe("stock.expiry_order");
        var refused = problem.GetProperty("data").EnumerateArray().ShouldHaveSingleItem();
        (refused.GetProperty("itemId").GetGuid(), refused.GetProperty("batchId").GetGuid(), refused.GetProperty("batchNumber").GetString())
            .ShouldBe((item, named.BatchId, named.BatchNumber));
        (refused.GetProperty("earlierBatchId").GetGuid(), refused.GetProperty("earlierBatchNumber").GetString(),
                refused.GetProperty("earlierExpiryDate").GetString(), refused.GetProperty("earlierAvailable").GetDecimal())
            .ShouldBe((earlier.BatchId, earlier.BatchNumber, earlier.ExpiryDate!.Value.ToString("yyyy-MM-dd"), left));
        var words = problem.GetProperty("detail").GetString().ShouldNotBeNull();
        words.ShouldContain(named.BatchNumber);
        words.ShouldContain(earlier.BatchNumber);
    }

    /// <summary>Posts and is refused as unprocessable; the problem.</summary>
    private static async Task<JsonElement> RefusedAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
    }

    /// <summary>A walk-in sale of the lines, paid in cash at the MRP.</summary>
    private static CounterSaleRequest Sale(Guid store, params CounterSaleLine[] lines) => new(
        store, null, "Walk-in customer", null, null, lines, 0m, [new SalePayment(PaymentMode.Cash, lines.Sum(l => l.Quantity) * Mrp, null)], false);

    private static async Task<Guid> StoreAsync(ApiClient api, string code) =>
        (await api.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == code).Id;

    /// <summary>An over-the-counter tablet of the test's own, counted and bought by the tablet, carrying GST at 5%.</summary>
    private static async Task<Guid> TabletAsync(ApiClient storeKeeper, string? name = null, string generic = "Paracetamol", string strength = "500 mg") =>
        (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: name ?? $"{generic} {strength} Tablet {Letters(6)}", GenericName: generic, BrandName: null, Type: ItemType.Drug,
            CategoryId: null, Strength: strength, DosageForm: "Tablet", PackSize: "Strip of 10", BaseUnit: "TAB", PurchaseUnit: "TAB", PurchaseUnitFactor: 1,
            HsnCode: "300490", GstRate: 5m, Schedule: DrugSchedule.Otc, IsControlled: false, IsColdChain: false, VedClass: VedClass.Essential,
            ReorderLevel: 0, ReorderQuantity: 0, MinimumStock: 0, MaximumStock: 0, Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null)))
        .GetProperty("id").GetGuid();

    /// <summary>A goods receipt of one new batch expiring on <paramref name="expiry"/>, approved into stock by someone else; the batch.</summary>
    private async Task<BatchStock> ReceiveAsync(ApiClient storeKeeper, ApiClient pharmacist, Guid store, Guid item, DateOnly expiry, decimal units)
    {
        var vendor = (await storeKeeper.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD");
        var today = server.Today;
        var lot = $"EXO{Letters(8)}";
        await GoodsReceipts.IntoStockAsync(server, storeKeeper, new CreateGoodsReceiptRequest(
            vendor.Id, store, null, $"INV-{Letters(10)}", today, today, null,
            [new GoodsReceiptLineInput(item, null, lot, null, expiry, units, 0m, Mrp / 2, Mrp, 0m, null, AcceptShortExpiry: expiry < today.AddDays(GoodsReceiptLine.ShortExpiryDays))],
            SendForApproval: true));
        return (await pharmacist.GetAsync<List<BatchStock>>($"/api/v1/pharmacy/stock/batches?storeId={store}&itemId={item}")).Single(b => b.BatchNumber == lot);
    }

    /// <summary>What the two batches have available now (an emptied batch is not listed: nothing).</summary>
    private static async Task<(decimal First, decimal Second)> AvailableAsync(ApiClient pharmacist, Guid store, Guid item, BatchStock first, BatchStock second)
    {
        var batches = await pharmacist.GetAsync<List<BatchStock>>($"/api/v1/pharmacy/stock/batches?storeId={store}&itemId={item}");
        decimal Of(BatchStock batch) => batches.SingleOrDefault(b => b.BatchId == batch.BatchId)?.Available ?? 0m;
        return (Of(first), Of(second));
    }

    /// <summary>An out-patient e-prescription of the one line, signed by the doctor.</summary>
    private static async Task<PrescriptionDto> SignedAsync(ApiClient doctor, Guid patient, PrescriptionItemRequest line)
    {
        var draft = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient, EncounterId: null, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 0,
            [line]));
        return (await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{draft.Id}/sign",
            new SignPrescriptionRequest(null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, draft.Version))).Prescription;
    }

    /// <summary>The audit of later batches given with a reason, against the batch given.</summary>
    private async Task<List<AuditEvent>> AuditsAsync(Guid batchId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(a => a.Action == "stock.later_batch_issued" && a.EntityId == batchId.ToString()).ToListAsync(Ct);
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))));
}
