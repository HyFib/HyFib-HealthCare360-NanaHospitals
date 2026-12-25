using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Medicines given free of cost at a medical camp: the pharmacy records the camp, issues medicines to it from a pharmacy store
/// earliest expiry first, takes back what comes home unused into the same batch, and closes it. No bill, sale or charge is
/// made; the stock ledger carries the issue and the return, and the camp reports show what each camp gave, at cost and at MRP,
/// with the GST paid on it.
/// </summary>
public sealed class MedicalCampMedicineTests(HospitalServer server)
{
    private const decimal Mrp = 30m;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Medicines_go_to_a_camp_earliest_expiry_first_come_back_into_their_batch_and_the_reports_show_what_was_given()
    {
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var store = await StoreAsync(storeKeeper, "OPPH");
        var item = await TabletAsync(storeKeeper, DrugSchedule.Otc);
        var earlier = await ReceiveAsync(storeKeeper, store, item, server.Today.AddDays(200), 5m);
        var later = await ReceiveAsync(storeKeeper, store, item, server.Today.AddYears(2), 10m);
        var campDay = server.Today;

        var camp = await pharmacist.PostAsync<PharmacyDocumentCreated>("/api/v1/pharmacy/camps", new SaveMedicalCampRequest(
            $"Free medical camp {Letters(4)}", campDay, "Andipatti panchayat hall", "Rotary Club of Theni", "Dr. K. Selvi", store, null, null));
        camp.Number.ShouldNotBeNullOrWhiteSpace();

        // Seven tablets: the five of the batch expiring first, then two of the later one.
        var issued = await pharmacist.PostAsync<CampIssueCreated>($"/api/v1/pharmacy/camps/{camp.Id}/issues",
            new CampIssueRequest(null, "Camp kit", [new CampIssueLineInput(item, 7m)]));
        issued.Shortfalls.ShouldBeEmpty();
        (await AvailableAsync(pharmacist, store, item, earlier, later)).ShouldBe((0m, 8m));

        var detail = await pharmacist.GetAsync<MedicalCampDetail>($"/api/v1/pharmacy/camps/{camp.Id}");
        var issue = detail.Issues.ShouldHaveSingleItem();
        issue.Lines.Select(l => (l.BatchNumber, l.Quantity)).ShouldBe([(earlier.BatchNumber, 5m), (later.BatchNumber, 2m)]);
        issue.Remarks.ShouldBe("Camp kit");

        // Nothing is billed or sold: no pharmacy invoice names the camp's medicine.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<PharmacySaleItem>().IgnoreQueryFilters().AnyAsync(s => s.ItemId == item, Ct)).ShouldBeFalse();
            var ledger = await db.Set<StockLedgerEntry>().IgnoreQueryFilters().Where(e => e.ItemId == item && e.ReferenceModule == "pharmacy.camp_issue").ToListAsync(Ct);
            ledger.Sum(e => e.Quantity).ShouldBe(-7m);
            ledger.ShouldAllBe(e => e.MovementType == StockMovementType.Issue && e.ReferenceNumber == issue.Number);
        }

        // One of the later batch comes back unused, into that batch.
        var laterLine = issue.Lines.Single(l => l.BatchNumber == later.BatchNumber);
        await pharmacist.PostAsync($"/api/v1/pharmacy/camps/{camp.Id}/issues/{issue.Id}/returns",
            new CampReturnRequest([new CampReturnLineInput(laterLine.Id, 1m)], "Unopened strip came back"));
        (await AvailableAsync(pharmacist, store, item, earlier, later)).ShouldBe((0m, 9m));
        (await RefusedAsync(pharmacist, $"/api/v1/pharmacy/camps/{camp.Id}/issues/{issue.Id}/returns",
            new CampReturnRequest([new CampReturnLineInput(laterLine.Id, 2m)], "More than went")))
            .GetProperty("code").GetString().ShouldBe("camp_return.exceeds_issued");

        detail = await pharmacist.GetAsync<MedicalCampDetail>($"/api/v1/pharmacy/camps/{camp.Id}");
        var total = detail.Items.ShouldHaveSingleItem();
        (total.Issued, total.Returned, total.Given).ShouldBe((7m, 1m, 6m));
        var unitCost = detail.Issues[0].Lines[0].UnitCost;
        detail.CostValue.ShouldBe(Money.Round(6m * unitCost));
        detail.MrpValue.ShouldBe(6m * Mrp);
        detail.InputGst.ShouldBe(Money.Round(6m * unitCost * 0.05m));

