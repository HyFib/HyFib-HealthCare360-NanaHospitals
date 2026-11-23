using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Clinical.Features.VitalRegistration;
using HyFib.HealthCare360.Modules.Clinical.Features.Vitals;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabSamples;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Discharge;
using HyFib.HealthCare360.Modules.Inpatient.Features.EarlyWarning;
using HyFib.HealthCare360.Platform.Auditing;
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
/// A planned discharge waits while an early-warning escalation of the stay has no response (<see cref="EarlyWarningDischargeHold"/>)
/// and while tests drawn have no released result (<see cref="PendingResults"/>), over the real API and PostgreSQL. Each
/// refuses the discharge with the hold's message and the holds in the problem's data; a doctor discharges anyway with a
/// clinical reason of at least ten characters, audited at Critical with the holds gone over; nobody else does. A death is
/// not held by them.
/// </summary>
public sealed class DischargeHoldOverrideTests(HospitalServer server)
{
    private const string Escalated = "Reviewed at 4 pm: NEWS2 back to 3 after fluids; daughter to bring him to the medical OPD on Monday.";
    private const string ResultsFollowedUp = "CRP result to be phoned to the son by Dr. Rao's clinic nurse tomorrow; reviewed in the OPD on Friday.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_unanswered_early_warning_escalation_holds_a_planned_discharge_until_a_doctor_gives_the_reason()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (patient, stay) = await AdmitAsync(server, frontOffice, doctor);
        await EscalateAsync(nurse, patient.Id, stay.Id);
        await InitiateAndClearAsync(server, nurse, stay.Id);
        var home = new CompleteDischargeRequest(DischargeType.Normal, null, "Discharged home", NotifyPatient: false);

        // Refused with the hold's message, the holds in the data for the screen: a doctor may go over this one.
        var refused = await ProblemAsync(nurse, Complete(stay.Id), home, HttpStatusCode.UnprocessableEntity);
        refused.GetProperty("code").GetString().ShouldBe(EarlyWarningDischargeHold.Code);
        var detail = refused.GetProperty("detail").GetString().ShouldNotBeNull();
        detail.ShouldContain("NEWS2 10");
        detail.ShouldContain("no response recorded");
        var hold = refused.GetProperty("data").GetProperty("holds").EnumerateArray().ShouldHaveSingleItem();
        (hold.GetProperty("code").GetString(), hold.GetProperty("overridable").GetBoolean()).ShouldBe((EarlyWarningDischargeHold.Code, true));
        (await StatusAsync(nurse, stay.Id)).ShouldBe(AdmissionStatus.DischargeInitiated, "the refused discharge changed nothing");

        // A reason too short is refused as a field; the nurse, who is not a doctor, does not go over the hold.
        var shortReason = await ProblemAsync(doctor, Complete(stay.Id), home with { HoldOverrideReason = "Seen, ok." }, HttpStatusCode.BadRequest);
        shortReason.GetProperty("errors").TryGetProperty("holdOverrideReason", out _).ShouldBeTrue();
        var seen = KeysOf(refused);
        (await ProblemAsync(nurse, Complete(stay.Id), home with { HoldOverrideReason = Escalated, AcknowledgedHolds = seen }, HttpStatusCode.UnprocessableEntity))
            .GetProperty("code").GetString().ShouldBe(DischargeHolds.DoctorOnlyCode);

        // A reason written for other holds does not go over this one: the doctor has not seen it.
        var unseen = await ProblemAsync(doctor, Complete(stay.Id),
            home with { HoldOverrideReason = Escalated, AcknowledgedHolds = [PendingResults.Code] }, HttpStatusCode.UnprocessableEntity);
        unseen.GetProperty("data").GetProperty("holds").EnumerateArray().ShouldHaveSingleItem().GetProperty("code").GetString().ShouldBe(EarlyWarningDischargeHold.Code);
        (await StatusAsync(nurse, stay.Id)).ShouldBe(AdmissionStatus.DischargeInitiated);

