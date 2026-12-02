using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What the IP pharmacy issues to a ward lasts the doses it goes for (review finding PH-3): FEFO passes over a batch that
/// expires before they are given (here, one that expires today, when the MAR charts the doses a day ahead), and a batch
/// named that does not last is refused, as at the OP counter. A ward indent says how long a batch issued for each of its
/// lines must last, so the issue screen suggests what the server takes.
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

    private async Task<AdmissionCreated> AdmitAsync(ApiClient frontOffice, ApiClient doctor, Guid patientId)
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