        await pharmacist.PostAsync($"/api/v1/pharmacy/camps/{camp.Id}/close", new CloseMedicalCampRequest(85, detail.Version));
        (await RefusedAsync(pharmacist, $"/api/v1/pharmacy/camps/{camp.Id}/issues", new CampIssueRequest(null, null, [new CampIssueLineInput(item, 1m)])))
            .GetProperty("code").GetString().ShouldBe("camp.closed");

        // The reports, by the camp's day.
        var given = (await RunAsync(pharmacist, "camp-medicines-issued", campDay, item)).Where(r => r["camp"] == camp.Number).ToList();
        given.Select(r => $"{r["batch"]} {D(r["issued"])} {D(r["returned"])} {D(r["given"])}").Order(StringComparer.Ordinal)
            .ShouldBe(new[] { $"{earlier.BatchNumber} 5 0 5", $"{later.BatchNumber} 2 1 1" }.Order(StringComparer.Ordinal));
        var summary = (await RunAsync(pharmacist, "camp-summary", campDay)).Single(r => r["camp"] == camp.Number);
        (summary["status"], summary["people"], summary["issues"], summary["medicines"], D(summary["given"])).ShouldBe(("Closed", "85", "1", "1", "6"));
        D(summary["mrp"]).ShouldBe("180");

