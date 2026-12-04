using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Stewardship;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Clinical.Features.Stewardship;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.Modules.Clinical.Domain.TelemedicinePrescribing;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A repeated or refilled prescription is the same prescription written again (C-1, review of 2 December 2026): it goes on
/// the source's encounter, visit and stay. An in-patient repeat or refill is charted on the ward's medication chart and
/// queued at the IP pharmacy on the stay, and neither is issued once the stay has ended; an in-patient prescription always
/// names its stay. A repeat after the stewardship team rejected a restricted antibiotic in the stay gets no first doses, and a
/// repeat of a teleconsultation's prescription keeps the telemedicine rules.
/// </summary>
public sealed class PrescriptionRepeatStayTests(HospitalServer server)
{
    private const string Prescriptions = "/api/v1/clinical/prescriptions";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_inpatient_repeat_and_refill_stay_on_the_admission_and_reach_the_chart_and_the_ip_pharmacy()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var drug = await DrugAsync(doctor, "Pantoprazole", "DRG-PANTO40");

        var source = await SignAsync(doctor, await WriteAsync(doctor, patient.Id, stay.Id, drug, refills: 1, visitId: stay.VisitId));

        // The repeat is a draft on the same stay and its visit; signed, it is charted and queued at the IP pharmacy.
        var repeat = await doctor.PostAsync<PrescriptionDto>($"{Prescriptions}/{source.Id}/repeat");
        (repeat.AdmissionId, repeat.VisitId, repeat.IsInpatient).ShouldBe((stay.Id, stay.VisitId, true));
        var repeated = await SignAsync(doctor, repeat);
        (await ChartedAsync(nurse, stay.Id, repeated.Id)).ShouldBeTrue("the repeat is on the ward's medication chart");
        (await QueuedAsync(repeated.Id)).ShouldBe((true, stay.Id));

