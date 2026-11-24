using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Discharge;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.DischargeStays;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The IP pharmacy indents and issues only on the patient's own stay, while it goes on (<see cref="InpatientStays"/>), over
/// the real API and PostgreSQL. The ward names the patient and the admission: an admission of another patient is refused
/// as a wrong <c>admissionId</c>, and nothing is stored or charged; a stay that has ended takes nothing more; the
/// patient's own stay takes the indent and the issue, charged to it.
/// </summary>
public sealed class IpStayCheckTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_indent_and_an_issue_go_only_on_the_patients_own_stay_while_it_goes_on()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var billing = await server.SignInAsync(Users.Billing);
        var (store, storeKeeper) = await PharmacyAsync();
        var paracetamol = await MedicineAsync(storeKeeper);
        await ReceiveAsync(storeKeeper, store, paracetamol, 10m);
        var (ravi, raviStay) = await AdmitAsync(server, frontOffice, doctor);
        var (meena, meenaStay) = await AdmitAsync(server, frontOffice, doctor);

        // Ravi's ward indent and a direct issue to him, sent with Meena's admission: refused as a wrong admission.
        var indentForRavi = Indent(ravi.Id, meenaStay, paracetamol);
        await WrongAdmissionAsync(nurse, "/api/v1/pharmacy/ward-indents", indentForRavi);
        var issueToRavi = DirectIssue(store, ravi.Id, meenaStay, paracetamol);
        await WrongAdmissionAsync(pharmacist, "/api/v1/pharmacy/ip-issues", issueToRavi);

        // Nothing was stored for Ravi, and nothing charged to Meena's stay.
        (await PharmacyRecordsOfAsync(ravi.Id)).ShouldBe((0, 0));
        (await PharmacyChargesAsync(billing, meenaStay.Id)).ShouldBeEmpty();

        // The visit is his stay's own: another patient's visit id is refused as a wrong visit, and nothing is stored.
        await WrongFieldAsync(nurse, "/api/v1/pharmacy/ward-indents", Indent(ravi.Id, raviStay, paracetamol, meenaStay.VisitId), "visitId");
        await WrongFieldAsync(pharmacist, "/api/v1/pharmacy/ip-issues", DirectIssue(store, ravi.Id, raviStay, paracetamol, meenaStay.VisitId), "visitId");
        (await PharmacyRecordsOfAsync(ravi.Id)).ShouldBe((0, 0));
        (await PharmacyChargesAsync(billing, raviStay.Id)).ShouldBeEmpty();

        // With his own admission the indent goes, and its issue is charged to his stay.
        var indent = await nurse.PostAsync<PharmacyDocumentCreated>("/api/v1/pharmacy/ward-indents", Indent(ravi.Id, raviStay, paracetamol));
        var line = (await pharmacist.GetAsync<WardIndentDetail>($"/api/v1/pharmacy/ward-indents/{indent.Id}?storeId={store}")).Lines.ShouldHaveSingleItem();
        var issued = await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", new IpIssueRequest(
            store, indent.Id, null, null, null, null, [new IpIssueLineInput(paracetamol, 2m, null, line.Id, null, null, false)], ConfirmControlledDrugs: false));
        issued.TotalAmount.ShouldBeGreaterThan(0m);
        var charge = (await PharmacyChargesAsync(billing, raviStay.Id)).ShouldHaveSingleItem();
        charge.Quantity.ShouldBe(2m);
        charge.VisitId.ShouldBe(raviStay.VisitId, "the indent, sent with no visit, is charged to the stay's own visit");
        (await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", DirectIssue(store, ravi.Id, raviStay, paracetamol)))
            .TotalAmount.ShouldBeGreaterThan(0m, "a direct issue to his own stay goes too");
        (await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", DirectIssue(store, ravi.Id, raviStay, paracetamol, raviStay.VisitId)))
            .TotalAmount.ShouldBeGreaterThan(0m, "and one naming the stay's own visit");
        (await PharmacyChargesAsync(billing, raviStay.Id)).ShouldAllBe(c => c.VisitId == raviStay.VisitId);

        // Meena goes home: her stay takes no more indents or issues.
        await InitiateAndClearAsync(server, nurse, meenaStay.Id);
        (await nurse.PostAsync<DischargeResult>(Complete(meenaStay.Id), new CompleteDischargeRequest(DischargeType.Normal, null, "Discharged home", NotifyPatient: false)))
            .Status.ShouldBe(AdmissionStatus.Discharged);
        (await RefusalAsync(nurse, HttpMethod.Post, "/api/v1/pharmacy/ward-indents", Indent(meena.Id, meenaStay, paracetamol)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "admission.closed"));
        (await RefusalAsync(pharmacist, HttpMethod.Post, "/api/v1/pharmacy/ip-issues", DirectIssue(store, meena.Id, meenaStay, paracetamol)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "admission.closed"));
        (await PharmacyRecordsOfAsync(meena.Id)).ShouldBe((0, 0));
        (await PharmacyChargesAsync(billing, meenaStay.Id)).ShouldBeEmpty();
        await CleanBedAsync(nurse, meenaStay.Id);
    }

    [Fact]
    public async Task A_lab_order_and_an_in_patient_prescription_go_only_on_the_patients_own_stay()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var (_, storeKeeper) = await PharmacyAsync();
        var paracetamol = await MedicineAsync(storeKeeper);
        var (ravi, raviStay) = await AdmitAsync(server, frontOffice, doctor);
        var (meena, meenaStay) = await AdmitAsync(server, frontOffice, doctor);
        var crp = (await doctor.GetAsync<List<ServiceItemDto>>("/api/v1/masters/lookups/services?search=LAB-CRP")).Single(s => s.Code == "LAB-CRP").Id;

        // A lab order for Ravi naming Meena's admission, and an in-patient prescription for Ravi naming it: refused, nothing stored.
        PlaceOrderRequest Order(Guid patientId, AdmissionCreated stay) => new(
            patientId, EncounterId: null, stay.VisitId, stay.Id, OrderPriority.Routine, "Fever for three days", [new OrderLineRequest(crp, null)], OrderSetId: null,
            ConfirmDuplicates: true);
        CreatePrescriptionRequest Prescription(Guid patientId, AdmissionCreated stay) => new(
            patientId, EncounterId: null, VisitId: null, AdmissionId: stay.Id, IsInpatient: true, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(
                    paracetamol, "Paracetamol 650 mg Tablet", "Paracetamol", Strength: "650 mg", "Tablet", Route: "PO", Dose: "1 tab", DoseFrequency.BD,
                    CustomFrequency: null, DosesPerDay: null, 2, Quantity: 4, Instructions: null, IsControlledDrug: false, ControlledSchedule: null),
            ]);
        await WrongFieldAsync(doctor, "/api/v1/clinical/orders", Order(ravi.Id, meenaStay) with { VisitId = null }, "admissionId");
        await WrongFieldAsync(doctor, "/api/v1/clinical/prescriptions", Prescription(ravi.Id, meenaStay), "admissionId");
        (await OrdersAndPrescriptionsOfAsync(ravi.Id)).ShouldBe((0, 0));
        (await OrdersAndPrescriptionsOfAsync(meena.Id)).ShouldBe((0, 0));

        // The right pair goes.
        (await doctor.PostAsync<OrderDto>("/api/v1/clinical/orders", Order(ravi.Id, raviStay))).AdmissionId.ShouldBe(raviStay.Id);
        (await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", Prescription(ravi.Id, raviStay))).AdmissionId.ShouldBe(raviStay.Id);
        (await OrdersAndPrescriptionsOfAsync(ravi.Id)).ShouldBe((1, 1));
        (await OrdersAndPrescriptionsOfAsync(meena.Id)).ShouldBe((0, 0));

        // A draft written while Meena's stay went on is not signed once the stay has ended (here cancelled): it stays a draft and
        // nothing reaches the pharmacy.
        var draft = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", Prescription(meena.Id, meenaStay));
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        await admin.PostAsync($"/api/v1/inpatient/admissions/{meenaStay.Id}/cancel", new CancelAdmissionRequest("Admitted in error, the patient went home from casualty"));
        using (var refused = await doctor.SendRawAsync(HttpMethod.Post, $"/api/v1/clinical/prescriptions/{draft.Id}/sign",
                   new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, draft.Version)))
        {
            var text = await refused.Content.ReadAsStringAsync(Ct);
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, text);
            (await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString().ShouldBe("admission.cancelled", text);
        }

        (await doctor.GetAsync<PrescriptionDto>($"/api/v1/clinical/prescriptions/{draft.Id}")).Status.ShouldBe(PrescriptionStatus.Draft);
    }

    /// <summary>The patient's clinical orders and prescriptions, in every facility.</summary>
    private async Task<(int Orders, int Prescriptions)> OrdersAndPrescriptionsOfAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        return (await db.Set<ClinicalOrder>().IgnoreQueryFilters().CountAsync(o => o.PatientId == patientId, Ct),
            await db.Set<Prescription>().IgnoreQueryFilters().CountAsync(p => p.PatientId == patientId, Ct));
    }

    /// <summary>The request is refused as a wrong <paramref name="field"/>: 400 with a field error on it.</summary>
    private static async Task WrongFieldAsync(ApiClient api, string path, object body, string field)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, text);
        (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("errors").TryGetProperty(field, out _).ShouldBeTrue(text);
    }

    private static RaiseWardIndentRequest Indent(Guid patientId, AdmissionCreated stay, Guid itemId, Guid? visitId = null) => new(
        patientId, stay.Id, visitId, "General ward (men)", null, IndentUrgency.Routine, null, null, [new WardIndentLineInput(itemId, 2m, null)]);

    private static IpIssueRequest DirectIssue(Guid store, Guid patientId, AdmissionCreated stay, Guid itemId, Guid? visitId = null) => new(
        store, null, null, patientId, stay.Id, visitId, [new IpIssueLineInput(itemId, 1m, null, null, null, null, false)], ConfirmControlledDrugs: false);

    /// <summary>The request is refused as a wrong admission: 400 with a field error on <c>admissionId</c>.</summary>
    private static async Task WrongAdmissionAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, text);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("errors");
        errors.GetProperty("admissionId")[0].GetString().ShouldNotBeNull().ShouldContain("not this patient's");
    }

    /// <summary>The patient's ward indents and IP issues, in every facility.</summary>
    private async Task<(int Indents, int Issues)> PharmacyRecordsOfAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        return (await db.Set<WardIndent>().IgnoreQueryFilters().CountAsync(i => i.PatientId == patientId, Ct),
            await db.Set<IpIssue>().IgnoreQueryFilters().CountAsync(i => i.PatientId == patientId, Ct));
    }

    /// <summary>The stay's charges for medicines issued by the IP pharmacy.</summary>
    private static async Task<List<ChargeDto>> PharmacyChargesAsync(ApiClient billing, Guid admissionId) =>
        [.. (await billing.GetAsync<PagedResult<ChargeDto>>($"/api/v1/billing/charges?admissionId={admissionId}&pageSize=200")).Items
            .Where(c => c.ServiceCode == InpatientPharmacyService.MedicinesServiceCode)];

    private async Task<(Guid Store, ApiClient StoreKeeper)> PharmacyAsync()
    {
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        return ((await storeKeeper.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "IPPH").Id, storeKeeper);
    }

    /// <summary>A tablet of Schedule H (neither controlled nor high-alert), counted by the tablet.</summary>
    private static async Task<Guid> MedicineAsync(ApiClient storeKeeper) =>
        (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: $"Paracetamol 650 mg Tablet {Letters(6)}", GenericName: "Paracetamol", BrandName: null, Type: ItemType.Drug, CategoryId: null,
            Strength: "650 mg", DosageForm: "Tablet", PackSize: null, BaseUnit: "TAB", PurchaseUnit: "TAB", PurchaseUnitFactor: 1, HsnCode: "300490", GstRate: 5m,
            Schedule: DrugSchedule.H, IsControlled: false, IsColdChain: false, VedClass: VedClass.Essential, ReorderLevel: 0, ReorderQuantity: 0, MinimumStock: 0,
            MaximumStock: 0, Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null)))
        .GetProperty("id").GetGuid();

    /// <summary>The store receives <paramref name="units"/> at ₹4 each; someone else posts it.</summary>
    private async Task ReceiveAsync(ApiClient storeKeeper, Guid storeId, Guid itemId, decimal units)
    {
        var vendor = (await storeKeeper.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD");
        var today = server.Today;
        await GoodsReceipts.IntoStockAsync(server, storeKeeper, new CreateGoodsReceiptRequest(
            vendor.Id, storeId, null, $"INV-{Letters(10)}", today, today, null,
            [new GoodsReceiptLineInput(itemId, null, $"B{Letters(8)}", null, today.AddYears(2), units, 0m, 2m, 4m, 0m, null, AcceptShortExpiry: false)],
            SendForApproval: true));
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))));
}