        // The front office reads the pharmacy's reports, but learns nothing of the camp from them.
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        foreach (var report in new[] { "camp-medicines-issued", "camp-summary" })
        {
            using var refused = await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/analytics/reports/{report}/run", new { Parameters = new Dictionary<string, string?>() });
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, report);
        }

        using var camps = await frontOffice.SendRawAsync(HttpMethod.Get, "/api/v1/pharmacy/camps");
        camps.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var moved = await RunAsync(frontOffice, "stock-transaction", server.Today, item);
        moved.Select(r => r["remarks"]).ShouldContain("Free of cost to a medical camp");
        moved.Select(r => r["remarks"]).ShouldContain("Back unused from a medical camp");
        moved.ShouldAllBe(r => r.Values.All(v => v == null || (!v.Contains(camp.Number) && !v.Contains(detail.Name) && !v.Contains(detail.Place))));
    }

    [Fact]
    public async Task A_register_medicine_is_not_issued_to_a_camp_and_a_camp_with_medicines_out_is_not_cancelled()
    {
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var store = await StoreAsync(storeKeeper, "OPPH");
        var h1 = await TabletAsync(storeKeeper, DrugSchedule.H1);
        var plain = await TabletAsync(storeKeeper, DrugSchedule.Otc);
        await ReceiveAsync(storeKeeper, store, h1, server.Today.AddYears(1), 10m);
        await ReceiveAsync(storeKeeper, store, plain, server.Today.AddYears(1), 10m);
        var camp = await pharmacist.PostAsync<PharmacyDocumentCreated>("/api/v1/pharmacy/camps", new SaveMedicalCampRequest(
            $"School screening {Letters(4)}", server.Today, "Government school, Theni", null, null, store, null, null));

        (await RefusedAsync(pharmacist, $"/api/v1/pharmacy/camps/{camp.Id}/issues", new CampIssueRequest(null, null, [new CampIssueLineInput(h1, 2m)])))
            .GetProperty("code").GetString().ShouldBe("camp.register_item");

        var issued = await pharmacist.PostAsync<CampIssueCreated>($"/api/v1/pharmacy/camps/{camp.Id}/issues",
            new CampIssueRequest(null, null, [new CampIssueLineInput(plain, 4m)]));
        var detail = await pharmacist.GetAsync<MedicalCampDetail>($"/api/v1/pharmacy/camps/{camp.Id}");
        (await RefusedAsync(pharmacist, $"/api/v1/pharmacy/camps/{camp.Id}/cancel", new CancelMedicalCampRequest("Rain", detail.Version)))
            .GetProperty("code").GetString().ShouldBe("camp.has_issues");

        // Once everything came back, the camp that did not take place is cancelled.
        var line = detail.Issues.ShouldHaveSingleItem().Lines.ShouldHaveSingleItem();
        await pharmacist.PostAsync($"/api/v1/pharmacy/camps/{camp.Id}/issues/{issued.Id}/returns", new CampReturnRequest([new CampReturnLineInput(line.Id, 4m)], "Camp called off"));
        detail = await pharmacist.GetAsync<MedicalCampDetail>($"/api/v1/pharmacy/camps/{camp.Id}");
        await pharmacist.PostAsync($"/api/v1/pharmacy/camps/{camp.Id}/cancel", new CancelMedicalCampRequest("Rain, called off", detail.Version));
        (await pharmacist.GetAsync<MedicalCampDetail>($"/api/v1/pharmacy/camps/{camp.Id}")).Status.ShouldBe(MedicalCampStatus.Cancelled);
        (await pharmacist.GetAsync<PagedResult<MedicalCampListItem>>($"/api/v1/pharmacy/camps?search={camp.Number}")).Items.ShouldHaveSingleItem().CostValue.ShouldBe(0m);
    }

    [Fact]
    public async Task Only_staff_who_run_camps_may_record_them()
    {
        var nurse = await server.SignInAsync(Users.Nurse);
        using var response = await nurse.SendRawAsync(HttpMethod.Get, "/api/v1/pharmacy/camps", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private static async Task<JsonElement> RefusedAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
    }

    /// <summary>A report's rows for the one day, each as column key → text.</summary>
    private static async Task<List<Dictionary<string, string?>>> RunAsync(ApiClient reader, string report, DateOnly day, Guid? item = null)
    {
        var text = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var parameters = new Dictionary<string, string?> { ["from"] = text, ["to"] = text };
        if (item is { } id)
        {
            parameters["itemId"] = id.ToString();
        }

        var result = await reader.PostAsync<JsonElement>($"/api/v1/analytics/reports/{report}/run", new { Parameters = parameters, PageSize = 500 });
        var keys = result.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()!).ToList();
        return result.GetProperty("rows").EnumerateArray()
            .Select(row => keys.Zip(row.EnumerateArray(), (key, cell) => (key, cell.ValueKind == JsonValueKind.Null ? null : cell.ToString()))
                .ToDictionary(pair => pair.key, pair => pair.Item2))
            .ToList();
    }

    private static async Task<Guid> StoreAsync(ApiClient api, string code) =>
        (await api.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == code).Id;

    /// <summary>A tablet of the test's own, counted and bought by the tablet, carrying GST at 5%.</summary>
    private static async Task<Guid> TabletAsync(ApiClient storeKeeper, DrugSchedule schedule) =>
        (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: $"Camp tablet {Letters(6)}", GenericName: "Paracetamol", BrandName: null, Type: ItemType.Drug,
            CategoryId: null, Strength: "500 mg", DosageForm: "Tablet", PackSize: "Strip of 10", BaseUnit: "TAB", PurchaseUnit: "TAB", PurchaseUnitFactor: 1,
            HsnCode: "300490", GstRate: 5m, Schedule: schedule, IsControlled: false, IsColdChain: false, VedClass: VedClass.Essential,
            ReorderLevel: 0, ReorderQuantity: 0, MinimumStock: 0, MaximumStock: 0, Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null)))
        .GetProperty("id").GetGuid();

    /// <summary>A goods receipt of one new batch, approved into stock by someone else; the batch.</summary>
    private async Task<BatchStock> ReceiveAsync(ApiClient storeKeeper, Guid store, Guid item, DateOnly expiry, decimal units)
    {
        var vendor = (await storeKeeper.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD");
        var today = server.Today;
        var lot = $"CMP{Letters(8)}";
        await GoodsReceipts.IntoStockAsync(server, storeKeeper, new CreateGoodsReceiptRequest(
            vendor.Id, store, null, $"INV-{Letters(10)}", today, today, null,
            [new GoodsReceiptLineInput(item, null, lot, null, expiry, units, 0m, Mrp / 2, Mrp, 0m, null, AcceptShortExpiry: expiry < today.AddDays(GoodsReceiptLine.ShortExpiryDays))],
            SendForApproval: true));
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        return (await pharmacist.GetAsync<List<BatchStock>>($"/api/v1/pharmacy/stock/batches?storeId={store}&itemId={item}")).Single(b => b.BatchNumber == lot);
    }

    private static async Task<(decimal First, decimal Second)> AvailableAsync(ApiClient pharmacist, Guid store, Guid item, BatchStock first, BatchStock second)
    {
        var batches = await pharmacist.GetAsync<List<BatchStock>>($"/api/v1/pharmacy/stock/batches?storeId={store}&itemId={item}");
        decimal Of(BatchStock batch) => batches.SingleOrDefault(b => b.BatchId == batch.BatchId)?.Available ?? 0m;
        return (Of(first), Of(second));
    }

    /// <summary>A number cell as the fewest digits it needs ("5.000" is "5").</summary>
    private static string D(string? cell) => decimal.Parse(cell!, CultureInfo.InvariantCulture).ToString("0.####", CultureInfo.InvariantCulture);

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))));
}