        // The doctor discharges him anyway, with the clinical reason for the hold they saw: audited at Critical, naming the hold gone over.
        (await doctor.PostAsync<DischargeResult>(Complete(stay.Id),
            home with { HoldOverrideReason = Escalated, AcknowledgedHolds = seen })).Status.ShouldBe(AdmissionStatus.Discharged);
        var audited = await OverrideAuditAsync(patient.Id);
        audited.Severity.ShouldBe(AuditSeverity.Critical);
        audited.Summary.ShouldContain("NEWS2 10");
        audited.Summary.ShouldContain(Escalated);
        await CleanBedAsync(nurse, stay.Id);
    }

    [Fact]
    public async Task Tests_drawn_with_no_result_hold_a_planned_discharge_until_a_doctor_says_how_they_will_be_followed_up()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var lab = await server.SignInAsync(Users.Lab);
        var (patient, stay) = await AdmitAsync(server, frontOffice, doctor);
        var (test, tube) = await DrawCrpAsync(doctor, lab, patient.Id, stay.Id, stay.VisitId);
        await InitiateAndClearAsync(server, nurse, stay.Id);
        var home = new CompleteDischargeRequest(DischargeType.Normal, null, "Discharged home", NotifyPatient: false);

        // Refused, naming the test, the tube and when it was drawn.
        var refused = await ProblemAsync(nurse, Complete(stay.Id), home, HttpStatusCode.UnprocessableEntity);
        refused.GetProperty("code").GetString().ShouldBe(PendingResults.Code);
        var detail = refused.GetProperty("detail").GetString().ShouldNotBeNull();
        detail.ShouldContain(test);
        detail.ShouldContain(tube);
        detail.ShouldContain("drawn ");
        refused.GetProperty("data").GetProperty("holds").EnumerateArray().ShouldHaveSingleItem().GetProperty("overridable").GetBoolean().ShouldBeTrue();
        (await StatusAsync(nurse, stay.Id)).ShouldBe(AdmissionStatus.DischargeInitiated);

        // The doctor says how the result will be followed up and by whom: the patient goes home, and the result still comes.
        (await doctor.PostAsync<DischargeResult>(Complete(stay.Id),
            home with { HoldOverrideReason = ResultsFollowedUp, AcknowledgedHolds = KeysOf(refused) })).Status.ShouldBe(AdmissionStatus.Discharged);
        var audited = await OverrideAuditAsync(patient.Id);
        audited.Severity.ShouldBe(AuditSeverity.Critical);
        audited.Summary.ShouldContain(tube);
        audited.Summary.ShouldContain(ResultsFollowedUp);
        (await AccessionAsync(lab, patient.Id)).Items.Single(i => i.TestCode == "LAB-CRP").Status.ShouldBe(LabOrderItemStatus.Collected,
            "a test already drawn carries on to its result");
        await CleanBedAsync(nurse, stay.Id);
    }

    [Fact]
    public async Task A_sample_collected_while_the_stay_is_being_discharged_waits_for_it_and_draws_nothing_the_discharge_withdrew()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var lab = await server.SignInAsync(Users.Lab);
        var (patient, stay) = await AdmitAsync(server, frontOffice, doctor);
        var crp = (await doctor.GetAsync<List<ServiceItemDto>>("/api/v1/masters/lookups/services?search=LAB-CRP")).Single(s => s.Code == "LAB-CRP").Id;
        await doctor.PostAsync<OrderDto>("/api/v1/clinical/orders", new PlaceOrderRequest(
            patient.Id, EncounterId: null, stay.VisitId, stay.Id, OrderPriority.Routine, "Fever for three days", [new OrderLineRequest(crp, null)], OrderSetId: null,
            ConfirmDuplicates: true));
        var accession = await AccessionAsync(lab, patient.Id);
        var item = accession.Items.Single(i => i.TestCode == "LAB-CRP");

        // A discharge holds the stay's lock: it has read the stay's tests (none drawn), withdrawn the one not drawn, and closes the stay.
        await using var discharge = await HeldTransaction.HoldAsync(server, $"SELECT pg_advisory_xact_lock({EncounterLocks.Key(stay.Id)})");
        await discharge.ExecuteAsync($"UPDATE diagnostics.lab_order_items SET status = 'Cancelled' WHERE id = {item.Id}");
        await discharge.ExecuteAsync($"UPDATE inpatient.admissions SET status = 'Discharged', discharged_at = now() WHERE id = {stay.Id}");

        // Meanwhile the phlebotomist collects the tube: the collection waits for the stay's lock.
        var collecting = lab.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/orders/{accession.Id}/collect",
            new CollectSamplesRequest([item.SampleId.ShouldNotBeNull()], null, "Ward"));
        await HeldTransaction.WaitUntilWaitedForAsync(server, EncounterLocks.Key(stay.Id), 1, "the collection should wait for the stay's lock");
        await discharge.CommitAsync();

        // It then finds the test withdrawn and draws nothing: no result is left outstanding on the closed stay.
        using (var collected = await collecting)
        {
            collected.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await collected.Content.ReadAsStringAsync(Ct));
            (await collected.Content.ReadAsStringAsync(Ct)).ShouldContain("lab.nothing_to_collect");
        }

        (await AccessionAsync(lab, patient.Id)).Items.Single(i => i.TestCode == "LAB-CRP").Status.ShouldBe(LabOrderItemStatus.Cancelled);
    }

    [Fact]
    public async Task A_reason_given_for_the_pending_results_does_not_go_over_an_escalation_that_opened_afterwards()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var lab = await server.SignInAsync(Users.Lab);
        var (patient, stay) = await AdmitAsync(server, frontOffice, doctor);
        await DrawCrpAsync(doctor, lab, patient.Id, stay.Id, stay.VisitId);
        await InitiateAndClearAsync(server, nurse, stay.Id);
        var home = new CompleteDischargeRequest(DischargeType.Normal, null, "Discharged home", NotifyPatient: false);

        // The doctor sees only the pending result and writes how it will be followed up; before they send it, the nurse's
        // observations open an emergency escalation.
        var first = await ProblemAsync(doctor, Complete(stay.Id), home, HttpStatusCode.UnprocessableEntity);
        first.GetProperty("code").GetString().ShouldBe(PendingResults.Code);
        await EscalateAsync(nurse, patient.Id, stay.Id);

        var refused = await ProblemAsync(doctor, Complete(stay.Id),
            home with { HoldOverrideReason = ResultsFollowedUp, AcknowledgedHolds = KeysOf(first) }, HttpStatusCode.UnprocessableEntity);
        var codes = refused.GetProperty("data").GetProperty("holds").EnumerateArray().Select(h => h.GetProperty("code").GetString()).ToList();
        codes.ShouldContain(EarlyWarningDischargeHold.Code, "the screen shows the new hold");
        codes.ShouldContain(PendingResults.Code);
        (await StatusAsync(nurse, stay.Id)).ShouldBe(AdmissionStatus.DischargeInitiated, "nothing was gone over");
        (await OverrideAuditsAsync(patient.Id)).ShouldBe(0);

        // Having seen both, the doctor gives the reason and the patient goes.
        (await doctor.PostAsync<DischargeResult>(Complete(stay.Id),
            home with { HoldOverrideReason = Escalated + " " + ResultsFollowedUp, AcknowledgedHolds = KeysOf(refused) }))
            .Status.ShouldBe(AdmissionStatus.Discharged);
        (await OverrideAuditsAsync(patient.Id)).ShouldBe(1);
        await CleanBedAsync(nurse, stay.Id);
    }

    [Fact]
    public async Task A_reason_given_for_one_escalation_does_not_go_over_a_second_one_raised_since()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (patient, stay) = await AdmitAsync(server, frontOffice, doctor);
        Task<VitalsDto> RecordAsync(int rr, int spo2, bool oxygen, int sbp, int pulse, decimal temperature) =>
            nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{patient.Id}/vitals", new RecordVitalsRequest(
                null, null, temperature, TemperatureUnit.Celsius, pulse, rr, sbp, sbp - 40, spo2, oxygen, null, null, null, null, GlucoseTiming.Random, null, null,
                Consciousness.Alert, SpO2Scale.Scale1));

        // Respiration 26 alone scores 3: an urgent escalation. The doctor sees that hold and writes the reason.
        (await RecordAsync(rr: 26, spo2: 97, oxygen: false, sbp: 120, pulse: 80, 37.0m)).News2.ShouldNotBeNull().Total.ShouldBe(3);
        await InitiateAndClearAsync(server, nurse, stay.Id);
        var home = new CompleteDischargeRequest(DischargeType.Normal, null, "Discharged home", NotifyPatient: false);
        var first = await ProblemAsync(doctor, Complete(stay.Id), home, HttpStatusCode.UnprocessableEntity);
        first.GetProperty("code").GetString().ShouldBe(EarlyWarningDischargeHold.Code);

        // Before the doctor sends it, he worsens: NEWS2 10, an emergency escalation, the same kind of hold naming one more.
        (await RecordAsync(rr: 24, spo2: 93, oxygen: true, sbp: 104, pulse: 112, 38.4m)).News2.ShouldNotBeNull().Total.ShouldBe(10);
        (await nurse.GetAsync<List<EscalationDto>>($"/api/v1/nursing/admissions/{stay.Id}/escalations")).Count(e => e.Status == EscalationStatus.Open).ShouldBe(2);

        // The reason written for the first escalation does not go over the second: refused, with the hold as it now stands.
        var refused = await ProblemAsync(doctor, Complete(stay.Id),
            home with { HoldOverrideReason = Escalated, AcknowledgedHolds = KeysOf(first) }, HttpStatusCode.UnprocessableEntity);
        refused.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain("NEWS2 10");
        KeysOf(refused).ShouldNotBe(KeysOf(first));
        (await StatusAsync(nurse, stay.Id)).ShouldBe(AdmissionStatus.DischargeInitiated);

        // Having seen both, the doctor discharges him on the reason.
        (await doctor.PostAsync<DischargeResult>(Complete(stay.Id), home with { HoldOverrideReason = Escalated, AcknowledgedHolds = KeysOf(refused) }))
            .Status.ShouldBe(AdmissionStatus.Discharged);
        await CleanBedAsync(nurse, stay.Id);
    }

    /// <summary>What a refused discharge's holds name (their keys): what the screen sends back when the doctor gives the reason.</summary>
    private static List<string> KeysOf(JsonElement refused) =>
        [.. refused.GetProperty("data").GetProperty("holds").EnumerateArray().Select(h => h.GetProperty("key").GetString()!)];

    [Fact]
    public async Task An_escalation_raised_by_vital_signs_entered_in_error_no_longer_holds_the_discharge()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (patient, stay) = await AdmitAsync(server, frontOffice, doctor);
        var vitals = await EscalateAsync(nurse, patient.Id, stay.Id);
        await InitiateAndClearAsync(server, nurse, stay.Id);
        var home = new CompleteDischargeRequest(DischargeType.Normal, null, "Discharged home", NotifyPatient: false);
        (await ProblemAsync(nurse, Complete(stay.Id), home, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().ShouldBe(EarlyWarningDischargeHold.Code);

        // The observations were of another patient's bed: marked entered in error, the escalation they raised is closed.
        await nurse.PostAsync<VitalsDto>($"/api/v1/emr/vitals/{vitals.Id}/entered-in-error", new EnteredInErrorRequest("Taken at the wrong bed"));

        var escalation = (await nurse.GetAsync<List<EscalationDto>>($"/api/v1/nursing/admissions/{stay.Id}/escalations")).ShouldHaveSingleItem();
        escalation.Status.ShouldBe(EscalationStatus.EnteredInError);
        (await nurse.PostAsync<DischargeResult>(Complete(stay.Id), home)).Status.ShouldBe(AdmissionStatus.Discharged);
        (await OverrideAuditsAsync(patient.Id)).ShouldBe(0, "nothing was gone over");
        await CleanBedAsync(nurse, stay.Id);
    }

    [Fact]
    public async Task A_death_is_not_held_by_an_unanswered_escalation_or_tests_drawn()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var lab = await server.SignInAsync(Users.Lab);
        var (patient, stay) = await AdmitAsync(server, frontOffice, doctor);
        await EscalateAsync(nurse, patient.Id, stay.Id);
        await DrawCrpAsync(doctor, lab, patient.Id, stay.Id, stay.VisitId);

        // The patient dies; the certificate is confirmed by a second doctor, and the stay is closed as expired, no reason asked.
        var death = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths",
            BirthsAndDeathsTests.Certificate(patient.Id, DateTimeOffset.UtcNow.AddMinutes(-30)) with { AdmissionId = stay.Id });
        await DeathCertificateConfirmationTests.ConfirmAsync(server, death);
        (await nurse.PostAsync<DischargeResult>(Complete(stay.Id), new CompleteDischargeRequest(DischargeType.Expired, null, "Declared dead at 06:10 by the duty doctor",
            NotifyPatient: false))).Status.ShouldBe(AdmissionStatus.Expired);
        (await OverrideAuditsAsync(patient.Id)).ShouldBe(0, "nothing was gone over");
        await CleanBedAsync(nurse, stay.Id);
    }

    /// <summary>
    /// The nurse records his observations: respiration 24, SpO₂ 93 on oxygen, systolic 104, pulse 112, alert, 38.4 °C,
    /// NEWS2 10, which opens an emergency escalation of the stay that nobody answers.
    /// </summary>
    private static async Task<VitalsDto> EscalateAsync(ApiClient nurse, Guid patientId, Guid admissionId)
    {
        var observations = await nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{patientId}/vitals", new RecordVitalsRequest(
            null, null, 38.4m, TemperatureUnit.Celsius, 112, 24, 104, 64, 93, true, null, null, null, null, GlucoseTiming.Random, null, null,
            Consciousness.Alert, SpO2Scale.Scale1));
        observations.News2.ShouldNotBeNull().Total.ShouldBe(10);
        var escalation = (await nurse.GetAsync<List<EscalationDto>>($"/api/v1/nursing/admissions/{admissionId}/escalations")).ShouldHaveSingleItem();
        escalation.Status.ShouldBe(EscalationStatus.Open);
        return observations;
    }

    /// <summary>The doctor orders a CRP on the stay and the lab draws its tube at the bedside: the test's name and the tube's number.</summary>
    private static async Task<(string Test, string Tube)> DrawCrpAsync(ApiClient doctor, ApiClient lab, Guid patientId, Guid admissionId, Guid visitId)
    {
        var crp = (await doctor.GetAsync<List<ServiceItemDto>>("/api/v1/masters/lookups/services?search=LAB-CRP")).Single(s => s.Code == "LAB-CRP").Id;
        await doctor.PostAsync<OrderDto>("/api/v1/clinical/orders", new PlaceOrderRequest(
            patientId, EncounterId: null, visitId, admissionId, OrderPriority.Routine, "Fever for three days", [new OrderLineRequest(crp, null)], OrderSetId: null,
            ConfirmDuplicates: true));
        var accession = await AccessionAsync(lab, patientId);
        var item = accession.Items.Single(i => i.TestCode == "LAB-CRP");
        var label = (await lab.PostAsync<List<SampleLabel>>($"/api/v1/lab/orders/{accession.Id}/collect",
            new CollectSamplesRequest([item.SampleId.ShouldNotBeNull()], null, "Ward"))).ShouldHaveSingleItem();
        return (item.TestName, label.Barcode);
    }

    /// <summary>The patient's one lab accession, made from the doctor's order.</summary>
    private static async Task<LabOrderDetail> AccessionAsync(ApiClient lab, Guid patientId)
    {
        var listed = (await lab.GetAsync<PagedResult<LabOrderListItem>>($"/api/v1/lab/orders?patientId={patientId}")).Items.ShouldHaveSingleItem();
        return await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{listed.Id}");
    }

    private static async Task<AdmissionStatus> StatusAsync(ApiClient api, Guid admissionId) =>
        Enum.Parse<AdmissionStatus>((await api.GetAsync<JsonElement>($"{Admissions}/{admissionId}")).GetProperty("status").GetString()!);

    /// <summary>The answer has <paramref name="status"/>: its problem.</summary>
    private static async Task<JsonElement> ProblemAsync(ApiClient api, string path, object body, HttpStatusCode status)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
    }

    /// <summary>The audit entry of the discharge over a hold of the patient's stay.</summary>
    private async Task<(AuditSeverity Severity, string Summary)> OverrideAuditAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var entry = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.PatientId == patientId && e.Action == "discharge.holds_overridden")
            .Select(e => new { e.Severity, e.Summary })
            .SingleAsync(Ct);
        return (entry.Severity, entry.Summary ?? string.Empty);
    }

    private async Task<int> OverrideAuditsAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .CountAsync(e => e.PatientId == patientId && e.Action == "discharge.holds_overridden", Ct);
    }
}
