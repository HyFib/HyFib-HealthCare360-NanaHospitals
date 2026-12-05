using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Flags;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A medicine that reaches an in-patient with no prescription or ward order behind it gets an allergy check (review finding
/// medication-safety-4, 4 December 2026): a medicine a nurse types in as an extra dose on the MAR, and one the IP pharmacy
/// issues on an indent with no prescription or directly. A patient with penicillin anaphylaxis is not charted or issued
/// amoxicillin, whatever reason the ward or the pharmacy gives: nobody ordered it. The doctor writes the order over the alert,
/// where the reason is asked for and audited, and the medicine goes against that order (SRS revision 2.5). A medicine already
/// on the ward chart (a doctor's order, checked when it was written) is issued without being checked again.
/// </summary>
public sealed class UnprescribedMedicineSafetyTests(HospitalServer server)
{
    /// <summary>The refusal of a medicine no doctor ordered, over a blocking alert: no reason lets it go.</summary>
    private const string OrderRequired = "medication.order_required";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_typed_extra_dose_a_blocking_allergy_stops_is_refused_with_or_without_a_reason()
    {
        var (patientId, stay, nurse, _, _) = await AllergicPatientAsync();
        var mar = $"/api/v1/nursing/admissions/{stay.Id}/mar";
        var amoxicillin = new AddAdHocDoseRequest(null, "Cap. Amoxicillin 500 mg", "1 capsule", "Oral", null, GivenNow: true, Reason: "Fever",
            BatchNumber: null, WitnessConfirmationId: null, Notes: null);

        // Typed in with no order, it is refused with the allergy, and nothing is charted.
        var refused = await RefusalAsync(nurse, mar, amoxicillin);
        refused.Code.ShouldBe(OrderRequired);
        refused.Data.EnumerateArray().ShouldContain(a => a.GetProperty("kind").GetString() == "ClassAllergy" && a.GetProperty("isBlocking").GetBoolean());
        (await DosesAsync(stay.Id)).ShouldBe(0);

        // Witnessed and with a clinical reason, it is refused the same: no reason lets the ward go over the alert.
        await server.SignInAsync(Users.SecondNurse);
        nurse = server.FromOwnAddress(nurse);
        const string reason = "Consultant confirmed by phone: tolerated amoxicillin in October under observation";
        var withReason = WithField(amoxicillin with { WitnessConfirmationId = await WitnessAsync(nurse, patientId) }, "overrideReason", reason);
        (await RefusalAsync(nurse, mar, withReason)).Code.ShouldBe(OrderRequired);
        (await DosesAsync(stay.Id)).ShouldBe(0, "nothing is charted");
        (await AuditCountAsync("medication.safety_override", patientId)).ShouldBe(0, "no override is recorded: there was none");

        // A typed medicine the patient is not allergic to is charted as before.
        (await nurse.PostAsync<MarEntryDto>(mar, amoxicillin with
        {
            DrugName = "Tab. Paracetamol 500 mg",
            Dose = "1 tab",
            WitnessConfirmationId = await WitnessAsync(nurse, patientId),
        })).Status.ShouldBe(MarStatus.Given);
    }

    [Fact]
    public async Task A_direct_or_unprescribed_indent_issue_a_blocking_allergy_stops_is_refused_until_a_doctor_orders_it()
    {
        var (patientId, stay, nurse, pharmacist, store) = await AllergicPatientAsync();
        var doctor = await server.SignInAsync(Users.Doctor);
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        var amoxicillin = await MedicineAsync(storeKeeper, "Amoxicillin 500 mg Capsule", "Amoxicillin");
        await ReceiveAsync(storeKeeper, store, amoxicillin, 30m);

        // Issued directly, it is refused with the allergy.
        var direct = new IpIssueRequest(store, null, null, patientId, stay.Id, stay.VisitId,
            [new IpIssueLineInput(amoxicillin, 3m, null, null, null, null, false)], ConfirmControlledDrugs: false);
        var refused = await RefusalAsync(pharmacist, "/api/v1/pharmacy/ip-issues", direct);
        refused.Code.ShouldBe(OrderRequired);
        refused.Data.EnumerateArray().ShouldContain(a => a.GetProperty("kind").GetString() == "ClassAllergy");

        // So is an issue on a ward indent raised with no prescription, and with the pharmacist's clinical reason as well.
        var indent = await nurse.PostAsync<PharmacyDocumentCreated>("/api/v1/pharmacy/ward-indents", new RaiseWardIndentRequest(
            patientId, stay.Id, stay.VisitId, "General ward (men)", stay.BedLabel, IndentUrgency.Stat, null, null, [new WardIndentLineInput(amoxicillin, 3m, null)]));
        var line = (await pharmacist.GetAsync<WardIndentDetail>($"/api/v1/pharmacy/ward-indents/{indent.Id}?storeId={store}")).Lines.ShouldHaveSingleItem();
        var onIndent = new IpIssueRequest(store, indent.Id, null, patientId, stay.Id, stay.VisitId,
            [new IpIssueLineInput(amoxicillin, 3m, null, line.Id, null, null, false)], ConfirmControlledDrugs: false);
        (await RefusalAsync(pharmacist, "/api/v1/pharmacy/ip-issues", onIndent)).Code.ShouldBe(OrderRequired);
        const string reason = "Duty doctor reviewed the allergy and ordered it in writing; observed first dose";
        (await RefusalAsync(pharmacist, "/api/v1/pharmacy/ip-issues", WithField(onIndent, "safetyOverrideReason", reason))).Code.ShouldBe(OrderRequired);
        (await AuditCountAsync("pharmacy.safety_override", patientId)).ShouldBe(0, "no override is recorded: there was none");

        // Once the doctor orders it on the ward over the allergy, with the reason, the indent is issued with none asked.
        await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{stay.Id}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: amoxicillin, DrugName: "Cap. Amoxicillin 500 mg", GenericName: "Amoxicillin", Strength: "500 mg", Dose: "1 capsule", Route: "Oral",
            Frequency: "TDS", DurationDays: 3, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null)
        {
            OverrideReason = "Skin test negative today; first dose under observation with adrenaline ready",
        });
        await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", onIndent);
    }

    [Fact]
    public async Task A_medicine_on_the_ward_chart_is_issued_without_being_checked_again()
    {
        var (patientId, stay, nurse, pharmacist, store) = await AllergicPatientAsync();
        var doctor = await server.SignInAsync(Users.Doctor);
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        var amoxicillin = await MedicineAsync(storeKeeper, "Amoxicillin 500 mg Capsule", "Amoxicillin");
        await ReceiveAsync(storeKeeper, store, amoxicillin, 30m);

        // The doctor orders it on the ward over the allergy, with the reason.
        await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{stay.Id}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: amoxicillin, DrugName: "Cap. Amoxicillin 500 mg", GenericName: "Amoxicillin", Strength: "500 mg", Dose: "1 capsule", Route: "Oral",
            Frequency: "TDS", DurationDays: 3, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null)
        {
            OverrideReason = "Skin test negative today; first dose under observation with adrenaline ready",
        });

        // The indent for it, with no prescription, is issued with no reason asked.
        var indent = await nurse.PostAsync<PharmacyDocumentCreated>("/api/v1/pharmacy/ward-indents", new RaiseWardIndentRequest(
            patientId, stay.Id, stay.VisitId, "General ward (men)", stay.BedLabel, IndentUrgency.Stat, null, null, [new WardIndentLineInput(amoxicillin, 3m, null)]));
        var line = (await pharmacist.GetAsync<WardIndentDetail>($"/api/v1/pharmacy/ward-indents/{indent.Id}?storeId={store}")).Lines.ShouldHaveSingleItem();
        await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", new IpIssueRequest(store, indent.Id, null, patientId, stay.Id, stay.VisitId,
            [new IpIssueLineInput(amoxicillin, 3m, null, line.Id, null, null, false)], ConfirmControlledDrugs: false));
    }

    // ------------------------------------------------------------------ steps

    /// <summary>An admitted patient with a recorded penicillin anaphylaxis, the ward's nurse, the pharmacist and the IP pharmacy store.</summary>
    private async Task<(Guid PatientId, Modules.Inpatient.Features.Admissions.AdmissionCreated Stay, ApiClient Nurse, ApiClient Pharmacist, Guid Store)> AllergicPatientAsync()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        await nurse.PostAsync<JsonElement>($"/api/v1/emr/patients/{patient.Id}/allergies",
            new RecordAllergyRequest("Penicillins", AllergyType.Drug, "Anaphylaxis after an injection in 2019", AllergySeverity.Anaphylaxis, null, null));
        var store = (await pharmacist.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "IPPH").Id;
        return (patient.Id, stay, nurse, pharmacist, store);
    }

    private static async Task<Guid> MedicineAsync(ApiClient storeKeeper, string name, string generic) =>
        (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: $"{name} {Letters(6)}", GenericName: generic, BrandName: null, Type: ItemType.Drug,
            CategoryId: null, Strength: "500 mg", DosageForm: "Capsule", PackSize: null, BaseUnit: "CAP", PurchaseUnit: "CAP", PurchaseUnitFactor: 1, HsnCode: "300410",
            GstRate: 5m, Schedule: DrugSchedule.H, IsControlled: false, IsColdChain: false, VedClass: VedClass.Essential, ReorderLevel: 0, ReorderQuantity: 0,
            MinimumStock: 0, MaximumStock: 0, Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null)))
        .GetProperty("id").GetGuid();

    private async Task ReceiveAsync(ApiClient storeKeeper, Guid storeId, Guid itemId, decimal units)
    {
        var vendor = (await storeKeeper.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD");
        var today = server.Today;
        await GoodsReceipts.IntoStockAsync(server, storeKeeper, new CreateGoodsReceiptRequest(
            vendor.Id, storeId, null, $"INV-{Letters(10)}", today, today, null,
            [new GoodsReceiptLineInput(itemId, null, $"B{Letters(8)}", null, today.AddYears(2), units, 0m, 20m, 40m, 0m, null, AcceptShortExpiry: false)],
            SendForApproval: true));
    }

    /// <summary>The second nurse's confirmation, at the recording nurse's screen: a dose with no order is always witnessed.</summary>
    private async Task<Guid> WitnessAsync(ApiClient recording, Guid patientId) =>
        (await recording.PostAsync<WitnessConfirmed>("/api/v1/auth/witness",
            new { userName = Users.SecondNurse, password = server.Password, code = (string?)null, purpose = "mar.dose", patientId })).ConfirmationId;

    private async Task<int> DosesAsync(Guid admissionId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationAdministration>().IgnoreQueryFilters()
            .CountAsync(m => m.AdmissionId == admissionId, Ct);
    }

    private async Task<int> AuditCountAsync(string action, Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .CountAsync(a => a.Action == action && a.PatientId == patientId, Ct);
    }

    /// <summary>The request as the screen sends it, with one more field: one the API does not take is not read.</summary>
    private static JsonObject WithField(object request, string name, string value)
    {
        var json = JsonSerializer.SerializeToNode(request, ApiClient.Json)!.AsObject();
        json[name] = value;
        return json;
    }

    private static async Task<(string? Code, JsonElement Data)> RefusalAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
        return (problem.GetProperty("code").GetString(), problem.TryGetProperty("data", out var data) ? data.Clone() : default);
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))));
}