        // The refill, likewise.
        var refill = (await doctor.PostAsync<SignPrescriptionResult>($"{Prescriptions}/{source.Id}/refill",
            new RefillPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false))).Prescription;
        (refill.AdmissionId, refill.VisitId, refill.IsInpatient, refill.RefillOfPrescriptionId).ShouldBe((stay.Id, stay.VisitId, true, source.Id));
        (await ChartedAsync(nurse, stay.Id, refill.Id)).ShouldBeTrue("the refill is on the ward's medication chart");
        (await QueuedAsync(refill.Id)).ShouldBe((true, stay.Id));
    }

    [Fact]
    public async Task Neither_is_issued_once_the_stay_has_ended_and_an_inpatient_prescription_names_its_stay()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var drug = await DrugAsync(doctor, "Pantoprazole", "DRG-PANTO40");
        var source = await SignAsync(doctor, await WriteAsync(doctor, patient.Id, stay.Id, drug, refills: 2));

        // An in-patient prescription with no stay would be signed and then neither charted nor issued.
        (await RefusalAsync(doctor, Prescriptions, Request(patient.Id, admissionId: null, inpatient: true, drug, refills: 0)))
            .ShouldBe((HttpStatusCode.BadRequest, "validation"));

        // The stay ends: the admission was made in error.
        await nurse.PostAsync($"{DischargeStays.Admissions}/{stay.Id}/cancel", new CancelAdmissionRequest("Admitted to the wrong record"));

        // Repeating or refilling it on the ended stay is refused, and no refill is used up.
        (await RefusalAsync(doctor, $"{Prescriptions}/{source.Id}/repeat", null)).ShouldBe((HttpStatusCode.UnprocessableEntity, "admission.cancelled"));
        (await RefusalAsync(doctor, $"{Prescriptions}/{source.Id}/refill",
            new RefillPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "admission.cancelled"));
        (await doctor.GetAsync<PrescriptionDto>($"{Prescriptions}/{source.Id}")).RefillsRemaining.ShouldBe(2);
    }

    [Fact]
    public async Task A_repeat_after_the_stewardship_team_rejected_the_antibiotic_in_the_stay_has_no_first_doses()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var microbiologist = await server.SignInAsync(Users.Pathologist);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var meropenem = await DrugAsync(doctor, "Meropenem", "DRG-MEROP1G");

        // Meropenem is signed on the stay and the team rejects it.
        var source = await SignAsync(doctor, await WriteAsync(doctor, patient.Id, stay.Id, meropenem, refills: 0, route: "IV", dose: "1 g", DoseFrequency.TDS));
        var asked = await ApprovalAsync(doctor, source.PrescriptionNumber);
        asked.ApprovalOverdue.ShouldBeFalse("a first request has its 24 hours of first doses");
        await microbiologist.PostAsync<AntimicrobialApprovalDto>($"/api/v1/ams/approvals/{asked.Id}/decision",
            new DecideRequest(Approve: false, Days: null, "Not indicated: no evidence of infection", asked.Version));

        // Repeated on the same stay, it waits for the team with no first doses: the rejection carries over.
        var repeat = await doctor.PostAsync<PrescriptionDto>($"{Prescriptions}/{source.Id}/repeat");
        repeat.AdmissionId.ShouldBe(stay.Id);
        var repeated = await SignAsync(doctor, repeat);
        var waiting = await ApprovalAsync(doctor, repeated.PrescriptionNumber);
        (waiting.Status, waiting.ApprovalOverdue).ShouldBe((ApprovalStatus.Pending, true));
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var request = await db.Set<AntimicrobialApproval>().IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == waiting.Id, Ct);
        (request.NoFirstDoses, request.FollowsRejection).ShouldBe((true, true));
    }

    [Fact]
    public async Task An_outpatient_repeat_or_refill_goes_on_the_visit_while_it_is_open_and_on_none_once_it_is_over()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var patientId = (await LabVerificationTests.RegisterPatientAsync(server)).Id;
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var departmentId = (await frontOffice.GetAsync<JsonElement>($"/api/v1/masters/practitioners/{practitionerId}")).GetProperty("departmentId").GetGuid();
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patientId, VisitType.OutPatient, departmentId, practitionerId, null, PayerType.Self, null, ReferralSource.Self, null, "Acidity", false, null,
            null, TokenPriority.Normal, IssueToken: false, NotifyPatient: false));
        var encounter = await doctor.PostAsync<EncounterDetail>("/api/v1/emr/encounters", new StartEncounterRequest(
            patientId, visit.Id, AdmissionId: null, Type: null, DepartmentId: null, PractitionerId: null, TemplateId: null, ChiefComplaint: "Acidity"));
        var drug = await DrugAsync(doctor, "Pantoprazole", "DRG-PANTO40");
        var source = await SignAsync(doctor, await doctor.PostAsync<PrescriptionDto>(Prescriptions, new CreatePrescriptionRequest(
            patientId, encounter.Id, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 1,
            [Line(drug, "Oral", "1 tab", DoseFrequency.OD)])));
        (source.EncounterId, source.VisitId).ShouldBe(((Guid?)encounter.Id, (Guid?)visit.Id));

        // While the visit goes on, a repeat is written in it.
        var repeat = await doctor.PostAsync<PrescriptionDto>($"{Prescriptions}/{source.Id}/repeat");
        (repeat.EncounterId, repeat.VisitId).ShouldBe(((Guid?)encounter.Id, (Guid?)visit.Id));

        // Once the visit is over, a repeat or a refill is a prescription of its own, on no old encounter or visit.
        await frontOffice.PostAsync($"/api/v1/visits/{visit.Id}/complete");
        var later = await doctor.PostAsync<PrescriptionDto>($"{Prescriptions}/{source.Id}/repeat");
        (later.EncounterId, later.VisitId, later.AdmissionId).ShouldBe(((Guid?)null, (Guid?)null, (Guid?)null));
        var refill = (await doctor.PostAsync<SignPrescriptionResult>($"{Prescriptions}/{source.Id}/refill",
            new RefillPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false))).Prescription;
        (refill.EncounterId, refill.VisitId).ShouldBe(((Guid?)null, (Guid?)null));
    }

    [Fact]
    public async Task A_repeat_of_a_teleconsultations_prescription_keeps_the_telemedicine_rules()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var patientId = (await LabVerificationTests.RegisterPatientAsync(server)).Id;
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();

        // A first teleconsultation by phone: a medicine on no Telemedicine list is not prescribed in it.
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patientId, VisitType.Telehealth, null, practitionerId, null, PayerType.Self, null, ReferralSource.Self, null, "Phone consultation", false, null,
            null, TokenPriority.Normal, IssueToken: false, NotifyPatient: false));
        var encounter = await doctor.PostAsync<EncounterDetail>("/api/v1/emr/encounters", new StartEncounterRequest(
            patientId, visit.Id, AdmissionId: null, Type: null, DepartmentId: null, PractitionerId: null, TemplateId: null, ChiefComplaint: "Teleconsultation"));
        encounter.Type.ShouldBe(EncounterType.Telehealth);
        var morphine = await DrugAsync(doctor, "Morphine", "DRG-MORPH10");
        var draft = await doctor.PostAsync<PrescriptionDto>(Prescriptions, new CreatePrescriptionRequest(
            patientId, encounter.Id, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 0,
            [Line(morphine, "IV", "10 mg", DoseFrequency.STAT)]));
        (await SignRefusalAsync(doctor, draft)).ShouldBe(ProhibitedCode);

        // The draft is cancelled and repeated: the repeat is written in the same teleconsultation, so it is refused too.
        await doctor.PostAsync<PrescriptionDto>($"{Prescriptions}/{draft.Id}/cancel", new CancelPrescriptionRequest("Written again"));
        var repeat = await doctor.PostAsync<PrescriptionDto>($"{Prescriptions}/{draft.Id}/repeat");
        (repeat.EncounterId, repeat.VisitId).ShouldBe((encounter.Id, visit.Id));
        (await SignRefusalAsync(doctor, repeat)).ShouldBe(ProhibitedCode);
    }

    [Fact]
    public async Task A_visit_left_open_from_an_earlier_day_is_not_carried_to_a_repeat_or_refill()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var departmentId = (await frontOffice.GetAsync<JsonElement>($"/api/v1/masters/practitioners/{practitionerId}")).GetProperty("departmentId").GetGuid();
        var drug = await DrugAsync(doctor, "Pantoprazole", "DRG-PANTO40");

        // An out-patient consultation of today, with a signed prescription that may be refilled once: a repeat goes on it.
        var (visit, encounter, patientId) = await ConsultationAsync(frontOffice, doctor, VisitType.OutPatient, departmentId, practitionerId);
        var source = await SignAsync(doctor, await doctor.PostAsync<PrescriptionDto>(Prescriptions, new CreatePrescriptionRequest(
            patientId, encounter.Id, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 1,
            [Line(drug, "Oral", "1 tab", DoseFrequency.OD)])));
        var today = await doctor.PostAsync<PrescriptionDto>($"{Prescriptions}/{source.Id}/repeat");
        (today.EncounterId, today.VisitId).ShouldBe(((Guid?)encounter.Id, (Guid?)visit.Id));

        // Three months on, the visit was never closed at the desk: a repeat or a refill is a prescription of its own.
        await BackdateAsync(visit.Id, days: 90);
        var later = await doctor.PostAsync<PrescriptionDto>($"{Prescriptions}/{source.Id}/repeat");
        (later.EncounterId, later.VisitId).ShouldBe(((Guid?)null, (Guid?)null));
        var refill = (await doctor.PostAsync<SignPrescriptionResult>($"{Prescriptions}/{source.Id}/refill",
            new RefillPrescriptionRequest(OverrideReason: null, AcknowledgeWarnings: true, ConfirmControlledDrugs: false))).Prescription;
        (refill.EncounterId, refill.VisitId).ShouldBe(((Guid?)null, (Guid?)null));

        // A teleconsultation's visit is never completed: repeated the same day its prescription stays on it, months later not.
        var (call, consultation, caller) = await ConsultationAsync(frontOffice, doctor, VisitType.Telehealth, null, practitionerId);
        var draft = await doctor.PostAsync<PrescriptionDto>(Prescriptions, new CreatePrescriptionRequest(
            caller, consultation.Id, VisitId: null, AdmissionId: null, IsInpatient: false, PractitionerId: null, Notes: null, Advice: null, RefillsAllowed: 0,
            [Line(drug, "Oral", "1 tab", DoseFrequency.OD)]));
        var sameDay = await doctor.PostAsync<PrescriptionDto>($"{Prescriptions}/{draft.Id}/repeat");
        (sameDay.EncounterId, sameDay.VisitId).ShouldBe(((Guid?)consultation.Id, (Guid?)call.Id));
        await BackdateAsync(call.Id, days: 90);
        var inPerson = await doctor.PostAsync<PrescriptionDto>($"{Prescriptions}/{draft.Id}/repeat");
        (inPerson.EncounterId, inPerson.VisitId).ShouldBe(((Guid?)null, (Guid?)null));
    }

    // ------------------------------------------------------------------ steps

    /// <summary>A new patient's visit of the kind given, checked in by the desk, and the doctor's consultation in it.</summary>
    private async Task<(VisitDetail Visit, EncounterDetail Encounter, Guid PatientId)> ConsultationAsync(ApiClient frontOffice, ApiClient doctor, VisitType type,
        Guid? departmentId, Guid practitionerId)
    {
        var patientId = (await LabVerificationTests.RegisterPatientAsync(server)).Id;
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patientId, type, departmentId, practitionerId, null, PayerType.Self, null, ReferralSource.Self, null, "Acidity", false, null,
            null, TokenPriority.Normal, IssueToken: false, NotifyPatient: false));
        var encounter = await doctor.PostAsync<EncounterDetail>("/api/v1/emr/encounters", new StartEncounterRequest(
            patientId, visit.Id, AdmissionId: null, Type: null, DepartmentId: null, PractitionerId: null, TemplateId: null, ChiefComplaint: "Acidity"));
        return (visit, encounter, patientId);
    }

    /// <summary>The visit as if it began <paramref name="days"/> days earlier, and was left open since.</summary>
    private async Task BackdateAsync(Guid visitId, int days)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var visits = scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Visit>().IgnoreQueryFilters().Where(v => v.Id == visitId);
        var began = (await visits.Select(v => v.VisitedAt).SingleAsync(Ct)).AddDays(-days);
        (await visits.ExecuteUpdateAsync(s => s.SetProperty(v => v.VisitedAt, began), Ct)).ShouldBe(1);
    }

    /// <summary>A medicine of the seeded drug master, found as a prescriber finds it: by name.</summary>
    private static async Task<PrescribableDrug> DrugAsync(ApiClient doctor, string name, string code) =>
        (await doctor.GetAsync<List<PrescribableDrug>>($"/api/v1/emr/drugs?search={Uri.EscapeDataString(name)}")).Single(d => d.Code == code);

    private static PrescriptionItemRequest Line(PrescribableDrug drug, string route, string dose, DoseFrequency frequency) => new(
        drug.Id, drug.Name, drug.GenericName, drug.Strength, drug.DosageForm, route, dose, frequency, CustomFrequency: null, DosesPerDay: null, DurationDays: 3,
        Quantity: 9, Instructions: null, drug.IsControlled, drug.ControlledSchedule);

    private static CreatePrescriptionRequest Request(Guid patientId, Guid? admissionId, bool inpatient, PrescribableDrug drug, int refills,
        string route = "Oral", string dose = "1 tab", DoseFrequency frequency = DoseFrequency.OD, Guid? visitId = null) =>
        new(patientId, EncounterId: null, visitId, admissionId, inpatient, PractitionerId: null, Notes: null, Advice: null, refills,
            [Line(drug, route, dose, frequency)]);

    /// <summary>An in-patient prescription on the stay, and on the stay's own visit when <paramref name="visitId"/> names it.</summary>
    private static Task<PrescriptionDto> WriteAsync(ApiClient doctor, Guid patientId, Guid admissionId, PrescribableDrug drug, int refills,
        string route = "Oral", string dose = "1 tab", DoseFrequency frequency = DoseFrequency.OD, Guid? visitId = null) =>
        doctor.PostAsync<PrescriptionDto>(Prescriptions, Request(patientId, admissionId, inpatient: true, drug, refills, route, dose, frequency, visitId));

    private static SignPrescriptionRequest Sign(PrescriptionDto rx) =>
        new("Reviewed: clinically needed for this patient now.", AcknowledgeWarnings: true, ConfirmControlledDrugs: true, rx.Version);

    private static async Task<PrescriptionDto> SignAsync(ApiClient doctor, PrescriptionDto draft) =>
        (await doctor.PostAsync<SignPrescriptionResult>($"{Prescriptions}/{draft.Id}/sign", Sign(draft))).Prescription;

    /// <summary>The code signing the prescription is refused with.</summary>
    private static async Task<string?> SignRefusalAsync(ApiClient doctor, PrescriptionDto draft)
    {
        using var response = await doctor.SendRawAsync(HttpMethod.Post, $"{Prescriptions}/{draft.Id}/sign", Sign(draft));
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("code").GetString();
    }

    private static Task<(HttpStatusCode Status, string? Code)> RefusalAsync(ApiClient api, string path, object? body) =>
        DischargeStays.RefusalAsync(api, HttpMethod.Post, path, body);

    /// <summary>Whether the prescription's line is on the stay's medication chart.</summary>
    private static async Task<bool> ChartedAsync(ApiClient nurse, Guid admissionId, Guid prescriptionId) =>
        (await nurse.GetAsync<List<MedicationOrderDto>>($"/api/v1/nursing/admissions/{admissionId}/medication-orders"))
        .Any(o => o.PrescriptionId == prescriptionId);

    /// <summary>The prescription's pharmacy queue entry: whether it is the IP pharmacy's, and the stay it is issued on.</summary>
    private async Task<(bool IsInpatient, Guid? AdmissionId)> QueuedAsync(Guid prescriptionId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var entry = await db.Set<PharmacyQueueEntry>().IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.PrescriptionId == prescriptionId, Ct);
        return (entry.IsInpatient, entry.AdmissionId);
    }

    private static async Task<AntimicrobialApprovalDto> ApprovalAsync(ApiClient doctor, string prescriptionNumber) =>
        (await doctor.GetAsync<List<AntimicrobialApprovalDto>>("/api/v1/ams/approvals?queue=Pending&mine=true"))
        .Single(a => a.PrescriptionNumber == prescriptionNumber);
}
