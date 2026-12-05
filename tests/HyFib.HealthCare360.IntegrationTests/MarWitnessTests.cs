using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Server.Persistence.Migrations;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OtpNet;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A controlled drug given on the MAR is witnessed by a second nurse who proves who they are at the recording nurse's
/// screen: their own user name and password, and their authenticator code when they use one, checked as sign-in checks
/// them. The dose names the witness's account. The confirmation is good once, for that nurse and that patient, for a few
/// minutes, and no password ever reaches the MAR.
/// </summary>
public sealed class MarWitnessTests(HospitalServer server)
{
    private const string Witness = "/api/v1/auth/witness";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_controlled_dose_is_given_with_a_second_nurse_who_proves_who_they_are_at_the_screen()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await RecordingNurseAsync();
        var witness = await (await server.SignInAsync(HospitalServer.Users.SecondNurse)).GetAsync<AuthUser>("/api/v1/auth/me");
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var admission = await AdmitAsync(frontOffice, doctor, patient.Id);
        var dose = await StatDoseAsync(nurse, admission.Id);

        // Not without a witness, and never the nurse herself.
        dose = dose with { Version = await MarDoses.DueNowAsync(server, dose.Id) };
        (await RefusalAsync(nurse, $"/api/v1/nursing/mar/{dose.Id}/record", Given(dose, null))).ShouldBe("mar.witness_required");
        (await RefusalAsync(nurse, Witness, Confirm(HospitalServer.Users.Nurse, patient.Id))).ShouldBe("witness.self");

        // A wrong password gets the answer an unknown account gets, and counts towards the witness's lockout as at sign-in.
        (await RefusalAsync(nurse, Witness, Confirm(HospitalServer.Users.SecondNurse, patient.Id, password: "not-her-password")))
            .ShouldBe("witness.invalid");
        (await RefusalAsync(nurse, Witness, Confirm("no-such-nurse", patient.Id))).ShouldBe("witness.invalid");
        (await FailedSignInsAsync(HospitalServer.Users.SecondNurse)).ShouldBe(1);

        // Someone who does not keep the MAR does not witness a dose on it.
        (await RefusalAsync(nurse, Witness, Confirm(HospitalServer.Users.FrontOffice, patient.Id))).ShouldBe("witness.not_allowed");

