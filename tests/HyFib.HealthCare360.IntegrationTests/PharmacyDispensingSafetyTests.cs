using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Flags;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Refills;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Items;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaymentMode = HyFib.HealthCare360.Modules.Pharmacy.Domain.PaymentMode;
using SalePayment = HyFib.HealthCare360.Modules.Pharmacy.Domain.SalePayment;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What the pharmacy hands over gets the allergy and interaction check an e-prescription gets at signing, over the real API.
/// A refill of amoxicillin for a patient found allergic to penicillin since the prescription was signed is not queued, nor
/// dispensed, until the pharmacist gives the clinical reason, which is audited at Critical; a counter sale is checked against
/// the patient's allergies, and a walk-in customer's lines against each other. Warnings go ahead without a reason, shown
/// before (the check endpoints) and after (the response), and are audited as shown. What the pharmacy dispensed to the
/// patient in the last 30 days counts among what they take (warfarin kept up on refills meets a counter sale of aspirin), and
/// an e-prescription dispensed more than a day after it was signed is checked again, what its prescriber overrode at signing
/// acknowledged. A substitute of another release than the one prescribed is refused until the pharmacist gives the clinical
/// reason, audited as well.
/// </summary>
public sealed class PharmacyDispensingSafetyTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_refill_for_a_patient_found_allergic_since_is_queued_and_dispensed_only_with_a_reason_audited_at_critical()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var storeKeeper = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var name = $"Amoxicillin 500 mg Capsule {Letters(6)}";

        // Forty capsules at ₹8 in the OP pharmacy; the patient has no allergy on record when the doctor prescribes them.
        var store = await StoreAsync(storeKeeper);
        var amoxicillin = await MedicineAsync(storeKeeper, name, "Amoxicillin", "500 mg", "Capsule", "CAP");
        await OwnMedicine.ReceiveAsync(server, storeKeeper, store, amoxicillin, 40m, mrp: 8m);
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;
        var signed = await SignedAsync(doctor, patient,
            new PrescriptionItemRequest(amoxicillin, name, "Amoxicillin", "500 mg", "Capsule", "Oral", "1", DoseFrequency.TDS, null, null, 5, 15m, null, false, null));

        // Dispensed, and refills authorised for the chronic course.
        var entry = await EntryAsync(pharmacist, signed.PrescriptionNumber, store);
        await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{entry.Id}/dispense", Dispense(store, entry, amoxicillin, 15m, 120m));
        await pharmacist.PostAsync($"/api/v1/pharmacy/queue/{entry.Id}/refills",
            new AuthorizeRefillsRequest(2, IndiaToday().AddDays(60), "Dr. Rao on the telephone, chronic course"));

        // Since then the patient was found allergic to penicillin; a refill is asked for at the counter.
        await nurse.PostAsync<JsonElement>($"/api/v1/emr/patients/{patient}/allergies",
            new RecordAllergyRequest("Penicillins", AllergyType.Drug, "Urticaria and wheeze after a course in October", AllergySeverity.Severe, null, null));
        var request = await pharmacist.PostAsync<RefillRequestCreated>("/api/v1/pharmacy/refills", new CreateRefillRequest(entry.Id, null, "Asked for at the counter"));
        var approve = $"/api/v1/pharmacy/refills/{request.Id}/approve";

        // Approved as before, without a body: refused with the allergy, and no refill is used or queued.
        using (var refused = await pharmacist.SendRawAsync(HttpMethod.Post, approve))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
            await ShouldBeBlockedByAsync(refused, "ClassAllergy");
        }

        (await pharmacist.GetAsync<QueueEntryDetail>($"/api/v1/pharmacy/queue/{entry.Id}")).RefillsUsed.ShouldBe(0);
        using (var tooShort = await pharmacist.SendRawAsync(HttpMethod.Post, approve, new ApproveRefillRequest(SafetyOverrideReason: "Checked")))
        {
            tooShort.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        // With the clinical reason it is queued, and the override is in the audit trail at Critical, with the allergy.
        const string queued = "Allergist confirmed a non-IgE rash; tolerated amoxicillin last month under observation";
        var refillEntryId = (await pharmacist.PostAsync<JsonElement>(approve, new ApproveRefillRequest(SafetyOverrideReason: queued))).GetProperty("queueEntryId").GetGuid();
        var audit = await AuditAsync("pharmacy.safety_override", request.Id);
        (audit.Severity, audit.PatientId).ShouldBe((AuditSeverity.Critical, (Guid?)patient));
        audit.Summary.ShouldNotBeNull().ShouldContain(queued);
        audit.Details.ShouldNotBeNull().ShouldContain("ClassAllergy");

        // Checked again when it is dispensed: refused without a reason, dispensed with one, and that is audited too.
        var refill = await EntryAsync(pharmacist, refillEntryId, store);
        refill.RefillOfEntryId.ShouldBe(entry.Id);
        using (var held = await pharmacist.SendRawAsync(HttpMethod.Post, $"/api/v1/pharmacy/queue/{refill.Id}/dispense",
                   Dispense(store, refill, amoxicillin, 15m, 120m)))
        {
            held.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await held.Content.ReadAsStringAsync(Ct));
            await ShouldBeBlockedByAsync(held, "ClassAllergy");
        }

        const string dispensed = "Same course as last month, patient counselled to stop and come back at any rash";
        var sold = await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{refill.Id}/dispense",
            Dispense(store, refill, amoxicillin, 15m, 120m) with { SafetyOverrideReason = dispensed });
        sold.NetAmount.ShouldBe(120m);
        var dispensedAudit = await AuditAsync("pharmacy.safety_override", sold.Id);
        (dispensedAudit.Severity, dispensedAudit.PatientId).ShouldBe((AuditSeverity.Critical, (Guid?)patient));
        dispensedAudit.Summary.ShouldNotBeNull().ShouldContain(dispensed);
    }

    [Fact]
    public async Task A_counter_sale_is_checked_against_the_patients_allergies_and_a_walk_in_customers_lines_against_each_other()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var prescription = new ExternalPrescription("Dr. Kavitha Rao", "TNMC 54321", IndiaToday(), "RX-7781");

        // Amoxicillin sold to a registered patient allergic to penicillin: refused, then sold with the reason, audited.
        var amoxicillin = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, name: $"Amoxicillin 500 mg Tablet {Letters(6)}",
            schedule: DrugSchedule.H, genericName: "Amoxicillin");
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;
        await nurse.PostAsync<JsonElement>($"/api/v1/emr/patients/{patient}/allergies",
            new RecordAllergyRequest("Penicillins", AllergyType.Drug, "Anaphylaxis in 2019", AllergySeverity.Anaphylaxis, null, null));
        var toPatient = new CounterSaleRequest(amoxicillin.StoreId, patient, null, null, prescription,
            [new CounterSaleLine(amoxicillin.ItemId, 1m, amoxicillin.Batch.BatchId)], 0m, [new SalePayment(PaymentMode.Cash, 32m, null)], false);
        using (var refused = await pharmacist.SendRawAsync(HttpMethod.Post, "/api/v1/pharmacy/sales/counter", toPatient))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
            await ShouldBeBlockedByAsync(refused, "ClassAllergy");
        }

        const string sold = "Desensitised under the allergist; this course is given on the ward with adrenaline ready";
        var sale = await pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", toPatient with { SafetyOverrideReason = sold });
        var audit = await AuditAsync("pharmacy.safety_override", sale.Id);
        (audit.Severity, audit.PatientId).ShouldBe((AuditSeverity.Critical, (Guid?)patient));
        audit.Summary.ShouldNotBeNull().ShouldContain(sold);

        // A walk-in customer, of whom nothing is on record, buys tramadol and alprazolam together: the lines meet each other.
        var tramadol = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, name: $"Tramadol 50 mg Capsule {Letters(6)}",
            schedule: DrugSchedule.H1, isControlled: true, genericName: "Tramadol");
        var alprazolam = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, name: $"Alprazolam 0.25 mg Tablet {Letters(6)}",
            schedule: DrugSchedule.H1, isControlled: true, genericName: "Alprazolam");
        var walkIn = new CounterSaleRequest(tramadol.StoreId, null, "Walk-in customer, Theni", null, prescription,
            [new CounterSaleLine(tramadol.ItemId, 1m, tramadol.Batch.BatchId), new CounterSaleLine(alprazolam.ItemId, 1m, alprazolam.Batch.BatchId)], 0m,
            [new SalePayment(PaymentMode.Cash, 64m, null)], ConfirmControlledDrugs: true);
        using (var interacting = await pharmacist.SendRawAsync(HttpMethod.Post, "/api/v1/pharmacy/sales/counter", walkIn))
        {
            interacting.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await interacting.Content.ReadAsStringAsync(Ct));
            await ShouldBeBlockedByAsync(interacting, "Interaction");
        }

        const string both = "Prescribed together by the palliative care team, doses reviewed; family counselled";
        var walkInSale = await pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", walkIn with { SafetyOverrideReason = both });
        var walkInAudit = await AuditAsync("pharmacy.safety_override", walkInSale.Id);
        (walkInAudit.Severity, walkInAudit.PatientId).ShouldBe((AuditSeverity.Critical, (Guid?)null));
        walkInAudit.Details.ShouldNotBeNull().ShouldContain("Interaction");
    }

    [Fact]
    public async Task A_substitute_of_another_release_than_prescribed_is_given_only_with_a_reason_audited_at_critical()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var storeKeeper = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var suffix = Letters(6);

        // The doctor prescribes the sustained-release metformin; the pharmacy has only the immediate-release tablet in stock.
        var store = await StoreAsync(storeKeeper);
        var sustained = await MedicineAsync(storeKeeper, $"Metformin SR 500 mg Tablet {suffix}", "Metformin", "500 mg", "Tablet (SR)", "TAB");
        var immediate = await MedicineAsync(storeKeeper, $"Metformin 500 mg Tablet {suffix}", "Metformin", "500 mg", "Tablet", "TAB");
        await OwnMedicine.ReceiveAsync(server, storeKeeper, store, immediate, 30m, mrp: 2m);
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;
        var signed = await SignedAsync(doctor, patient, new PrescriptionItemRequest(
            sustained, $"Metformin SR 500 mg Tablet {suffix}", "Metformin", "500 mg", "Tablet (SR)", "Oral", "1 tablet", DoseFrequency.BD, null, null, 10, 20m, null,
            false, null));
        var entry = await EntryAsync(pharmacist, signed.PrescriptionNumber, store);
        var line = entry.Lines.ShouldHaveSingleItem();
        var substitute = new DispenseRequest(store,
            [new DispenseLineRequest(line.Id, immediate, 20m, null, "The sustained-release tablet is out of stock", PrescriberConsent: true)], null, 0m,
            [new SalePayment(PaymentMode.Cash, 40m, null)], false);

        // Refused, naming the line and both forms, so the screen can ask the pharmacist about it.
        using (var refused = await pharmacist.SendRawAsync(HttpMethod.Post, $"/api/v1/pharmacy/queue/{entry.Id}/dispense", substitute))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
            problem.GetProperty("code").GetString().ShouldBe("pharmacy.substitution_form_mismatch");
            var data = problem.GetProperty("data");
            (data.GetProperty("queueLineId").GetGuid(), data.GetProperty("prescribed").GetString(), data.GetProperty("dispensed").GetString())
                .ShouldBe((line.Id, "tablet (SR)", "tablet (no release marker)"));
        }

        // With the clinical reason it is given, and audited at Critical with both forms.
        const string reason = "Dr. Rao agreed to the plain tablet twice daily with meals until the SR tablet is back";
        var sold = await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{entry.Id}/dispense",
            substitute with { Lines = [substitute.Lines[0] with { FormOverrideReason = reason }] });
        var audit = await AuditAsync("pharmacy.form_override", sold.Id);
        (audit.Severity, audit.PatientId).ShouldBe((AuditSeverity.Critical, (Guid?)patient));
        audit.Summary.ShouldNotBeNull().ShouldContain(reason);
        audit.Summary.ShouldContain("tablet (SR)");
        var item = (await pharmacist.GetAsync<PharmacySaleDetail>($"/api/v1/pharmacy/sales/{sold.Id}")).Items.ShouldHaveSingleItem();
        item.IsSubstitution.ShouldBeTrue();
    }

    [Fact]
    public async Task A_counter_sale_whose_check_finds_only_warnings_goes_ahead_carrying_them_and_they_are_shown_first_and_audited_as_shown()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);

        // Cefalexin for a registered patient allergic to penicillin: a possible cross-sensitivity, a warning that does not stop it.
        var cefalexin = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, name: $"Cefalexin 500 mg Capsule {Letters(6)}",
            schedule: DrugSchedule.H, genericName: "Cefalexin");
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;
        await nurse.PostAsync<JsonElement>($"/api/v1/emr/patients/{patient}/allergies",
            new RecordAllergyRequest("Penicillins", AllergyType.Drug, "Rash after a course in 2024", AllergySeverity.Moderate, null, null));

        // Before the sale the screen is shown the warning.
        var before = await pharmacist.PostAsync<DispensingSafetyCheckResponse>("/api/v1/pharmacy/sales/safety-check",
            new CounterSaleSafetyCheckRequest(patient, [cefalexin.ItemId]));
        (before.Checked, before.IsBlocked).ShouldBe((true, false));
        before.Alerts.ShouldContain(a => a.Kind == "CrossSensitivity" && !a.IsBlocking);

        // Sold without a reason; the response carries the warning, and the sale's audit entry records it shown.
        var sold = await pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", new CounterSaleRequest(cefalexin.StoreId, patient, null, null,
            new ExternalPrescription("Dr. Kavitha Rao", "TNMC 54321", IndiaToday(), "RX-7790"),
            [new CounterSaleLine(cefalexin.ItemId, 1m, cefalexin.Batch.BatchId)], 0m, [new SalePayment(PaymentMode.Cash, 32m, null)], false));
        sold.SafetyAlerts.ShouldContain(a => a.Kind == "CrossSensitivity" && !a.IsBlocking);
        var audit = await AuditAsync("pharmacy.safety_warnings_shown", sold.Id);
        (audit.Severity, audit.PatientId).ShouldBe((AuditSeverity.Warning, (Guid?)patient));
        audit.Details.ShouldNotBeNull().ShouldContain("CrossSensitivity");
    }

    [Fact]
    public async Task A_refill_with_only_a_duplicate_therapy_warning_is_queued_and_dispensed_without_a_reason_carrying_it()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);

        // Paracetamol on a chronic prescription, dispensed and authorised for refills.
        var prescribed = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 40m, name: $"Paracetamol 500 mg Tablet {Letters(6)}");
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;
        var signed = await SignedAsync(doctor, patient, new PrescriptionItemRequest(
            prescribed.ItemId, "Paracetamol 500 mg Tablet", "Paracetamol", "500 mg", "Tablet", "Oral", "1", DoseFrequency.TDS, null, null, 5, 15m, null, false, null));
        var entry = await EntryAsync(pharmacist, signed.PrescriptionNumber, prescribed.StoreId);
        await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{entry.Id}/dispense", Dispense(prescribed.StoreId, entry, prescribed.ItemId, 15m, 480m));
        await pharmacist.PostAsync($"/api/v1/pharmacy/queue/{entry.Id}/refills",
            new AuthorizeRefillsRequest(2, IndiaToday().AddDays(60), "Dr. Rao on the telephone, chronic course"));

        // Since then the patient bought another paracetamol at the counter, over the duplicate-therapy warning.
        var crocin = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, name: $"Crocin 650 Tablet {Letters(6)}");
        var counter = await pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", new CounterSaleRequest(crocin.StoreId, patient, null, null, null,
            [new CounterSaleLine(crocin.ItemId, 1m, crocin.Batch.BatchId)], 0m, [new SalePayment(PaymentMode.Cash, 32m, null)], false));
        counter.SafetyAlerts.ShouldContain(a => a.Kind == "DuplicateTherapy");

        // The refill is shown the duplicate before it is approved (the counter sale; not the prescription it repeats)...
        var request = await pharmacist.PostAsync<RefillRequestCreated>("/api/v1/pharmacy/refills", new CreateRefillRequest(entry.Id, null, "Asked for at the counter"));
        var before = await pharmacist.PostAsync<DispensingSafetyCheckResponse>($"/api/v1/pharmacy/refills/{request.Id}/safety-check");
        (before.Checked, before.IsBlocked).ShouldBe((true, false));
        before.Alerts.ShouldContain(a => a.Kind == "DuplicateTherapy" && a.Message.Contains(counter.InvoiceNumber));

        // ...approved without a reason, the approval carrying it and its audit entry recording it shown...
        var approved = await pharmacist.PostAsync<RefillApproved>($"/api/v1/pharmacy/refills/{request.Id}/approve");
        approved.SafetyAlerts.ShouldContain(a => a.Kind == "DuplicateTherapy");
        (await AuditAsync("pharmacy.safety_warnings_shown", request.Id)).Severity.ShouldBe(AuditSeverity.Warning);

        // ...and dispensed the same way.
        var refill = await EntryAsync(pharmacist, approved.QueueEntryId, prescribed.StoreId);
        var dispensed = await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{refill.Id}/dispense",
            Dispense(prescribed.StoreId, refill, prescribed.ItemId, 15m, 480m));
        dispensed.SafetyAlerts.ShouldContain(a => a.Kind == "DuplicateTherapy");
        (await AuditAsync("pharmacy.safety_warnings_shown", dispensed.Id)).PatientId.ShouldBe(patient);
    }

    [Fact]
    public async Task Warfarin_kept_up_on_refills_after_its_prescription_ran_out_stops_a_counter_sale_of_aspirin()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var storeKeeper = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var name = $"Warf 5 mg Tablet {Letters(6)}";

        // Warfarin for five days, dispensed and authorised for monthly refills.
        var store = await StoreAsync(storeKeeper);
        var warfarin = await MedicineAsync(storeKeeper, name, "Warfarin", "5 mg", "Tablet", "TAB");
        await OwnMedicine.ReceiveAsync(server, storeKeeper, store, warfarin, 30m, mrp: 4m);
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;
        var signed = await SignedAsync(doctor, patient,
            new PrescriptionItemRequest(warfarin, name, "Warfarin", "5 mg", "Tablet", "Oral", "1", DoseFrequency.OD, null, null, 5, 5m, null, false, null));
        var entry = await EntryAsync(pharmacist, signed.PrescriptionNumber, store);
        var first = await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{entry.Id}/dispense", Dispense(store, entry, warfarin, 5m, 20m));
        await pharmacist.PostAsync($"/api/v1/pharmacy/queue/{entry.Id}/refills",
            new AuthorizeRefillsRequest(6, IndiaToday().AddDays(180), "Dr. Rao on the telephone, long-term anticoagulation"));

        // Months later: the prescription's course ran out long ago, and its first dispensing is older than the pharmacy's 30 days.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var signedLongAgo = DateTimeOffset.UtcNow.AddDays(-95);
            await db.Set<Prescription>().IgnoreQueryFilters().Where(p => p.Id == signed.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.SignedAt, signedLongAgo), Ct);
            await db.Set<PharmacyQueueEntry>().IgnoreQueryFilters().Where(e => e.Id == entry.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.SignedAt, signedLongAgo), Ct);
            await db.Set<PharmacySale>().IgnoreQueryFilters().Where(s => s.Id == first.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.SoldAt, signedLongAgo.AddHours(1)), Ct);
        }

        // This month's refill is approved and dispensed: the patient takes warfarin on it.
        var request = await pharmacist.PostAsync<RefillRequestCreated>("/api/v1/pharmacy/refills", new CreateRefillRequest(entry.Id, null, "Monthly refill"));
        var approved = await pharmacist.PostAsync<RefillApproved>($"/api/v1/pharmacy/refills/{request.Id}/approve");
        var refill = await EntryAsync(pharmacist, approved.QueueEntryId, store);
        var refilled = await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{refill.Id}/dispense", Dispense(store, refill, warfarin, 5m, 20m));

        // Aspirin at the counter for the same patient: checked against the warfarin of that refill, shown before and refused.
        var aspirin = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, name: $"Ecosprin 75 mg Tablet {Letters(6)}", genericName: "Aspirin");
        var before = await pharmacist.PostAsync<DispensingSafetyCheckResponse>("/api/v1/pharmacy/sales/safety-check",
            new CounterSaleSafetyCheckRequest(patient, [aspirin.ItemId]));
        before.IsBlocked.ShouldBeTrue("warfarin dispensed on a refill was not counted among what the patient takes");
        before.Alerts.ShouldContain(a => a.Kind == "Interaction" && a.IsBlocking && a.Message.Contains($"already dispensed on {refilled.InvoiceNumber}"));
        using (var refused = await pharmacist.SendRawAsync(HttpMethod.Post, "/api/v1/pharmacy/sales/counter", new CounterSaleRequest(aspirin.StoreId, patient, null, null,
                   null, [new CounterSaleLine(aspirin.ItemId, 1m, aspirin.Batch.BatchId)], 0m, [new SalePayment(PaymentMode.Cash, 32m, null)], false)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
            await ShouldBeBlockedByAsync(refused, "Interaction");
        }
    }

    [Fact]
    public async Task An_e_prescription_dispensed_after_a_day_is_checked_again_what_its_prescriber_overrode_acknowledged_and_anything_new_blocking()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var storeKeeper = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var name = $"Amoxicillin 500 mg Capsule {Letters(6)}";

        // The patient is allergic to penicillins; the doctor prescribes amoxicillin over the alert, giving a reason, and the
        // pharmacist acknowledges the override.
        var store = await StoreAsync(storeKeeper);
        var amoxicillin = await MedicineAsync(storeKeeper, name, "Amoxicillin", "500 mg", "Capsule", "CAP");
        await OwnMedicine.ReceiveAsync(server, storeKeeper, store, amoxicillin, 30m, mrp: 8m);
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;
        await nurse.PostAsync<JsonElement>($"/api/v1/emr/patients/{patient}/allergies",
            new RecordAllergyRequest("Penicillins", AllergyType.Drug, "Rash only, as a child", AllergySeverity.Mild, null, null));
        var draft = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient, EncounterId: null, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 0,
            [new PrescriptionItemRequest(amoxicillin, name, "Amoxicillin", "500 mg", "Capsule", "Oral", "1", DoseFrequency.TDS, null, null, 5, 15m, null, false, null)]));
        var signed = (await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{draft.Id}/sign",
            new SignPrescriptionRequest("Rash only, as a child; tolerated a course last year", AcknowledgeWarnings: true, ConfirmControlledDrugs: false,
                draft.Version))).Prescription;
        var entry = await EntryAsync(pharmacist, signed.PrescriptionNumber, store);
        var line = entry.Lines.ShouldHaveSingleItem();
        await pharmacist.PostAsync($"/api/v1/pharmacy/queue/{entry.Id}/lines/{line.Id}/acknowledge-override",
            new AcknowledgeOverrideRequest("Asked the patient: rash only; counselled to stop and come back if it recurs"));
        var check = $"/api/v1/pharmacy/queue/{entry.Id}/safety-check";
        var chosen = new DispensingSafetyCheckRequest([new DispensingSafetyCheckLine(line.Id, amoxicillin)]);

        // The day it was signed, the dispensing is not checked again.
        (await pharmacist.PostAsync<DispensingSafetyCheckResponse>(check, chosen)).Checked.ShouldBeFalse();

        // Two days later it is: the allergy the prescriber overrode counts as acknowledged, and does not stop it.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PharmacyQueueEntry>().IgnoreQueryFilters()
                .Where(e => e.Id == entry.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.SignedAt, DateTimeOffset.UtcNow.AddDays(-2)), Ct);
        }

        var later = await pharmacist.PostAsync<DispensingSafetyCheckResponse>(check, chosen);
        (later.Checked, later.IsBlocked).ShouldBe((true, false));
        later.Alerts.ShouldContain(a => a.Kind == "ClassAllergy" && !a.IsBlocking && a.AcknowledgedAtSigning);

        // Meanwhile the patient reacted to the first doses elsewhere and an allergy to amoxicillin itself was recorded: new, so it blocks.
        await nurse.PostAsync<JsonElement>($"/api/v1/emr/patients/{patient}/allergies",
            new RecordAllergyRequest("Amoxicillin", AllergyType.Drug, "Urticaria on day two of a course", AllergySeverity.Severe, null, null));
        var dispense = Dispense(store, entry, amoxicillin, 15m, 120m);
        using (var held = await pharmacist.SendRawAsync(HttpMethod.Post, $"/api/v1/pharmacy/queue/{entry.Id}/dispense", dispense))
        {
            held.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await held.Content.ReadAsStringAsync(Ct));
            await ShouldBeBlockedByAsync(held, "Allergy");
        }

        // Dispensed only with the pharmacist's clinical reason, audited at Critical; the response carries what was found.
        const string reason = "Allergist reviewed today: urticaria was viral; continue under observation, adrenaline at hand";
        var sold = await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{entry.Id}/dispense", dispense with { SafetyOverrideReason = reason });
        sold.SafetyAlerts.Select(a => a.Kind).ShouldContain("Allergy");
        sold.SafetyAlerts.ShouldContain(a => a.Kind == "ClassAllergy" && a.AcknowledgedAtSigning);
        var audit = await AuditAsync("pharmacy.safety_override", sold.Id);
        (audit.Severity, audit.PatientId).ShouldBe((AuditSeverity.Critical, (Guid?)patient));
        audit.Summary.ShouldNotBeNull().ShouldContain(reason);
    }

    [Fact]
    public async Task A_refill_is_approved_only_by_someone_who_may_open_the_patients_record_and_the_refusal_carries_no_findings()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var storeKeeper = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var name = $"Amoxicillin 500 mg Capsule {Letters(6)}";

        // A refill is asked for; the patient is then found allergic to penicillin (a finding the approval would show) and made a VIP.
        var store = await StoreAsync(storeKeeper);
        var amoxicillin = await MedicineAsync(storeKeeper, name, "Amoxicillin", "500 mg", "Capsule", "CAP");
        await OwnMedicine.ReceiveAsync(server, storeKeeper, store, amoxicillin, 40m, mrp: 8m);
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;
        var signed = await SignedAsync(doctor, patient,
            new PrescriptionItemRequest(amoxicillin, name, "Amoxicillin", "500 mg", "Capsule", "Oral", "1", DoseFrequency.TDS, null, null, 5, 15m, null, false, null));
        var entry = await EntryAsync(pharmacist, signed.PrescriptionNumber, store);
        await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{entry.Id}/dispense", Dispense(store, entry, amoxicillin, 15m, 120m));
        await pharmacist.PostAsync($"/api/v1/pharmacy/queue/{entry.Id}/refills",
            new AuthorizeRefillsRequest(2, IndiaToday().AddDays(60), "Dr. Rao on the telephone, chronic course"));
        var request = await pharmacist.PostAsync<RefillRequestCreated>("/api/v1/pharmacy/refills", new CreateRefillRequest(entry.Id, null, "Asked for at the counter"));
        await nurse.PostAsync<JsonElement>($"/api/v1/emr/patients/{patient}/allergies",
            new RecordAllergyRequest("Penicillins", AllergyType.Drug, "Urticaria and wheeze after a course in October", AllergySeverity.Severe, null, null));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>().Where(p => p.Id == patient)
                .ExecuteUpdateAsync(p => p.SetProperty(x => x.IsVip, true), Ct);
        }

        // The pharmacist may not open the record: 403 patient.restricted, with neither the allergy nor a refill queued.
        using (var refused = await pharmacist.SendRawAsync(HttpMethod.Post, $"/api/v1/pharmacy/refills/{request.Id}/approve",
                   new ApproveRefillRequest(SafetyOverrideReason: "Allergist confirmed a non-IgE rash; tolerated amoxicillin last month")))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await refused.Content.ReadAsStringAsync(Ct));
            var body = await refused.Content.ReadAsStringAsync(Ct);
            body.ShouldContain("patient.restricted");
            body.ShouldNotContain("Penicillin");
            body.ShouldNotContain("ClassAllergy");
        }

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<PharmacyQueueEntry>().IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.Id == entry.Id, Ct)).RefillsUsed.ShouldBe(0);
            (await db.Set<PharmacyQueueEntry>().IgnoreQueryFilters().CountAsync(e => e.RefillOfEntryId == entry.Id, Ct)).ShouldBe(0);
        }
    }

    [Fact]
    public async Task A_refill_prescription_dispensed_after_a_day_is_not_checked_against_its_own_source_and_what_its_prescriber_acknowledged_stays_so()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var storeKeeper = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var warfarinName = $"Warf 5 mg Tablet {Letters(6)}";
        var aspirinName = $"Ecosprin 75 mg Tablet {Letters(6)}";

        var store = await StoreAsync(storeKeeper);
        var warfarin = await MedicineAsync(storeKeeper, warfarinName, "Warfarin", "5 mg", "Tablet", "TAB");
        var aspirin = await MedicineAsync(storeKeeper, aspirinName, "Aspirin", "75 mg", "Tablet", "TAB");
        await OwnMedicine.ReceiveAsync(server, storeKeeper, store, warfarin, 60m, mrp: 4m);
        await OwnMedicine.ReceiveAsync(server, storeKeeper, store, aspirin, 60m, mrp: 2m);
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;

        // Warfarin with aspirin: a major interaction the doctor signs over with a reason, and refills are allowed.
        var draft = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient, EncounterId: null, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 1,
            [
                new PrescriptionItemRequest(warfarin, warfarinName, "Warfarin", "5 mg", "Tablet", "Oral", "1", DoseFrequency.OD, null, null, 30, 30m, null, false, null),
                new PrescriptionItemRequest(aspirin, aspirinName, "Aspirin", "75 mg", "Tablet", "Oral", "1", DoseFrequency.OD, null, null, 30, 30m, null, false, null),
            ]));
        const string signedOver = "Mechanical valve: both are needed, INR monitored weekly";
        var source = (await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{draft.Id}/sign",
            new SignPrescriptionRequest(signedOver, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, draft.Version))).Prescription;
        var sourceEntry = await EntryAsync(pharmacist, source.PrescriptionNumber, store);
        var sourceLine = (QueueLineDto l) => new DispenseLineRequest(l.Id, l.DrugItemId ?? Guid.Empty, 30m, null, null, false);

        // Both lines were signed over the major interaction: the pharmacist (who did not sign) acknowledges each before dispensing. 30 x Rs 4 + 30 x Rs 2 = Rs 180.
        async Task AcknowledgeAsync(QueueEntryDetail e)
        {
            foreach (var l in e.Lines)
            {
                await pharmacist.PostAsync($"/api/v1/pharmacy/queue/{e.Id}/lines/{l.Id}/acknowledge-override",
                    new AcknowledgeOverrideRequest("Both are needed for the mechanical valve; INR monitored weekly, seen by the prescriber"));
            }
        }

        await AcknowledgeAsync(sourceEntry);
        await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{sourceEntry.Id}/dispense",
            new DispenseRequest(store, [.. sourceEntry.Lines.Select(sourceLine)], "Take after food", 0m, [new SalePayment(PaymentMode.Cash, 180m, null)], false));

        // The doctor repeats it, over the same alert; the refill prescription reaches the pharmacy and is collected two days later.
        var refilled = (await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{source.Id}/refill",
            new RefillPrescriptionRequest(signedOver, AcknowledgeWarnings: true, ConfirmControlledDrugs: false))).Prescription;
        var entry = await EntryAsync(pharmacist, refilled.PrescriptionNumber, store);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PharmacyQueueEntry>().IgnoreQueryFilters()
                .Where(e => e.Id == entry.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.SignedAt, DateTimeOffset.UtcNow.AddDays(-2)), Ct);
        }

        // The source's lines (still running) and its sale are not among what the patient takes: no duplicate therapy, and nothing new blocks.
        var check = await pharmacist.PostAsync<DispensingSafetyCheckResponse>($"/api/v1/pharmacy/queue/{entry.Id}/safety-check",
            new DispensingSafetyCheckRequest([.. entry.Lines.Select(l => new DispensingSafetyCheckLine(l.Id, l.DrugItemId ?? Guid.Empty))]));
        (check.Checked, check.IsBlocked).ShouldBe((true, false));
        check.Alerts.ShouldNotContain(a => a.Kind == "DuplicateTherapy");
        check.Alerts.ShouldContain(a => a.Kind == "Interaction" && !a.IsBlocking && a.AcknowledgedAtSigning);
        await AcknowledgeAsync(entry);
        var sold = await pharmacist.PostAsync<PharmacySaleCreated>($"/api/v1/pharmacy/queue/{entry.Id}/dispense",
            new DispenseRequest(store, [.. entry.Lines.Select(sourceLine)], "Take after food", 0m, [new SalePayment(PaymentMode.Cash, 180m, null)], false));
        sold.SafetyAlerts.ShouldNotContain(a => a.IsBlocking || a.Kind == "DuplicateTherapy");
    }

    [Fact]
    public async Task Buying_the_same_consumable_twice_within_30_days_gives_no_warning_and_no_warnings_audit_row()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var storeKeeper = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var name = $"Surgical gloves {Letters(6)}";

        var store = await StoreAsync(storeKeeper);
        var gloves = (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: name, GenericName: null, BrandName: null, Type: ItemType.Consumable, CategoryId: null, Strength: null,
            DosageForm: null, PackSize: null, BaseUnit: "PAIR", PurchaseUnit: "PAIR", PurchaseUnitFactor: 1, HsnCode: "401519", GstRate: 12m, Schedule: DrugSchedule.None,
            IsControlled: false, IsColdChain: false, VedClass: VedClass.Essential, ReorderLevel: 0, ReorderQuantity: 0, MinimumStock: 0, MaximumStock: 0,
            Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null))).GetProperty("id").GetGuid();
        var batchNumber = await OwnMedicine.ReceiveAsync(server, storeKeeper, store, gloves, 20m, mrp: 10m);
        var batch = (await pharmacist.GetAsync<List<BatchStock>>($"/api/v1/pharmacy/stock/batches?storeId={store}&itemId={gloves}")).Single(b => b.BatchNumber == batchNumber);
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;
        CounterSaleRequest Sale() => new(store, patient, null, null, null, [new CounterSaleLine(gloves, 2m, batch.BatchId)], 0m, [new SalePayment(PaymentMode.Cash, 20m, null)], false);

        var first = await pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", Sale());
        var before = await pharmacist.PostAsync<DispensingSafetyCheckResponse>("/api/v1/pharmacy/sales/safety-check", new CounterSaleSafetyCheckRequest(patient, [gloves]));
        before.Alerts.ShouldBeEmpty();
        var second = await pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", Sale());

        first.SafetyAlerts.ShouldBeEmpty();
        second.SafetyAlerts.ShouldBeEmpty();
        await using var scope = server.Services.CreateAsyncScope();
        var shown = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .CountAsync(a => a.Action == "pharmacy.safety_warnings_shown" && (a.EntityId == first.Id.ToString() || a.EntityId == second.Id.ToString()), Ct);
        shown.ShouldBe(0);
    }

    [Fact]
    public async Task A_drug_sold_after_a_consumable_that_shares_an_ingredient_name_gets_no_duplicate_therapy_warning_and_no_warnings_audit_row()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var storeKeeper = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var dressingName = $"Paracetamol cream dressing pad {Letters(6)}";
        var tabletName = $"Paracetamol 500 mg Tablet {Letters(6)}";

        // A dressing named for the ingredient (a consumable: Rs 10 a pad) and the tablets (OTC, Rs 4 each) are on the shelf.
        var store = await StoreAsync(storeKeeper);
        var dressing = (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: dressingName, GenericName: "Paracetamol", BrandName: null, Type: ItemType.Consumable, CategoryId: null, Strength: null,
            DosageForm: null, PackSize: null, BaseUnit: "PAD", PurchaseUnit: "PAD", PurchaseUnitFactor: 1, HsnCode: "401519", GstRate: 12m, Schedule: DrugSchedule.None,
            IsControlled: false, IsColdChain: false, VedClass: VedClass.Essential, ReorderLevel: 0, ReorderQuantity: 0, MinimumStock: 0, MaximumStock: 0,
            Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null))).GetProperty("id").GetGuid();
        var tablet = await MedicineAsync(storeKeeper, tabletName, "Paracetamol", "500 mg", "Tablet", "TAB", DrugSchedule.Otc);
        var dressingBatch = await OwnMedicine.ReceiveAsync(server, storeKeeper, store, dressing, 20m, mrp: 10m);
        var tabletBatch = await OwnMedicine.ReceiveAsync(server, storeKeeper, store, tablet, 20m, mrp: 4m);
        async Task<Guid> BatchAsync(Guid item, string number) =>
            (await pharmacist.GetAsync<List<BatchStock>>($"/api/v1/pharmacy/stock/batches?storeId={store}&itemId={item}")).Single(b => b.BatchNumber == number).BatchId;
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;

        // The patient buys the dressing; then the tablets. The dressing is not a medicine they take.
        var padSale = await pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", new CounterSaleRequest(
            store, patient, null, null, null, [new CounterSaleLine(dressing, 1m, await BatchAsync(dressing, dressingBatch))], 0m,
            [new SalePayment(PaymentMode.Cash, 10m, null)], false));
        var before = await pharmacist.PostAsync<DispensingSafetyCheckResponse>("/api/v1/pharmacy/sales/safety-check", new CounterSaleSafetyCheckRequest(patient, [tablet]));
        before.Alerts.ShouldBeEmpty();
        var tabletSale = await pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", new CounterSaleRequest(
            store, patient, null, null, null, [new CounterSaleLine(tablet, 1m, await BatchAsync(tablet, tabletBatch))], 0m,
            [new SalePayment(PaymentMode.Cash, 4m, null)], false));

        tabletSale.SafetyAlerts.ShouldNotContain(a => a.Kind == "DuplicateTherapy");
        tabletSale.SafetyAlerts.ShouldBeEmpty();
        await using var scope = server.Services.CreateAsyncScope();
        var shown = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .CountAsync(a => a.Action == "pharmacy.safety_warnings_shown" && (a.EntityId == padSale.Id.ToString() || a.EntityId == tabletSale.Id.ToString()), Ct);
        shown.ShouldBe(0);
    }

    [Fact]
    public async Task The_check_before_a_paper_dispensing_measures_the_day_since_signing_to_the_time_on_the_paper()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var storeKeeper = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var name = $"Amoxicillin 500 mg Capsule {Letters(6)}";

        var store = await StoreAsync(storeKeeper);
        var amoxicillin = await MedicineAsync(storeKeeper, name, "Amoxicillin", "500 mg", "Capsule", "CAP");
        await OwnMedicine.ReceiveAsync(server, storeKeeper, store, amoxicillin, 30m, mrp: 8m);
        var patient = (await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice)).Id;
        var signed = await SignedAsync(doctor, patient,
            new PrescriptionItemRequest(amoxicillin, name, "Amoxicillin", "500 mg", "Capsule", "Oral", "1", DoseFrequency.TDS, null, null, 5, 15m, null, false, null));
        var entry = await EntryAsync(pharmacist, signed.PrescriptionNumber, store);
        var line = entry.Lines.ShouldHaveSingleItem();
        await nurse.PostAsync<JsonElement>($"/api/v1/emr/patients/{patient}/allergies",
            new RecordAllergyRequest("Amoxicillin", AllergyType.Drug, "Urticaria on day two of a course", AllergySeverity.Severe, null, null));

        // Signed two days ago, handed over on paper written an hour after signing: within the day, so not checked; as of now, it is.
        var signedAt = DateTimeOffset.UtcNow.AddDays(-2);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PharmacyQueueEntry>().IgnoreQueryFilters()
                .Where(e => e.Id == entry.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.SignedAt, signedAt), Ct);
        }

        var check = $"/api/v1/pharmacy/queue/{entry.Id}/safety-check";
        var lines = new[] { new DispensingSafetyCheckLine(line.Id, amoxicillin) };
        var now = await pharmacist.PostAsync<DispensingSafetyCheckResponse>(check, new DispensingSafetyCheckRequest(lines));
        (now.Checked, now.IsBlocked).ShouldBe((true, true));
        (await pharmacist.PostAsync<DispensingSafetyCheckResponse>(check, new DispensingSafetyCheckRequest(lines, signedAt.AddHours(1)))).Checked.ShouldBeFalse();
        var onPaperLater = await pharmacist.PostAsync<DispensingSafetyCheckResponse>(check, new DispensingSafetyCheckRequest(lines, signedAt.AddHours(30)));
        (onPaperLater.Checked, onPaperLater.IsBlocked).ShouldBe((true, true));
        using var future = await pharmacist.SendRawAsync(HttpMethod.Post, check, new DispensingSafetyCheckRequest(lines, DateTimeOffset.UtcNow.AddDays(1)));
        future.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ------------------------------------------------------------------ steps

    private static async Task<Guid> StoreAsync(ApiClient api) =>
        (await api.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "OPPH").Id;

    /// <summary>A medicine of the test's own, counted and bought by its base unit, carrying GST at 5%.</summary>
    private static async Task<Guid> MedicineAsync(ApiClient storeKeeper, string name, string generic, string strength, string form, string unit, DrugSchedule schedule = DrugSchedule.H) =>
        (await storeKeeper.PostAsync<JsonElement>("/api/v1/inventory/items", new SaveItemRequest(
            Code: $"IT-{Letters(10)}", Name: name, GenericName: generic, BrandName: null, Type: ItemType.Drug, CategoryId: null, Strength: strength,
            DosageForm: form, PackSize: null, BaseUnit: unit, PurchaseUnit: unit, PurchaseUnitFactor: 1, HsnCode: "300490", GstRate: 5m, Schedule: schedule,
            IsControlled: false, IsColdChain: false, VedClass: VedClass.Essential, ReorderLevel: 0, ReorderQuantity: 0, MinimumStock: 0, MaximumStock: 0,
            Manufacturer: "Test Pharma", Barcode: null, IsActive: true, Version: null)))
        .GetProperty("id").GetGuid();

    /// <summary>An out-patient e-prescription of the one line, signed by the doctor.</summary>
    private static async Task<PrescriptionDto> SignedAsync(ApiClient doctor, Guid patient, PrescriptionItemRequest line)
    {
        var draft = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient, EncounterId: null, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 0,
            [line]));
        return (await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{draft.Id}/sign",
            new SignPrescriptionRequest(null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, draft.Version))).Prescription;
    }

    private static async Task<QueueEntryDetail> EntryAsync(ApiClient pharmacist, string prescriptionNumber, Guid store)
    {
        var listed = (await pharmacist.GetAsync<PagedResult<QueueListItem>>($"/api/v1/pharmacy/queue?search={prescriptionNumber}")).Items.ShouldHaveSingleItem();
        return await EntryAsync(pharmacist, listed.Id, store);
    }

    private static Task<QueueEntryDetail> EntryAsync(ApiClient pharmacist, Guid entryId, Guid store) =>
        pharmacist.GetAsync<QueueEntryDetail>($"/api/v1/pharmacy/queue/{entryId}?storeId={store}");

    /// <summary>The entry's one line dispensed as prescribed, paid in cash.</summary>
    private static DispenseRequest Dispense(Guid store, QueueEntryDetail entry, Guid itemId, decimal quantity, decimal cash) =>
        new(store, [new DispenseLineRequest(entry.Lines.Single().Id, itemId, quantity, null, null, false)], "Take after food", 0m,
            [new SalePayment(PaymentMode.Cash, cash, null)], false);

    /// <summary>The refusal is the dispensing safety check's, with a blocking finding of the kind named among what it found.</summary>
    private static async Task ShouldBeBlockedByAsync(HttpResponseMessage refused, string kind)
    {
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
        problem.GetProperty("code").GetString().ShouldBe(DispensingSafety.BlockCode);
        problem.GetProperty("data").EnumerateArray()
            .ShouldContain(a => a.GetProperty("kind").GetString() == kind && a.GetProperty("isBlocking").GetBoolean());
    }

    private async Task<AuditEvent> AuditAsync(string action, Guid entityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .SingleAsync(a => a.Action == action && a.EntityId == entityId.ToString(), Ct);
    }

    private static DateOnly IndiaToday() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))));
}
