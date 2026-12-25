using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Downtime;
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
/// The counter refuses a batch that expires within 90 days (PH-01, PH-02; the hospital's answer of December 2026), to a walk-in
/// customer and on a prescription (422 <c>pharmacy.short_dated</c>). The pharmacist sells one with a reason, audited, only when
/// the store has nothing longer-dated of the medicine and the batch lasts the course. An issue to the ward keeps its own rule.
/// </summary>
public sealed class ShortDatedCounterTests(HospitalServer server)
{
    private const string Reason = "Nothing longer-dated until the next delivery";
    private const string Counter = "/api/v1/pharmacy/sales/counter";
    private const decimal Mrp = 30m;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_walk_in_sale_takes_longer_dated_stock_first_and_then_short_dated_only_with_a_reason_for_a_course_it_lasts()
    {
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var store = await StoreAsync(storeKeeper, "OPPH");
        var item = await TabletAsync(storeKeeper);
        var day90 = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddDays(90), 5m);
        var day91 = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddDays(91), 2m);

        // While longer-dated stock is left, the short-dated batch is refused, reason or not, and a sale can't run over into it.
        ShouldBeRefused(await RefusedAsync(pharmacist, Counter, Sale(store, new CounterSaleLine(item, 1m, day90.BatchId, null, Reason, 5))), day90.BatchNumber, day91.BatchNumber);
        ShouldBeRefused(await RefusedAsync(pharmacist, Counter, Sale(store, new CounterSaleLine(item, 3m, null, null, Reason, 5))), "only 2 in stock");

        // Left to the system, the sale takes the batch of day 91 past the earlier one; named, it needs no later-batch reason.
        await pharmacist.PostAsync<PharmacySaleCreated>(Counter, Sale(store, new CounterSaleLine(item, 1m, null)));
        await pharmacist.PostAsync<PharmacySaleCreated>(Counter, Sale(store, new CounterSaleLine(item, 1m, day91.BatchId)));
        (await AvailableAsync(pharmacist, store, item, day90, day91)).ShouldBe((5m, 0m));

        // With nothing longer-dated: refused by default, then for want of the days, then for a course it does not last.
        ShouldBeRefused(await RefusedAsync(pharmacist, Counter, Sale(store, new CounterSaleLine(item, 1m, null))), "Give the reason", day90.BatchNumber);
        ShouldBeRefused(await RefusedAsync(pharmacist, Counter, Sale(store, new CounterSaleLine(item, 1m, day90.BatchId, null, Reason))), "how many days");
        ShouldBeRefused(await RefusedAsync(pharmacist, Counter, Sale(store, new CounterSaleLine(item, 1m, day90.BatchId, null, Reason, 91))), "before the 91-day course ends");
        (await AvailableAsync(pharmacist, store, item, day90, day91)).ShouldBe((5m, 0m));

        // With the reason and a course it lasts, it goes, and the reason is audited against the sale.
        var sold = await pharmacist.PostAsync<PharmacySaleCreated>(Counter, Sale(store, new CounterSaleLine(item, 1m, day90.BatchId, null, Reason, 90)));
        (await AvailableAsync(pharmacist, store, item, day90, day91)).ShouldBe((4m, 0m));
        var audit = (await AuditsAsync(sold.Id)).ShouldHaveSingleItem();
        audit.Severity.ShouldBe(AuditSeverity.Warning);
        audit.Summary.ShouldNotBeNull().ShouldContain(Reason);
        audit.Summary.ShouldContain(day90.BatchNumber);
        audit.Summary.ShouldContain("for 90 days");
    }

    [Fact]
    public async Task A_prescription_is_held_to_its_whole_course_and_refused_again_once_longer_dated_stock_comes_in()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var store = await StoreAsync(storeKeeper, "OPPH");
        var name = $"Cetirizine 10 mg Tablet {Letters(6)}";
        var item = await TabletAsync(storeKeeper, name, "Cetirizine", "10 mg");

        // A 45-day course: a batch of 40 days, which the counter took before for a course over 30 days, and one of 60.
        var tooShort = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddDays(40), 10m);
        var lasting = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddDays(60), 10m);
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;
        var signed = await SignedAsync(doctor, patient, new PrescriptionItemRequest(
            item, name, "Cetirizine", "10 mg", "Tablet", "Oral", "1 tablet", DoseFrequency.OD, null, null, 45, 45m, null, false, null));
        var listed = (await pharmacist.GetAsync<PagedResult<QueueListItem>>($"/api/v1/pharmacy/queue?search={signed.PrescriptionNumber}")).Items.ShouldHaveSingleItem();
        var entry = await pharmacist.GetAsync<QueueEntryDetail>($"/api/v1/pharmacy/queue/{listed.Id}?storeId={store}");
        var line = entry.Lines.ShouldHaveSingleItem();
        var path = $"/api/v1/pharmacy/queue/{entry.Id}/dispense";
        DispenseRequest Dispense(Guid? batchId, string? reason, int? days = null) => new(
            store, [new DispenseLineRequest(line.Id, item, 1m, batchId, null, false, ShortExpiryReason: reason, CourseDays: days)], null, 0m,
            [new SalePayment(PaymentMode.Cash, Mrp, null)], false);

        ShouldBeRefused(await RefusedAsync(pharmacist, path, Dispense(null, null)), "Give the reason", tooShort.BatchNumber, lasting.BatchNumber);

        // The prescription's own course counts, whatever days are sent.
        ShouldBeRefused(await RefusedAsync(pharmacist, path, Dispense(tooShort.BatchId, Reason, days: 5)), tooShort.BatchNumber, "before the 45-day course ends");

        // Left to the system, it takes the batch that lasts the course, with the reason.
        var sold = await pharmacist.PostAsync<PharmacySaleCreated>(path, Dispense(null, Reason));
        (await AvailableAsync(pharmacist, store, item, tooShort, lasting)).ShouldBe((10m, 9m));
        (await AuditsAsync(sold.Id)).ShouldHaveSingleItem().Summary.ShouldNotBeNull().ShouldContain(lasting.BatchNumber);

        // Once longer-dated stock is in, the reason no longer helps, and the longer-dated batch goes without one.
        var delivered = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddYears(2), 10m);
        ShouldBeRefused(await RefusedAsync(pharmacist, path, Dispense(lasting.BatchId, Reason)), lasting.BatchNumber, delivered.BatchNumber);
        var longer = await pharmacist.PostAsync<PharmacySaleCreated>(path, Dispense(null, null));
        (await AvailableAsync(pharmacist, store, item, lasting, delivered)).ShouldBe((9m, 9m));
        (await AuditsAsync(longer.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_issue_to_the_ward_still_takes_a_batch_expiring_within_90_days_first_and_without_a_reason()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var store = await StoreAsync(storeKeeper, "IPPH");
        var item = await TabletAsync(storeKeeper);
        var shortDated = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddDays(40), 5m);
        var longer = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddYears(2), 5m);

        await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", new IpIssueRequest(
            store, null, null, patient.Id, stay.Id, null, [new IpIssueLineInput(item, 1m, null, null, null, null, false)], ConfirmControlledDrugs: false));
        (await AvailableAsync(pharmacist, store, item, shortDated, longer)).ShouldBe((4m, 5m));
    }

    [Fact]
    public async Task A_sale_entered_from_paper_needs_the_reason_but_is_not_refused_for_longer_dated_stock()
    {
        var mrd = await server.SignInAsync(Users.MrdOfficer);
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var store = await StoreAsync(storeKeeper, "OPPH");
        var item = await TabletAsync(storeKeeper);
        var shortDated = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddDays(40), 5m);
        var longer = await ReceiveAsync(storeKeeper, pharmacist, store, item, server.Today.AddYears(2), 5m);
        var block = await mrd.PostAsync<DowntimeNumberBlockDetail>("/api/v1/downtime/number-blocks",
            new IssueDowntimeNumbersRequest(DowntimeNumberKind.PharmacySale, "Short-dated on paper", 1));
        var paper = new PaperNumber(block.Numbers[0].Number, block.Block.IssuedAt.AddMilliseconds(1));
        CounterSaleRequest Paper(string? reason) => Sale(store, new CounterSaleLine(item, 1m, shortDated.BatchId, null, reason)) with { Paper = paper };

        ShouldBeRefused(await RefusedAsync(pharmacist, Counter, Paper(null)), "Give the reason it was sold short-dated", shortDated.BatchNumber);
        var sold = await pharmacist.PostAsync<PharmacySaleCreated>(Counter, Paper(Reason));
        (await AvailableAsync(pharmacist, store, item, shortDated, longer)).ShouldBe((4m, 5m));
        (await AuditsAsync(sold.Id)).ShouldHaveSingleItem().Summary.ShouldNotBeNull().ShouldContain(Reason);
    }

    /// <summary>The refusal is the short-dated one, and its words hold each of <paramref name="words"/>.</summary>
    private static void ShouldBeRefused(JsonElement problem, params string[] words)
    {
        problem.GetProperty("code").GetString().ShouldBe("pharmacy.short_dated");
        var detail = problem.GetProperty("detail").GetString().ShouldNotBeNull();
        foreach (var word in words)
        {
            detail.ShouldContain(word);
        }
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
        var lot = $"SDS{Letters(8)}";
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

    /// <summary>The audit of short-dated stock sold, against the sale.</summary>
    private async Task<List<AuditEvent>> AuditsAsync(Guid saleId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(a => a.Action == "pharmacy.short_dated_sold" && a.EntityId == saleId.ToString()).ToListAsync(Ct);
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))));
}
