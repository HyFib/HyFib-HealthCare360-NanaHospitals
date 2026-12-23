using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What the IP pharmacy issues to a ward lasts the doses it goes for (review finding PH-3): FEFO passes over a batch that
/// expires before they are given (here, one that expires today, when the MAR charts the doses a day ahead), and a batch
/// named that does not last is refused, as at the OP counter. An indent, daily or STAT, supplies the doses due now and lasts
/// to the end of tomorrow. When nothing in the store lasts that long, the issue is not refused outright: it names the
/// short-dated batches and the date, and goes out with the pharmacist's reason, audited and kept on the issue's line.
/// </summary>
public sealed class WardIssueShelfLifeTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_issue_to_the_ward_passes_over_a_batch_that_expires_before_the_doses_are_given()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Lakshmi", "Ward" + Letters(8), isVip: false);
        var admission = await AdmitAsync(frontOffice, doctor, patient.Id);
        var store = (await admin.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "IPPH").Id;

        // Two batches on the IP pharmacy's shelf: one good for two years, and one at its last day, which FEFO would take first.
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, storeId: store);
        var endsToday = await ReceiveEndingTodayAsync(admin, store, medicine.ItemId);
        var batches = await pharmacist.GetAsync<List<BatchStock>>($"/api/v1/pharmacy/stock/batches?storeId={store}&itemId={medicine.ItemId}");
        var shortBatch = batches.Single(b => b.BatchNumber == endsToday);

        // Issued with no course named: it lasts at least to the end of tomorrow, so the batch ending today stays on the shelf.
        var issued = await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", new IpIssueRequest(
            store, null, null, patient.Id, admission.Id, admission.VisitId, [new IpIssueLineInput(medicine.ItemId, 2m, null, null, null, null, false)], false));
        (await pharmacist.GetAsync<IpIssueDetail>($"/api/v1/pharmacy/ip-issues/{issued.Id}")).Lines.ShouldHaveSingleItem()
            .BatchNumber.ShouldBe(medicine.Batch.BatchNumber, "FEFO passes over the batch that expires before tomorrow's doses");

        // Naming the batch ending today is refused.
        using var refused = await pharmacist.SendRawAsync(HttpMethod.Post, "/api/v1/pharmacy/ip-issues", new IpIssueRequest(
            store, null, null, patient.Id, admission.Id, admission.VisitId, [new IpIssueLineInput(medicine.ItemId, 1m, shortBatch.BatchId, null, null, null, false)], false));
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
        (await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString().ShouldBe("stock.batch_short_expiry");

        // An indent of the ward's own names no course: its line asks a batch to last to the end of tomorrow.
        var indent = await pharmacist.PostAsync<PharmacyDocumentCreated>("/api/v1/pharmacy/ward-indents", new RaiseWardIndentRequest(
            patient.Id, admission.Id, null, "Semi-private ward", admission.BedLabel, IndentUrgency.Routine, null, null,
            [new WardIndentLineInput(medicine.ItemId, 2m, null)]));
        (await pharmacist.GetAsync<WardIndentDetail>($"/api/v1/pharmacy/ward-indents/{indent.Id}?storeId={store}")).Lines.ShouldHaveSingleItem()
            .MinimumShelfLifeDays.ShouldBe(1);
    }

    [Fact]
    public async Task A_stat_indent_with_only_stock_that_expires_today_goes_out_with_the_pharmacists_reason()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Meena", "Stat" + Letters(8), isVip: false);
        var admission = await AdmitAsync(frontOffice, doctor, patient.Id);
        var store = (await admin.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "IPPH").Id;

        // The only stock of the medicine is at its last day.
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, storeId: store);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var batch = await db.Set<StockBatch>().IgnoreQueryFilters().SingleAsync(b => b.Id == medicine.Batch.BatchId, Ct);
            batch.ExpiryDate = today;
            await db.SaveChangesAsync(Ct);
        }

        var indent = await pharmacist.PostAsync<PharmacyDocumentCreated>("/api/v1/pharmacy/ward-indents", new RaiseWardIndentRequest(
            patient.Id, admission.Id, null, "Semi-private ward", admission.BedLabel, IndentUrgency.Stat, null, null,
            [new WardIndentLineInput(medicine.ItemId, 2m, null)]));
        var line = (await pharmacist.GetAsync<WardIndentDetail>($"/api/v1/pharmacy/ward-indents/{indent.Id}?storeId={store}")).Lines.ShouldHaveSingleItem();
        line.MinimumShelfLifeDays.ShouldBe(1);
        IpIssueRequest Issue(string? reason) => new(store, indent.Id, null, null, null, null,
            [new IpIssueLineInput(medicine.ItemId, 2m, null, line.Id, null, null, false)], false, reason);

        // Without a reason it is refused, naming the batch, its expiry and the date the supply must last to.
        using (var refused = await pharmacist.SendRawAsync(HttpMethod.Post, "/api/v1/pharmacy/ip-issues", Issue(null)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
            problem.GetProperty("code").GetString().ShouldBe("ip_issue.short_expiry");
            var message = problem.GetProperty("detail").GetString()!;
            message.ShouldContain(medicine.Batch.BatchNumber);
            message.ShouldContain($"lasts to {Day(today.AddDays(1))}");
            message.ShouldContain($"expiring {Day(today)}");
        }

        // With one, it goes to the ward from that batch, the reason kept on the line and recorded.
        var issued = await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", Issue("STAT dose due now; delivery tomorrow"));
        var sent = (await pharmacist.GetAsync<IpIssueDetail>($"/api/v1/pharmacy/ip-issues/{issued.Id}")).Lines.ShouldHaveSingleItem();
        (sent.BatchNumber, sent.ExpiryDate, sent.Quantity, sent.ShortExpiryReason)
            .ShouldBe((medicine.Batch.BatchNumber, (DateOnly?)today, 2m, "STAT dose due now; delivery tomorrow"));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var audited = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
                .Where(e => e.Action == "pharmacy.ip_issue_short_dated" && e.EntityId == issued.Id.ToString())
                .Select(e => e.Summary)
                .ToListAsync(Ct);
            audited.ShouldHaveSingleItem()!.ShouldContain("STAT dose due now; delivery tomorrow");
        }
    }

    [Fact]
    public async Task A_batch_named_from_what_lasts_leaves_the_rest_of_the_issue_to_the_short_dated_stock()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Kavya", "Named" + Letters(8), isVip: false);
        var admission = await AdmitAsync(frontOffice, doctor, patient.Id);
        var store = (await admin.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "IPPH").Id;

        // Five tablets that last, and ten of a batch at its last day.
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 5m, storeId: store);
        var endsToday = await ReceiveEndingTodayAsync(admin, store, medicine.ItemId);

        // The first line names the lasting batch for all five; the second leaves five to FEFO, with the reason. The named
        // line takes what lasts, so the second goes out from the batch ending today, not refused for want of lasting stock.
        var issued = await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", new IpIssueRequest(
            store, null, null, patient.Id, admission.Id, admission.VisitId,
            [
                new IpIssueLineInput(medicine.ItemId, 5m, medicine.Batch.BatchId, null, null, null, false),
                new IpIssueLineInput(medicine.ItemId, 5m, null, null, null, null, false),
            ],
            false, "Doses due now; delivery tomorrow"));

        var lines = (await pharmacist.GetAsync<IpIssueDetail>($"/api/v1/pharmacy/ip-issues/{issued.Id}")).Lines;
        lines.Single(l => l.BatchNumber == medicine.Batch.BatchNumber).ShouldSatisfyAllConditions(
            l => l.Quantity.ShouldBe(5m), l => l.ShortExpiryReason.ShouldBeNull());
        lines.Single(l => l.BatchNumber == endsToday).ShouldSatisfyAllConditions(
            l => l.Quantity.ShouldBe(5m), l => l.ShortExpiryReason.ShouldBe("Doses due now; delivery tomorrow"));
        lines.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_stat_indent_for_a_prescription_sends_a_first_dose_above_the_daily_average_from_short_dated_stock_with_the_reason()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Gita", "Loading" + Letters(8), isVip: false);
        var admission = await AdmitAsync(frontOffice, doctor, patient.Id);
        var store = (await admin.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "IPPH").Id;

        // The only stock is at its last day.
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, storeId: store);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var batch = await db.Set<StockBatch>().IgnoreQueryFilters().SingleAsync(b => b.Id == medicine.Batch.BatchId, Ct);
            batch.ExpiryDate = today;
            await db.SaveChangesAsync(Ct);
        }

        // Six tablets over seven days, under one a day on average; the ward wants two now, a loading dose.
        var draft = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient.Id, EncounterId: null, VisitId: null, AdmissionId: admission.Id, IsInpatient: true, PractitionerId: null, Notes: null, Advice: null,
            RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(
                    medicine.ItemId, "Own medicine", "Paracetamol", null, "Tablet", Route: "Oral", Dose: "1 tablet", DoseFrequency.OD,
                    CustomFrequency: null, DosesPerDay: null, 7, Quantity: 6, Instructions: "Two tablets to start", IsControlledDrug: false, ControlledSchedule: null),
            ]));
        var signed = (await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{draft.Id}/sign",
            new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, draft.Version))).Prescription;
        var indent = await pharmacist.PostAsync<PharmacyDocumentCreated>("/api/v1/pharmacy/ward-indents", new RaiseWardIndentRequest(
            patient.Id, admission.Id, admission.VisitId, "Semi-private ward", admission.BedLabel, IndentUrgency.Stat, signed.Id, null,
            [new WardIndentLineInput(medicine.ItemId, 2m, null)]));
        var line = (await pharmacist.GetAsync<WardIndentDetail>($"/api/v1/pharmacy/ward-indents/{indent.Id}?storeId={store}")).Lines.ShouldHaveSingleItem();

        // An indent supplies the doses due now: the loading dose is not cut to a day's average; it goes with the reason.
        var issued = await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", new IpIssueRequest(
            store, indent.Id, null, null, null, null, [new IpIssueLineInput(medicine.ItemId, 2m, null, line.Id, null, null, false)], false,
            "Loading dose due now; delivery tomorrow"));
        var sent = (await pharmacist.GetAsync<IpIssueDetail>($"/api/v1/pharmacy/ip-issues/{issued.Id}")).Lines.ShouldHaveSingleItem();
        (sent.Quantity, sent.ExpiryDate, sent.ShortExpiryReason).ShouldBe((2m, (DateOnly?)today, "Loading dose due now; delivery tomorrow"));
    }

    private static string Day(DateOnly date) => HyFib.HealthCare360.Platform.Documents.DocumentFormat.Date(date);

    internal async Task<AdmissionCreated> AdmitAsync(ApiClient frontOffice, ApiClient doctor, Guid patientId)
    {
        var consultantId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var bed = await TestBeds.AddAsync(server, "SPW");
        return await frontOffice.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: patientId, BedId: bed.BedId, Type: AdmissionType.Emergency, Source: AdmissionSource.Direct, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Community-acquired pneumonia", ReferredBy: null, PayerType: PayerType.Self, PayerId: null, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null,
            AdmittedAt: null, Notes: null));
    }

    /// <summary>
    /// A batch of the item on the store's shelf that has come to its last day: received a month before it expires (a
    /// receipt refuses goods that expire on the day), then aged to expire today (in India), as it would on the shelf; its number.
    /// </summary>
    private async Task<string> ReceiveEndingTodayAsync(ApiClient storeKeeper, Guid storeId, Guid itemId)
    {
        var vendor = (await storeKeeper.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD");
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var batchNumber = $"END{Letters(8).ToUpperInvariant()}";
        await GoodsReceipts.IntoStockAsync(server, storeKeeper, new CreateGoodsReceiptRequest(
            vendor.Id, storeId, null, $"INV-{Letters(10).ToUpperInvariant()}", today, today, null,
            [new GoodsReceiptLineInput(itemId, null, batchNumber, null, today.AddDays(30), 10m, 0m, 16m, 32m, 0m, null, AcceptShortExpiry: true)],
            SendForApproval: true));

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var batch = await db.Set<StockBatch>().IgnoreQueryFilters().SingleAsync(b => b.ItemId == itemId && b.BatchNumber == batchNumber, Ct);
        batch.ExpiryDate = today;
        await db.SaveChangesAsync(Ct);
        return batchNumber;
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
