using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Emr;
using HyFib.HealthCare360.Modules.Clinical.Features.Flags;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// No dose is charted as given from a batch that had expired by the day it was given (PH-3, MAR half, review of 2 December
/// 2026): neither an extra dose given now nor a dose on the round recorded as given. A dose from an in-date pack of the same
/// medicine is charted as before. The batch is the one the nurse records, or the one the pharmacy issued the dose from, and
/// its number is matched whatever its case, on the ordered item or another brand of the same generic medicine, as the pharmacy
/// may issue one in the ordered one's place.
/// </summary>
public sealed class ExpiredBatchDoseTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_dose_from_an_expired_batch_is_not_charted_as_given_and_one_from_an_in_date_batch_is()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).Single(d => d.Code == "DRG-PCM500");

        // The doctor's own order, paracetamol three times a day: its doses are on the round.
        var order = await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{stay.Id}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: paracetamol.Id, DrugName: paracetamol.Name, GenericName: paracetamol.GenericName, Strength: paracetamol.Strength, Dose: "1 tab",
            Route: "Oral", Frequency: "TDS", DurationDays: 3, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null));

        // The ward has two packs: one whose batch expired yesterday, and one in date.
        var expired = await BatchAsync(stay.Id, paracetamol.Id, server.Today.AddDays(-1));
        var inDate = await BatchAsync(stay.Id, paracetamol.Id, server.Today.AddYears(1));

        // An extra dose given now from the expired pack is refused, saying which batch expired and when.
        var refused = await RefusalAsync(nurse, $"/api/v1/nursing/admissions/{stay.Id}/mar", Extra(order.Id, expired));
        refused.Code.ShouldBe("medication.batch_expired");
        refused.Message.ShouldBe(
            $"Batch {expired} of {paracetamol.Name} expired on {server.Today.AddDays(-1).ToString("dd-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture)}. "
            + "Give the dose from an in-date pack and record its batch number.");

        // A dose on the round recorded as given from it is refused too; from the in-date pack it is charted.
        var due = await FirstDueAsync(order.Id);
        (await RefusalAsync(nurse, $"/api/v1/nursing/mar/{due.Id}/record", Given(expired, due.Version))).Code.ShouldBe("medication.batch_expired");
        var given = await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/mar/{due.Id}/record", Given(inDate, due.Version));
        (given.Status, given.BatchNumber).ShouldBe((MarStatus.Given, inDate));

        // So is an extra dose from the in-date pack, and one with no batch recorded (the patient's own medicine, say). An extra dose
        // keeps off the doses of its order near it (SRS revision 2.7), so each earlier one is charted as given hours before.
        await GivenAtAsync(given.Id, DateTimeOffset.UtcNow.AddHours(-12));
        var extra = await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/admissions/{stay.Id}/mar", Extra(order.Id, inDate));
        extra.Status.ShouldBe(MarStatus.Given);
        await GivenAtAsync(extra.Id, DateTimeOffset.UtcNow.AddHours(-6));
        (await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/admissions/{stay.Id}/mar", Extra(order.Id, null))).Status.ShouldBe(MarStatus.Given);
    }

    [Fact]
    public async Task The_batch_of_another_brand_of_the_medicine_or_written_in_small_letters_is_checked_too()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).Single(d => d.Code == "DRG-PCM500");
        var order = await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{stay.Id}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: paracetamol.Id, DrugName: paracetamol.Name, GenericName: paracetamol.GenericName, Strength: paracetamol.Strength, Dose: "1 tab",
            Route: "Oral", Frequency: "TDS", DurationDays: 3, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null));

        // The pharmacy supplied another brand of paracetamol in its place, from a batch that has since expired.
        var substitute = await MedicineAsync(storeKeeper, "Paracetamol 500 mg Tablet", "Paracetamol", "Tablet", "TAB");
        var substituted = await BatchAsync(stay.Id, substitute, server.Today.AddDays(-1));
        (await RefusalAsync(nurse, $"/api/v1/nursing/admissions/{stay.Id}/mar", Extra(order.Id, substituted))).Code.ShouldBe("medication.batch_expired");

        // A batch number written in small letters, with spaces around it, is the same batch.
        var expired = await BatchAsync(stay.Id, paracetamol.Id, server.Today.AddDays(-1));
        var due = await FirstDueAsync(order.Id);
        (await RefusalAsync(nurse, $"/api/v1/nursing/mar/{due.Id}/record", Given($" {expired.ToLowerInvariant()} ", due.Version))).Code
            .ShouldBe("medication.batch_expired");
    }

    [Fact]
    public async Task A_dose_the_pharmacy_issued_is_not_charted_as_given_once_its_batch_has_expired()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var storeKeeper = await server.SignInAsync(Users.HospitalAdmin);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);

        // The IP pharmacy stocks a new injection, in date when it is received.
        var store = (await storeKeeper.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "IPPH").Id;
        var pantoprazole = await MedicineAsync(storeKeeper, "Pantoprazole 40 mg Injection", "Pantoprazole", "Injection", "VIAL");
        await ReceiveAsync(storeKeeper, store, pantoprazole, 10m);

        // Inj. Pantoprazole 40 mg IV once a day for 5 days, signed for the stay: on the chart, with no dose until it is supplied.
        var draft = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient.Id, EncounterId: null, VisitId: null, AdmissionId: stay.Id, IsInpatient: true, PractitionerId: null, Notes: null, Advice: null,
            RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(
                    pantoprazole, "Pantoprazole 40 mg Injection", "Pantoprazole", "40 mg", "Injection", Route: "IV", Dose: "40 mg", DoseFrequency.OD,
                    CustomFrequency: null, DosesPerDay: null, 5, Quantity: 5, Instructions: null, IsControlledDrug: false, ControlledSchedule: null),
            ]));
        var signed = (await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{draft.Id}/sign",
            new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, draft.Version))).Prescription;
        var order = (await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{stay.Id}/medication-orders"))
            .Single(o => o.PrescriptionId == signed.Id);

        // The nurse indents the five vials for it and the pharmacist issues them: the doses on the round carry the issued batch.
        await IndentAndIssueAsync(nurse, pharmacist, store, patient.Id, stay, pantoprazole, 5m, signed.Id);
        var due = await FirstDueAsync(order.Id);
        var issued = due.Batch.ShouldNotBeNull();

        // The batch has expired by the time the dose is given. Recorded as given with no batch named, the issued one is
        // checked, and the dose is refused.
        await ExpireAsync(pantoprazole, issued, server.Today.AddDays(-1));
        var refused = await RefusalAsync(nurse, $"/api/v1/nursing/mar/{due.Id}/record", Given(null, due.Version));
        refused.Code.ShouldBe("medication.batch_expired");
        refused.Message.ShouldNotBeNull().ShouldStartWith($"Batch {issued} of ");

        // So is a blank batch number, or one of spaces: it names no batch, and the dose would keep the issued one, expired.
        foreach (var blank in new[] { "", "   " })
        {
            var blankRefused = await RefusalAsync(nurse, $"/api/v1/nursing/mar/{due.Id}/record", Given(blank, due.Version));
            (blankRefused.Code, blankRefused.Message).ShouldBe(("medication.batch_expired", refused.Message));
        }

        // Given from an in-date pack, with its batch recorded, it is charted.
        var inDate = await BatchAsync(stay.Id, pantoprazole, server.Today.AddYears(1));
        var given = await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/mar/{due.Id}/record", Given(inDate, due.Version));
        (given.Status, given.BatchNumber).ShouldBe((MarStatus.Given, inDate));
    }

    [Fact]
    public async Task A_dose_from_a_batch_recalled_or_held_after_it_reached_the_ward_is_not_charted_as_given()
    {
        // Recalls and holds were enforced only at store issue, so a pack already on the ward was still given (medication-safety-5,
        // review of 4 December 2026).
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).Single(d => d.Code == "DRG-PCM500");
        var order = await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{stay.Id}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: paracetamol.Id, DrugName: paracetamol.Name, GenericName: paracetamol.GenericName, Strength: paracetamol.Strength, Dose: "1 tab",
            Route: "Oral", Frequency: "TDS", DurationDays: 3, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null));
        var recalled = await BatchAsync(stay.Id, paracetamol.Id, server.Today.AddYears(1));
        var held = await BatchAsync(stay.Id, paracetamol.Id, server.Today.AddYears(1));
        var mar = $"/api/v1/nursing/admissions/{stay.Id}/mar";

        // In date and issuable when it reached the ward; recalled by the manufacturer since.
        await HoldAsync(paracetamol.Id, recalled, b => b.Block("Manufacturer recall: dissolution failure", recall: true).IsSuccess.ShouldBeTrue());
        var refused = await RefusalAsync(nurse, mar, Extra(order.Id, recalled));
        refused.Code.ShouldBe("medication.batch_recalled");
        refused.Message.ShouldNotBeNull().ShouldContain("dissolution failure");
        var due = await FirstDueAsync(order.Id);
        (await RefusalAsync(nurse, $"/api/v1/nursing/mar/{due.Id}/record", Given($" {recalled.ToLowerInvariant()} ", due.Version))).Code
            .ShouldBe("medication.batch_recalled");

        // Held after the store's fridge went out of range.
        await HoldAsync(paracetamol.Id, held, b => b.HoldForColdChain("Excursion to 14 °C in the IP pharmacy fridge"));
        (await RefusalAsync(nurse, mar, Extra(order.Id, held))).Code.ShouldBe("medication.batch_held");

        // Released, the pack is given.
        await HoldAsync(paracetamol.Id, recalled, b => b.Unblock());
        (await nurse.PostAsync<MarEntryDto>(mar, Extra(order.Id, recalled))).Status.ShouldBe(MarStatus.Given);
    }

    [Fact]
    public async Task Medication_safety_5_a_dose_from_a_batch_recalled_after_it_reached_the_ward_is_not_charted_as_given()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).Single(d => d.Code == "DRG-PCM500");
        var order = await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{stay.Id}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: paracetamol.Id, DrugName: paracetamol.Name, GenericName: paracetamol.GenericName, Strength: paracetamol.Strength, Dose: "1 tab",
            Route: "Oral", Frequency: "TDS", DurationDays: 3, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null));

        // The batch is in date, and is then put on a recall hold after it has reached the ward.
        var batch = await BatchAsync(stay.Id, paracetamol.Id, server.Today.AddYears(1));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            foreach (var row in await db.Set<StockBatch>().IgnoreQueryFilters().Where(b => b.ItemId == paracetamol.Id && b.BatchNumber == batch).ToListAsync(Ct))
            {
                row.Block("Manufacturer recall", recall: true).IsSuccess.ShouldBeTrue();
            }

            await db.SaveChangesAsync(Ct);
        }

        var due = await FirstDueAsync(order.Id);
        using var response = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/nursing/mar/{due.Id}/record", Given(batch, due.Version));
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, "a recalled batch is not given: " + await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Medication_safety_3_a_second_extra_dose_of_a_weekly_order_within_minutes_is_refused()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var paracetamol = (await doctor.GetAsync<List<PrescribableDrug>>("/api/v1/emr/drugs?search=Paracetamol")).Single(d => d.Code == "DRG-PCM500");
        var weekly = await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{stay.Id}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: paracetamol.Id, DrugName: paracetamol.Name, GenericName: paracetamol.GenericName, Strength: paracetamol.Strength, Dose: "1 tab",
            Route: "Oral", Frequency: "Weekly", DurationDays: 28, StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null));

        (await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/admissions/{stay.Id}/mar", Extra(weekly.Id, null))).Status.ShouldBe(MarStatus.Given);

        using var again = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/nursing/admissions/{stay.Id}/mar", Extra(weekly.Id, null));
        again.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, "a weekly dose charted twice in minutes is refused: " + await again.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Medication_safety_4_a_typed_extra_dose_of_a_penicillin_for_a_patient_with_a_penicillin_allergy_is_not_charted_without_a_safety_check()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        // From the test's own address: the witness's password counts against the address's sign-in limit (as in MarWitnessTests).
        var nurse = server.FromOwnAddress(await server.SignInAsync(Users.Nurse));
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        await doctor.PostAsync<AllergyDto>($"/api/v1/emr/patients/{patient.Id}/allergies",
            new RecordAllergyRequest("Penicillin", AllergyType.Drug, "Anaphylaxis", AllergySeverity.Anaphylaxis, null, null));

        await server.SignInAsync(Users.SecondNurse);
        // A dose with no order is witnessed: a second nurse confirms at the screen.
        var witness = await nurse.PostAsync<WitnessConfirmed>("/api/v1/auth/witness",
            new { userName = Users.SecondNurse, password = server.Password, code = (string?)null, purpose = "mar.dose", patientId = (Guid?)patient.Id });
        using var response = await nurse.SendRawAsync(HttpMethod.Post, $"/api/v1/nursing/admissions/{stay.Id}/mar", new AddAdHocDoseRequest(
            null, "Amoxicillin 500 mg Capsule", "500 mg", "Oral", null, GivenNow: true, Reason: "Chest infection", BatchNumber: null,
            WitnessConfirmationId: witness.ConfirmationId, Notes: null));

        // Whatever the refusal (the safety block, or an override reason asked for), the dose is not charted as given with no check.
        response.IsSuccessStatusCode.ShouldBeFalse("an amoxicillin dose was charted as given for a patient with anaphylaxis to penicillin: " + await response.Content.ReadAsStringAsync(Ct));
    }

    // ------------------------------------------------------------------ steps

    /// <summary>Every stock row of the item's batch changed as <paramref name="change"/> says: put on a recall or hold, or released.</summary>
    private async Task HoldAsync(Guid itemId, string batch, Action<StockBatch> change)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var rows = await db.Set<StockBatch>().IgnoreQueryFilters().Where(b => b.ItemId == itemId && b.BatchNumber == batch).ToListAsync(Ct);
        rows.ShouldNotBeEmpty();
        rows.ForEach(change);
        await db.SaveChangesAsync(Ct);
    }

    private static AddAdHocDoseRequest Extra(Guid orderId, string? batch) =>
        new(orderId, null, "1 tab", "Oral", null, GivenNow: true, Reason: "Fever 101 F", BatchNumber: batch, WitnessConfirmationId: null, Notes: null);

    private static RecordAdministrationRequest Given(string? batch, uint version) => new(MarStatus.Given, null, null, batch, null, null, version);

    /// <summary>A batch of the item in a store of the stay's facility, with the expiry given, under a number of the test's own.</summary>
    private async Task<string> BatchAsync(Guid admissionId, Guid itemId, DateOnly expiry)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facilityId = await db.Set<Admission>().IgnoreQueryFilters().Where(a => a.Id == admissionId).Select(a => a.FacilityId).SingleAsync(Ct);
        var storeId = await db.Set<Store>().IgnoreQueryFilters().Where(s => s.FacilityId == facilityId).OrderBy(s => s.Code).Select(s => s.Id).FirstAsync(Ct);
        var number = "T" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        db.Add(new StockBatch
        {
            FacilityId = facilityId,
            StoreId = storeId,
            ItemId = itemId,
            BatchNumber = number,
            ExpiryDate = expiry,
            Mrp = 2m,
            PurchaseRate = 1m,
            GstRate = 12m,
            ReceivedOn = expiry.AddYears(-2),
        });
        await db.SaveChangesAsync(Ct);
        return number;
    }

    /// <summary>The dose charted as given at <paramref name="at"/>, as one written up from paper after a downtime would be.</summary>
    private async Task GivenAtAsync(Guid entryId, DateTimeOffset at)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var dose = await db.Set<MedicationAdministration>().IgnoreQueryFilters().SingleAsync(d => d.Id == entryId, Ct);
        (dose.ScheduledAt, dose.AdministeredAt) = (at, at);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Every stock row of the item's batch now expires on <paramref name="expiry"/>, as if that much time had passed.</summary>
    private async Task ExpireAsync(Guid itemId, string batch, DateOnly expiry)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<StockBatch>().IgnoreQueryFilters()
            .Where(b => b.ItemId == itemId && b.BatchNumber == batch)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.ExpiryDate, (DateOnly?)expiry), Ct);
        rows.ShouldBeGreaterThan(0);
    }

    /// <summary>
    /// The order's first dose on the round, still due, brought to its round now so the test does not depend on the hour, with its
    /// version and the batch it was issued from.
    /// </summary>
    private async Task<(Guid Id, uint Version, string? Batch)> FirstDueAsync(Guid orderId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var dose = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationAdministration>().IgnoreQueryFilters().AsNoTracking()
            .Where(d => d.MedicationOrderId == orderId && d.Status == MarStatus.Due)
            .OrderBy(d => d.ScheduledAt)
            .Select(d => new { d.Id, d.Version, d.BatchNumber })
            .FirstAsync(Ct);
        return (dose.Id, await MarDoses.DueNowAsync(server, dose.Id), dose.BatchNumber);
    }

    /// <summary>A medicine of Schedule H (neither controlled nor high-alert), of the test's own, counted by <paramref name="unit"/>.</summary>
    private static async Task<Guid> MedicineAsync(ApiClient storeKeeper, string name, string generic, string form, string unit) =>
        (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: $"{name} {Letters(6)}", GenericName: generic, BrandName: null, Type: ItemType.Drug,
            CategoryId: null, Strength: null, DosageForm: form, PackSize: null, BaseUnit: unit, PurchaseUnit: unit, PurchaseUnitFactor: 1, HsnCode: "300490",
            GstRate: 5m, Schedule: DrugSchedule.H, IsControlled: false, IsColdChain: false, VedClass: VedClass.Essential, ReorderLevel: 0, ReorderQuantity: 0,
            MinimumStock: 0, MaximumStock: 0, Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null)))
        .GetProperty("id").GetGuid();

    /// <summary>The store receives <paramref name="units"/> of one batch, in date for two years; someone else posts it.</summary>
    private async Task ReceiveAsync(ApiClient storeKeeper, Guid storeId, Guid itemId, decimal units)
    {
        var vendor = (await storeKeeper.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD");
        var today = server.Today;
        await GoodsReceipts.IntoStockAsync(server, storeKeeper, new CreateGoodsReceiptRequest(
            vendor.Id, storeId, null, $"INV-{Letters(10)}", today, today, null,
            [new GoodsReceiptLineInput(itemId, null, $"B{Letters(8)}", null, today.AddYears(2), units, 0m, 20m, 40m, 0m, null, AcceptShortExpiry: false)],
            SendForApproval: true));
    }

    /// <summary>The nurse indents the medicine for the patient's prescription; the pharmacist issues it.</summary>
    private static async Task IndentAndIssueAsync(ApiClient nurse, ApiClient pharmacist, Guid store, Guid patientId, AdmissionCreated stay,
        Guid itemId, decimal quantity, Guid prescriptionId)
    {
        var indent = await nurse.PostAsync<PharmacyDocumentCreated>("/api/v1/pharmacy/ward-indents", new RaiseWardIndentRequest(
            patientId, stay.Id, stay.VisitId, "General ward (men)", stay.BedLabel, IndentUrgency.Stat, prescriptionId, null,
            [new WardIndentLineInput(itemId, quantity, null)]));
        var line = (await pharmacist.GetAsync<WardIndentDetail>($"/api/v1/pharmacy/ward-indents/{indent.Id}?storeId={store}")).Lines.ShouldHaveSingleItem();
        await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", new IpIssueRequest(
            store, indent.Id, null, patientId, stay.Id, stay.VisitId, [new IpIssueLineInput(itemId, quantity, null, line.Id, null, null, false)],
            ConfirmControlledDrugs: false));
    }

    /// <summary>The code and message the request is refused with, as unprocessable.</summary>
    private static async Task<(string? Code, string? Message)> RefusalAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
        return (problem.GetProperty("code").GetString(), problem.GetProperty("detail").GetString());
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))));
}