        // The second nurse confirms: her failures are forgotten, and the dose names her account, not a name typed.
        var confirmed = await nurse.PostAsync<WitnessConfirmed>(Witness, Confirm(HospitalServer.Users.SecondNurse, patient.Id));
        (confirmed.UserId, confirmed.Name).ShouldBe((witness.Id, witness.DisplayName));
        (confirmed.ExpiresAt - DateTimeOffset.UtcNow).ShouldBeInRange(TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5));
        (await FailedSignInsAsync(HospitalServer.Users.SecondNurse)).ShouldBe(0);

        // Only the nurse it was given to uses it.
        (await RefusalAsync(doctor, $"/api/v1/nursing/mar/{dose.Id}/record", Given(dose, confirmed.ConfirmationId)))
            .ShouldBe("witness.confirmation_unusable");
        var recorded = await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/mar/{dose.Id}/record", Given(dose, confirmed.ConfirmationId));
        (recorded.Status, recorded.WitnessName).ShouldBe((MarStatus.Given, witness.DisplayName));
        (await WitnessOfAsync(dose.Id)).ShouldBe(witness.Id);

        // Once: not again, for the next dose.
        var next = await StatDoseAsync(nurse, admission.Id);
        next = next with { Version = await MarDoses.DueNowAsync(server, next.Id) };
        (await RefusalAsync(nurse, $"/api/v1/nursing/mar/{next.Id}/record", Given(next, confirmed.ConfirmationId)))
            .ShouldBe("witness.confirmation_unusable");

        // For this patient only.
        var other = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var forOther = await nurse.PostAsync<WitnessConfirmed>(Witness, Confirm(HospitalServer.Users.SecondNurse, other.Id));
        (await RefusalAsync(nurse, $"/api/v1/nursing/mar/{next.Id}/record", Given(next, forOther.ConfirmationId)))
            .ShouldBe("witness.confirmation_unusable");

        // Here, for a dose, and briefly: one given in another facility, for something else, or that has run out is not used.
        // A refusal does not spend it, so one confirmation is tried each way.
        var spare = await nurse.PostAsync<WitnessConfirmed>(Witness, Confirm(HospitalServer.Users.SecondNurse, patient.Id));
        var record = $"/api/v1/nursing/mar/{next.Id}/record";
        Guid? here = null;
        await ChangeAsync<WitnessConfirmation>(c => c.Id == spare.ConfirmationId, c => (here, c.FacilityId) = (c.FacilityId, Guid.NewGuid()));
        (await RefusalAsync(nurse, record, Given(next, spare.ConfirmationId))).ShouldBe("witness.confirmation_unusable");
        await ChangeAsync<WitnessConfirmation>(c => c.Id == spare.ConfirmationId, c => (c.FacilityId, c.Purpose) = (here, "blood.bedside_check"));
        (await RefusalAsync(nurse, record, Given(next, spare.ConfirmationId))).ShouldBe("witness.confirmation_unusable");
        await ChangeAsync<WitnessConfirmation>(c => c.Id == spare.ConfirmationId, c => (c.Purpose, c.ExpiresAt) = ("mar.dose", DateTimeOffset.UtcNow.AddSeconds(-1)));
        (await RefusalAsync(nurse, record, Given(next, spare.ConfirmationId))).ShouldBe("witness.confirmation_unusable");

        // The audit trail: the witness confirming, for whom and for which patient; the wrong password against her account.
        var events = await AuditAsync(witness.Id);
        events.ShouldContain(e => e.Action == "auth.witness_confirmed" && e.PatientId == patient.Id);
        events.ShouldContain(e => e.Action == "auth.witness_failed" && e.Severity == AuditSeverity.Warning);
    }

    [Fact]
    public async Task An_extra_dose_of_a_controlled_drug_given_at_once_is_witnessed_too()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await RecordingNurseAsync();
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var admission = await AdmitAsync(frontOffice, doctor, patient.Id);
        var order = (await StatDoseAsync(nurse, admission.Id)).MedicationOrderId;
        var extra = $"/api/v1/nursing/admissions/{admission.Id}/mar";

        (await RefusalAsync(nurse, extra, Extra(order, null))).ShouldBe("mar.witness_required");
        var confirmed = await nurse.PostAsync<WitnessConfirmed>(Witness, Confirm(HospitalServer.Users.SecondNurse, patient.Id));
        var given = await nurse.PostAsync<MarEntryDto>(extra, Extra(order, confirmed.ConfirmationId));
        (given.Status, given.WitnessName).ShouldBe((MarStatus.Given, confirmed.Name));
        (await WitnessOfAsync(given.Id)).ShouldBe(confirmed.UserId);
    }

    [Fact]
    public async Task A_medicine_the_drug_master_marks_high_alert_or_controlled_is_witnessed_whatever_the_order_said()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var nurse = await RecordingNurseAsync();
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var admission = await AdmitAsync(frontOffice, doctor, patient.Id);
        var insulin = await DrugClassApprovalTests.CreateAsync(admin, "Insulin regular", DrugSchedule.H, controlled: false, highAlert: true);
        var morphine = await DrugClassApprovalTests.CreateAsync(admin, "Morphine", DrugSchedule.X, controlled: true, highAlert: false);
        var midazolam = await DrugClassApprovalTests.CreateAsync(admin, "Midazolam", DrugSchedule.H1, controlled: false, highAlert: false);

        // Ordered on the ward (by the doctor, in his own name) as neither controlled nor high-alert: the orders take what the
        // master says. Schedule H1 is kept in a register, so it is witnessed as a controlled drug is. With morphine on the
        // chart, midazolam is a major interaction the safety check stops: the doctor gives his reason.
        var insulinDose = await WardDoseAsync(doctor, admission.Id, insulin, "Insulin regular 100 IU/ml", "8 IU", "SC");
        var morphineDose = await WardDoseAsync(doctor, admission.Id, morphine, "Morphine 10 mg/ml", "2 mg", "IV");
        await WardDoseAsync(doctor, admission.Id, midazolam, "Midazolam 1 mg/ml", "1 mg", "IV", "Sedation for the procedure, oximetry and the anaesthetist at hand");
        var orders = await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{admission.Id}/medication-orders");
        (orders.Single(o => o.DrugItemId == insulin).IsHighAlert, orders.Single(o => o.DrugItemId == insulin).IsControlledDrug).ShouldBe((true, false));
        orders.Single(o => o.DrugItemId == morphine).IsControlledDrug.ShouldBeTrue();
        orders.Single(o => o.DrugItemId == midazolam).IsControlledDrug.ShouldBeTrue();

        // The ward's medication round says so before anyone records the dose.
        var ward = (await frontOffice.GetAsync<List<WardDto>>("/api/v1/inpatient/wards")).Single(w => w.Code == "SPW");
        var round = await nurse.GetAsync<List<WardMarItem>>($"/api/v1/nursing/wards/{ward.Id}/mar/due?withinMinutes=60");
        round.Single(r => r.EntryId == insulinDose.Id).NeedsWitness.ShouldBeTrue();

        insulinDose = insulinDose with { Version = await MarDoses.DueNowAsync(server, insulinDose.Id) };
        morphineDose = morphineDose with { Version = await MarDoses.DueNowAsync(server, morphineDose.Id) };
        (await RefusalAsync(nurse, $"/api/v1/nursing/mar/{insulinDose.Id}/record", Given(insulinDose, null))).ShouldBe("mar.witness_required");
        (await RefusalAsync(nurse, $"/api/v1/nursing/mar/{morphineDose.Id}/record", Given(morphineDose, null))).ShouldBe("mar.witness_required");
        var confirmed = await nurse.PostAsync<WitnessConfirmed>(Witness, Confirm(HospitalServer.Users.SecondNurse, patient.Id));
        (await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/mar/{insulinDose.Id}/record", Given(insulinDose, confirmed.ConfirmationId)))
            .Status.ShouldBe(MarStatus.Given);

        // An extra dose of the high-alert order, given at once, as well.
        (await RefusalAsync(nurse, $"/api/v1/nursing/admissions/{admission.Id}/mar", Extra(insulinDose.MedicationOrderId, null)))
            .ShouldBe("mar.witness_required");

        // So does an order charted from a signed in-patient prescription that names the drug.
        var draft = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient.Id, EncounterId: null, VisitId: null, AdmissionId: admission.Id, IsInpatient: true, PractitionerId: null, Notes: null, Advice: null,
            RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(
                    insulin, "Insulin regular 100 IU/ml", "Insulin regular", Strength: null, "Injection", Route: "SC", Dose: "6 IU", DoseFrequency.BD,
                    CustomFrequency: null, DosesPerDay: null, 2, Quantity: 4, Instructions: null, IsControlledDrug: false, ControlledSchedule: null),
            ]));
        await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{draft.Id}/sign",
            new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, draft.Version));
        (await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{admission.Id}/medication-orders"))
            .Single(o => o.PrescriptionId == draft.Id).IsHighAlert.ShouldBeTrue();
    }

    [Fact]
    public async Task A_prescription_line_typed_in_by_hand_is_charted_high_alert_and_one_nurse_alone_does_not_give_it()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await RecordingNurseAsync();
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var admission = await AdmitAsync(frontOffice, doctor, patient.Id);

        // The doctor types the medicine into the in-patient prescription instead of picking it from the drug master, and
        // marks it neither controlled nor high-alert. What it is cannot be known, so the chart handles it as the worst.
        var draft = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient.Id, EncounterId: null, VisitId: null, AdmissionId: admission.Id, IsInpatient: true, PractitionerId: null, Notes: null, Advice: null,
            RefillsAllowed: 0,
            [
                new PrescriptionItemRequest(
                    DrugItemId: null, "Ondansetron 2 mg/ml Injection (typed in)", "Ondansetron", Strength: "2 mg/ml", "Injection", Route: "IV", Dose: "4 mg",
                    DoseFrequency.BD, CustomFrequency: null, DosesPerDay: null, 2, Quantity: 4, Instructions: null, IsControlledDrug: false, ControlledSchedule: null),
            ]));
        await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{draft.Id}/sign",
            new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, draft.Version));
        var order = (await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{admission.Id}/medication-orders"))
            .Single(o => o.PrescriptionId == draft.Id);
        (order.DrugItemId, order.IsHighAlert, order.IsControlledDrug).ShouldBe((null, true, false));

        // Given from the ward's stock, before the pharmacy supplies it: the nurse charts its doses, and records the first.
        (await nurse.PostAsync<ScheduleResult>($"/api/v1/nursing/medication-orders/{order.Id}/schedule")).DosesAdded.ShouldBeGreaterThan(0);
        var (doseId, _) = await FirstDueDoseAsync(order.Id);
        var version = await MarDoses.DueNowAsync(server, doseId);
        var record = $"/api/v1/nursing/mar/{doseId}/record";

        // Not by one nurse alone, nor as an extra dose given at once.
        (await RefusalAsync(nurse, record, GivenNow(version, null))).ShouldBe("mar.witness_required");
        (await RefusalAsync(nurse, $"/api/v1/nursing/admissions/{admission.Id}/mar", Extra(order.Id, null))).ShouldBe("mar.witness_required");
        (await FirstDueDoseAsync(order.Id)).ShouldBe((doseId, version), "the refused dose is still due, unchanged");

        // With a second nurse who confirms at her screen, the dose is recorded and names her.
        var confirmed = await nurse.PostAsync<WitnessConfirmed>(Witness, Confirm(HospitalServer.Users.SecondNurse, patient.Id));
        var given = await nurse.PostAsync<MarEntryDto>(record, GivenNow(version, confirmed.ConfirmationId));
        (given.Status, given.WitnessName).ShouldBe((MarStatus.Given, confirmed.Name));
        (await WitnessOfAsync(doseId)).ShouldBe(confirmed.UserId);
    }

    [Fact]
    public async Task The_upgrade_marks_the_active_lines_charted_before_the_fix_from_an_unclassified_drug_high_alert()
    {
        var ct = TestContext.Current.CancellationToken;
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var admission = await AdmitAsync(frontOffice, doctor, patient.Id);
        static PrescriptionItemRequest TypedIn(string name) => new(
            DrugItemId: null, $"{name} (typed in)", name, Strength: "500 mg", "Tablet", Route: "Oral", Dose: "1 tablet",
            DoseFrequency.BD, CustomFrequency: null, DosesPerDay: null, 2, Quantity: 4, Instructions: null, IsControlledDrug: false, ControlledSchedule: null);
        var draft = await doctor.PostAsync<PrescriptionDto>("/api/v1/clinical/prescriptions", new CreatePrescriptionRequest(
            patient.Id, EncounterId: null, VisitId: null, AdmissionId: admission.Id, IsInpatient: true, PractitionerId: null, Notes: null, Advice: null,
            RefillsAllowed: 0, [TypedIn("Paracetamol"), TypedIn("Pantoprazole"), TypedIn("Cetirizine"), TypedIn("Metformin")]));
        await doctor.PostAsync<SignPrescriptionResult>($"/api/v1/clinical/prescriptions/{draft.Id}/sign",
            new SignPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false, draft.Version));

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var lines = db.Set<MedicationOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().Where(o => o.PrescriptionId == draft.Id);
        var charted = await lines.OrderBy(o => o.DrugName).Select(o => o.Id).ToListAsync(ct);
        charted.Count.ShouldBe(4);
        var (cetirizine, metformin, pantoprazole, paracetamol) = (charted[0], charted[1], charted[2], charted[3]);
        var liveItem = await db.Set<Item>().AsNoTracking().OrderBy(i => i.Id).Select(i => i.Id).FirstAsync(ct);

        // Stand for lines charted before the fix, all not high-alert: typed in (no item), naming an item the master no longer
        // has, naming a live item of the master, and a typed-in line already stopped.
        async Task Before(Guid id, Guid? itemId, MedicationOrderStatus status) =>
            (await lines.Where(o => o.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(o => o.IsHighAlert, false).SetProperty(o => o.DrugItemId, itemId).SetProperty(o => o.Status, status), ct)).ShouldBe(1);
        await Before(paracetamol, null, MedicationOrderStatus.Active);
        await Before(pantoprazole, Guid.NewGuid(), MedicationOrderStatus.Active);
        await Before(cetirizine, liveItem, MedicationOrderStatus.Active);
        await Before(metformin, null, MedicationOrderStatus.Stopped);

        // What the upgrade runs (migration MarkUnclassifiedMedicationOrdersHighAlert).
        await db.Database.ExecuteSqlRawAsync(MarkUnclassifiedMedicationOrdersHighAlert.Sql, ct);

        var after = await lines.ToDictionaryAsync(o => o.Id, o => o.IsHighAlert, ct);
        after[paracetamol].ShouldBeTrue("a typed-in line cannot be classified, so it is high-alert");
        after[pantoprazole].ShouldBeTrue("an item the master no longer has cannot be classified either");
        after[cetirizine].ShouldBeFalse("a live item keeps the master's class");
        after[metformin].ShouldBeFalse("a stopped line is left as it was");
    }

    [Fact]
    public async Task A_medicine_the_pharmacy_issues_without_a_prescription_line_is_witnessed_as_the_drug_master_says()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var nurse = await RecordingNurseAsync();
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var admission = await AdmitAsync(frontOffice, doctor, patient.Id);
        var insulin = await DrugClassApprovalTests.CreateAsync(admin, "Insulin regular", DrugSchedule.H, controlled: false, highAlert: true);
        var morphine = await DrugClassApprovalTests.CreateAsync(admin, "Morphine", DrugSchedule.X, controlled: true, highAlert: false);
        var store = (await admin.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "IPPH").Id;
        await ReceiveAsync(admin, store, insulin);
        await ReceiveAsync(admin, store, morphine);

        // Issued straight to the patient, with no prescription line: the ward's orders take the drug master's class.
        await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", new IpIssueRequest(
            store, null, null, patient.Id, admission.Id, admission.VisitId,
            [new IpIssueLineInput(insulin, 1m, null, null, null, null, false), new IpIssueLineInput(morphine, 1m, null, null, null, null, false)],
            ConfirmControlledDrugs: true));
        var orders = await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{admission.Id}/medication-orders");
        var (insulinOrder, morphineOrder) = (orders.Single(o => o.DrugItemId == insulin), orders.Single(o => o.DrugItemId == morphine));
        (insulinOrder.IsHighAlert, insulinOrder.IsControlledDrug, morphineOrder.IsControlledDrug).ShouldBe((true, false, true));

        // No dose of them is charted until a doctor orders it; one given all the same is witnessed, as the master says.
        (await nurse.GetAsync<List<MarEntryDto>>($"/api/v1/nursing/admissions/{admission.Id}/mar"))
            .ShouldNotContain(e => e.MedicationOrderId == insulinOrder.Id || e.MedicationOrderId == morphineOrder.Id);
        foreach (var order in new[] { insulinOrder, morphineOrder })
        {
            order.Instructions.ShouldNotBeNull().ShouldContain("Confirm the dose and frequency with the doctor");
            (await RefusalAsync(nurse, $"/api/v1/nursing/admissions/{admission.Id}/mar", Extra(order.Id, null))).ShouldBe("mar.witness_required");
        }
    }

    [Fact]
    public async Task A_witness_whose_account_has_an_authenticator_gives_its_code_too_and_a_code_is_good_once()
    {
        const string name = "it-witness-code";
        await server.CreateStaffAccountAsync(name, SystemRoles.Nurse);
        var (own, _) = await server.SignInNewSessionAsync(name);
        var setup = await own.PostAsync<MfaSetupResponse>("/api/v1/auth/mfa/setup", new MfaSetupRequest(server.Password));
        await own.PostAsync<AuthResult>("/api/v1/auth/mfa/enable", new MfaEnableRequest(CodeAt(setup.Secret, DateTime.UtcNow)));
        var nurse = await RecordingNurseAsync();

        // The password is right: the code is asked for, and nothing is counted.
        (await RefusalAsync(nurse, Witness, Confirm(name, null))).ShouldBe("witness.code_required");
        (await FailedSignInsAsync(name)).ShouldBe(0);

        // A wrong code counts, as at sign-in; the next code confirms; the same code again does not.
        (await RefusalAsync(nurse, Witness, Confirm(name, null, code: CodeAt(setup.Secret, DateTime.UtcNow.AddMinutes(10))))).ShouldBe("witness.invalid");
        (await FailedSignInsAsync(name)).ShouldBe(1);
        var code = CodeAt(setup.Secret, DateTime.UtcNow.AddSeconds(30));
        (await nurse.PostAsync<WitnessConfirmed>(Witness, Confirm(name, null, code: code))).Name.ShouldNotBeNullOrWhiteSpace();
        (await RefusalAsync(nurse, Witness, Confirm(name, null, code: code))).ShouldBe("witness.invalid");
    }

    [Fact]
    public async Task A_locked_switched_off_or_unfinished_account_does_not_witness_even_with_its_password()
    {
        const string locked = "it-witness-locked";
        await server.CreateStaffAccountAsync(locked, SystemRoles.Nurse);
        var nurse = await RecordingNurseAsync();
        await ChangeAsync<User>(u => u.UserName == locked, u => u.LockoutEndsAt = DateTimeOffset.UtcNow.AddMinutes(10));
        (await RefusalAsync(nurse, Witness, Confirm(locked, null))).ShouldBe("witness.invalid");

        // An account switched off answers as an unknown one does.
        await ChangeAsync<User>(u => u.UserName == locked, u => (u.LockoutEndsAt, u.IsActive) = (null, false));
        (await RefusalAsync(nurse, Witness, Confirm(locked, null))).ShouldBe("witness.invalid");

        // An account that must still change its password witnesses nothing until it has.
        await ChangeAsync<User>(u => u.UserName == locked, u => (u.IsActive, u.MustChangePassword) = (true, true));
        (await RefusalAsync(nurse, Witness, Confirm(locked, null))).ShouldBe("witness.restricted");
    }

    [Fact]
    public async Task A_witness_who_does_not_work_in_this_facility_does_not_witness_here()
    {
        const string name = "it-witness-annexe";
        await server.CreateStaffAccountAsync(name, SystemRoles.Nurse);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var annexe = await admin.PostAsync<Created>("/api/v1/masters/facilities", new SaveFacilityRequest(
            Letters(6).ToUpperInvariant(), "Nana Hospitals Annexe " + Letters(4), null, new Address { City = "Chennai", PinCode = "600002" },
            null, null, null, null, null, null, null, null, null, null, IsActive: false, null));
        await WorksOnlyInAsync(name, annexe.Id);
        var nurse = await RecordingNurseAsync();

        (await RefusalAsync(nurse, Witness, Confirm(name, null))).ShouldBe("witness.not_allowed");
    }

    [Fact]
    public async Task Only_staff_ask_for_a_witness_and_only_for_what_a_module_lets_be_witnessed()
    {
        var nurse = await RecordingNurseAsync();
        using (var unknown = await nurse.SendRawAsync(HttpMethod.Post, Witness, Confirm(HospitalServer.Users.SecondNurse, null, purpose: "lab.result")))
        {
            unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await unknown.Content.ReadAsStringAsync(Ct));
        }

        // A patient signed in to the portal asks for no witness: not on the portal's address, nor on the staff app's.
        var patient = await server.SignInToPortalAsync("9" + Random.Shared.Next(100_000_000, 999_999_999));
        using (var onPortal = await patient.SendRawAsync(HttpMethod.Post, Witness, Confirm(HospitalServer.Users.SecondNurse, null)))
        {
            onPortal.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        using var onStaff = await server.FromOwnAddress(patient).SendRawAsync(HttpMethod.Post, Witness, Confirm(HospitalServer.Users.SecondNurse, null));
        onStaff.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await onStaff.Content.ReadAsStringAsync(Ct));
        (await onStaff.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString().ShouldBe("witness.staff_only");
    }

    [Fact]
    public async Task Each_password_typed_for_a_witness_counts_against_the_address_as_a_sign_in_does()
    {
        var limit = server.Services.GetRequiredService<IOptions<PlatformOptions>>().Value.RateLimits.SignIn.PermitLimit;
        var nurse = await RecordingNurseAsync();

        var answers = new List<HttpStatusCode>();
        for (var attempt = 0; attempt <= limit; attempt++)
        {
            using var response = await nurse.SendRawAsync(HttpMethod.Post, Witness, Confirm("no-such-nurse", null));
            answers.Add(response.StatusCode);
        }

        // As many a minute from one address as sign-in allows (ClusterRateLimits.SignIn); then the screen waits.
        answers.Take(limit).ShouldAllBe(status => status == HttpStatusCode.UnprocessableEntity);
        answers[limit].ShouldBe(HttpStatusCode.TooManyRequests);
    }

    /// <summary>
    /// The nurse who records the dose, from the test's own address: each witness's password counts against the address
    /// it is typed at, as a sign-in does, and the other tests sign in from the shared one. The second nurse's account is
    /// made on its first sign-in, so it is signed in here first, whichever test runs first.
    /// </summary>
    private async Task<ApiClient> RecordingNurseAsync()
    {
        await server.SignInAsync(HospitalServer.Users.SecondNurse);
        return server.FromOwnAddress(await server.SignInAsync(HospitalServer.Users.Nurse));
    }

    /// <summary>A witness's user name and password (the test accounts all have the same), as the witness types them.</summary>
    private object Confirm(string userName, Guid? patientId, string? password = null, string? code = null, string purpose = "mar.dose") =>
        new { userName, password = password ?? server.Password, code, purpose, patientId };

    private static RecordAdministrationRequest Given(MarEntryDto dose, Guid? witness) => GivenNow(dose.Version, witness);

    /// <summary>The dose of <paramref name="version"/> recorded as given now.</summary>
    private static RecordAdministrationRequest GivenNow(uint version, Guid? witness) =>
        new(MarStatus.Given, AdministeredAt: null, Reason: null, BatchNumber: "B-NDPS-7", WitnessConfirmationId: witness, Notes: null, version);

    /// <summary>The order's first dose still due, whatever its day (the chart shows a day at a time), with its version.</summary>
    private async Task<(Guid Id, uint Version)> FirstDueDoseAsync(Guid orderId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var dose = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationAdministration>().IgnoreQueryFilters().AsNoTracking()
            .Where(d => d.MedicationOrderId == orderId && d.Status == MarStatus.Due)
            .OrderBy(d => d.ScheduledAt)
            .Select(d => new { d.Id, d.Version })
            .FirstAsync(Ct);
        return (dose.Id, dose.Version);
    }

    /// <summary>An extra dose of the order, given now.</summary>
    private static AddAdHocDoseRequest Extra(Guid? orderId, Guid? witness) => new(
        MedicationOrderId: orderId, DrugName: null, Dose: "2 mg", Route: "IV", ScheduledAt: null, GivenNow: true,
        Reason: null, BatchNumber: "B-NDPS-7", WitnessConfirmationId: witness, Notes: null);

    /// <summary>
    /// A drug of the master ordered on the ward to be given at once, as the form sends it: neither controlled nor
    /// high-alert. Written by the doctor in his own name, so it is signed at once and its one dose is due now;
    /// <paramref name="overrideReason"/> is his reason for writing it over a blocking safety alert.
    /// </summary>
    private static async Task<MarEntryDto> WardDoseAsync(ApiClient doctor, Guid admissionId, Guid itemId, string name, string dose, string route,
        string? overrideReason = null)
    {
        var order = await doctor.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{admissionId}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: itemId, DrugName: name, GenericName: null, Strength: null, Dose: dose, Route: route, Frequency: "STAT", DurationDays: 1,
            StartAt: null, Instructions: null, IsControlledDrug: false, OrderedByPractitionerId: null, OverrideReason: overrideReason));
        var chart = await doctor.GetAsync<List<MarEntryDto>>($"/api/v1/nursing/admissions/{admissionId}/mar");
        return chart.Single(e => e.MedicationOrderId == order.Id && e.Status == MarStatus.Due);
    }

    /// <summary>
    /// A controlled drug the doctor ordered by telephone, to be given at once: the nurse writes it in his name as an
    /// emergency verbal order, read back, so its one dose is due now (witnessed) before he countersigns it.
    /// </summary>
    private async Task<MarEntryDto> StatDoseAsync(ApiClient nurse, Guid admissionId)
    {
        var doctorId = (await (await server.SignInAsync(HospitalServer.Users.Doctor)).GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var order = await nurse.PostAsync<MedicationOrderDto>($"/api/v1/nursing/admissions/{admissionId}/medication-orders", new AddMedicationOrderRequest(
            DrugItemId: null, DrugName: "Morphine 10 mg/ml Injection", GenericName: "Morphine", Strength: "10 mg/ml", Dose: "2 mg", Route: "IV",
            Frequency: "STAT", DurationDays: 1, StartAt: null, Instructions: null, IsControlledDrug: true, OrderedByPractitionerId: doctorId,
            Mode: MedicationOrderMode.Telephone, ReadBack: true, Emergency: true));
        var chart = await nurse.GetAsync<List<MarEntryDto>>($"/api/v1/nursing/admissions/{admissionId}/mar");
        return chart.Single(e => e.MedicationOrderId == order.Id && e.Status == MarStatus.Due);
    }

    /// <summary>Ten of the drug received into the store from a vendor's invoice, and approved into stock by someone else.</summary>
    private async Task ReceiveAsync(ApiClient storeKeeper, Guid storeId, Guid itemId)
    {
        var vendor = (await storeKeeper.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await GoodsReceipts.IntoStockAsync(server, storeKeeper, new CreateGoodsReceiptRequest(
            vendor.Id, storeId, null, $"INV-{Letters(10)}", today, today, null,
            [new GoodsReceiptLineInput(itemId, null, $"B{Letters(8)}", null, today.AddYears(2), 10m, 0m, 100m, 150m, 0m, null, AcceptShortExpiry: true)],
            SendForApproval: true));
    }

    private async Task<AdmissionCreated> AdmitAsync(ApiClient frontOffice, ApiClient doctor, Guid patientId)
    {
        var consultantId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var bed = await TestBeds.AddAsync(server, "SPW");
        return await frontOffice.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: patientId, BedId: bed.BedId, Type: AdmissionType.Emergency, Source: AdmissionSource.Direct, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Post-operative pain", ReferredBy: null, PayerType: PayerType.Self, PayerId: null, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null,
            AdmittedAt: null, Notes: null));
    }

    private static async Task<string?> RefusalAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString();
    }

    private async Task<int> FailedSignInsAsync(string userName)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<User>().IgnoreQueryFilters()
            .Where(u => u.UserName == userName).Select(u => u.FailedLoginCount).SingleAsync(Ct);
    }

    private async Task<Guid?> WitnessOfAsync(Guid doseId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicationAdministration>().IgnoreQueryFilters()
            .Where(d => d.Id == doseId).Select(d => d.WitnessUserId).SingleAsync(Ct);
    }

    private async Task<List<AuditEvent>> AuditAsync(Guid userId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.UserId == userId && e.Action.StartsWith("auth.witness_")).ToListAsync(Ct);
    }

    private async Task ChangeAsync<T>(System.Linq.Expressions.Expression<Func<T, bool>> which, Action<T> change) where T : class
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        change(await db.Set<T>().IgnoreQueryFilters().SingleAsync(which, Ct));
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Moves the account <paramref name="userName"/> to work in <paramref name="facilityId"/> alone.</summary>
    private async Task WorksOnlyInAsync(string userName, Guid facilityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var userId = await db.Set<User>().IgnoreQueryFilters().Where(u => u.UserName == userName).Select(u => u.Id).SingleAsync(Ct);
        await db.Set<UserFacility>().Where(f => f.UserId == userId).ExecuteDeleteAsync(Ct);
        db.Add(new UserFacility { UserId = userId, FacilityId = facilityId });
        await db.SaveChangesAsync(Ct);
    }

    private static string CodeAt(string secret, DateTime at) => new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp(at);

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private sealed record Created(Guid Id);
}
