using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Discharge;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Ot;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.DischargeStays;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Specialty work and the stay, over the real API. Blood asked for in casualty and a dialysis session booked at the OPD join
/// the patient's stay when he is admitted, so a unit being transfused holds his discharge and what they are charged from
/// then goes to the running IP bill; when the stay ends first they go back to where they came from. Blood and an operation
/// ordered in the EMR during the stay, and not begun when it ends, are cancelled with it, on the order too. A patient signed
/// in for an operation (the WHO Sign-in done) is the theatre's, received in pre-op or not. And an API caller cannot hang the
/// work on another patient's stay or visit.
/// </summary>
public sealed class SpecialtyCareStayTests(HospitalServer server)
{
    private const string Bank = "/api/v1/blood-bank";
    private static readonly TransfusionObservationValues Vitals = new(36.8m, 84, 118, 76, 16, 98);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Blood_asked_for_before_the_admission_joins_the_stay_and_a_unit_running_from_it_holds_the_discharge()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        await server.SignInAsync(HospitalServer.Users.SecondNurse);
        var nurse = server.FromOwnAddress(await server.SignInAsync(HospitalServer.Users.Nurse));
        var officer = await OfficerAsync();
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Ramesh", "Casualty" + Letters(8), isVip: false);

        // In casualty, before any admission: an emergency unit released by the treating doctor and issued.
        var unitId = await UnitAsync(server, officer, BloodGroup.ONegative);
        var request = await doctor.PostAsync<Created>($"{Bank}/requests", new CreateBloodRequestRequest(
            patient.Id, AdmissionId: null, VisitId: null, BloodComponentType.PRBC, Units: 1, BloodRequestUrgency.Emergency,
            "Haemorrhagic shock after a road accident", RequiredBy: null, HaemoglobinGdl: 5.9m, PlateletCount: null));
        (await doctor.GetAsync<BloodRequestDetail>($"{Bank}/requests/{request.Id}")).AdmissionId.ShouldBeNull();
        await server.AuthoriseEmergencyReleaseAsync(request.Id, "Haemorrhagic shock, no time to group and cross-match");
        var issue = await officer.PostAsync<BloodIssueDto>($"{Bank}/requests/{request.Id}/issues", new IssueBloodRequest(unitId, "Staff nurse Asha"));

        // He is admitted from casualty: the blood is the stay's now.
        var stay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, patient.Id);
        (await doctor.GetAsync<BloodRequestDetail>($"{Bank}/requests/{request.Id}")).AdmissionId.ShouldBe(stay.Id);

        // The unit is started on the ward, on the consent taken for it in casualty.
        await frontOffice.PostAsync<Created>($"/api/v1/patients/{patient.Id}/consents",
            new CaptureConsentRequest(ConsentType.BloodTransfusion, null, true, "Casualty sister", null, null, null, null));
        var witness = await nurse.PostAsync<WitnessConfirmed>("/api/v1/auth/witness",
            new { userName = HospitalServer.Users.SecondNurse, password = server.Password, code = (string?)null, purpose = "blood.bedside_check", patientId = patient.Id });
        (await nurse.PostAsync<TransfusionDto>($"{Bank}/issues/{issue.Id}/transfusion",
            new StartTransfusionRequest(patient.Uhid, issue.UnitNumber, witness.ConfirmationId, Vitals, null))).Status.ShouldBe(TransfusionStatus.InProgress);

        // The ward cannot discharge him while it runs.
        await InitiateAndClearAsync(server, nurse, stay.Id);
        (await RefusalAsync(nurse, HttpMethod.Post, Complete(stay.Id), Discharged()))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "discharge.transfusion_running"));

        // Ended, the discharge goes through.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<Transfusion>().IgnoreQueryFilters().Where(t => t.IssueId == issue.Id)
                .ExecuteUpdateAsync(t => t.SetProperty(x => x.Status, TransfusionStatus.Completed).SetProperty(x => x.EndedAt, DateTimeOffset.UtcNow), Ct);
        }

        (await nurse.PostAsync<DischargeResult>(Complete(stay.Id), Discharged())).Status.ShouldBe(AdmissionStatus.Discharged);
        await CleanBedAsync(nurse, stay.Id);
    }

    [Fact]
    public async Task Blood_asked_for_before_the_stay_goes_back_to_its_visit_with_its_issued_unit_when_the_stay_ends()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        await server.SignInAsync(HospitalServer.Users.SecondNurse);
        var nurse = server.FromOwnAddress(await server.SignInAsync(HospitalServer.Users.Nurse));
        var officer = await OfficerAsync();
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Karthik", "Daycare" + Letters(8), isVip: false);

        // At the day-care unit, before any admission: a unit asked for, released and issued.
        var unitId = await UnitAsync(server, officer, BloodGroup.ONegative);
        var request = await doctor.PostAsync<Created>($"{Bank}/requests", new CreateBloodRequestRequest(
            patient.Id, AdmissionId: null, VisitId: null, BloodComponentType.PRBC, Units: 1, BloodRequestUrgency.Emergency,
            "Thalassaemia major, pre-transfusion Hb 6.2 g/dl", RequiredBy: null, HaemoglobinGdl: 6.2m, PlateletCount: null));
        await server.AuthoriseEmergencyReleaseAsync(request.Id, "Symptomatic anaemia, no time to cross-match");
        var issue = await officer.PostAsync<BloodIssueDto>($"{Bank}/requests/{request.Id}/issues", new IssueBloodRequest(unitId, "Staff nurse Asha"));

        // Admitted overnight, the blood joins the stay; the stay ends (here the admission is cancelled) with the unit still on
        // the ward. The request goes back to where it came from, issued unit and all.
        var stay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, patient.Id);
        (await doctor.GetAsync<BloodRequestDetail>($"{Bank}/requests/{request.Id}")).AdmissionId.ShouldBe(stay.Id);
        await CancelAsync(frontOffice, nurse, stay.Id);
        var after = await doctor.GetAsync<BloodRequestDetail>($"{Bank}/requests/{request.Id}");
        (after.AdmissionId, after.Status).ShouldBe((null, BloodRequestStatus.Issued));

        // So the unit can still be started, not refused for a stay that has ended.
        (await StartAsync(frontOffice, nurse, patient.Id, patient.Uhid, issue)).Status.ShouldBe(TransfusionStatus.InProgress);
    }

    [Theory]
    [InlineData(true, "Patient discharged", "Patient discharged before surgery", "Patient discharged before the sample was collected")]
    [InlineData(false, "Admission cancelled", "Admission cancelled", "Admission cancelled: Admitted only for the test")]
    public async Task Work_ordered_in_the_emr_and_not_begun_when_the_stay_ends_is_cancelled_on_the_order_too(
        bool discharged, string bloodReason, string surgeryReason, string testReason)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var (patient, stay) = await AdmitAsync(server, frontOffice, doctor);

        // On one order of the stay the doctor asks for blood, a hernia repair and a blood test.
        var blood = BloodBankServiceCodes.For(BloodComponentType.PRBC);
        var order = await doctor.PostAsync<OrderDto>("/api/v1/clinical/orders", new PlaceOrderRequest(
            patient.Id, EncounterId: null, stay.VisitId, stay.Id, OrderPriority.Routine, "Right inguinal hernia, Hb 7.2 g/dl",
            [
                new OrderLineRequest(await ServiceAsync(doctor, blood), null, 2),
                new OrderLineRequest(await ServiceAsync(doctor, "PROC-HERNIA"), null),
                new OrderLineRequest(await ServiceAsync(doctor, "LAB-CRP"), null),
            ],
            OrderSetId: null, ConfirmDuplicates: false));
        (order.Status, order.Items.Count).ShouldBe((ClinicalOrderStatus.Active, 3));

        // The doctor has the patient's orders open in the EMR when the stay ends, before any of it is begun.
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        if (discharged)
        {
            await InitiateAndClearAsync(server, nurse, stay.Id);
            (await nurse.PostAsync<DischargeResult>(Complete(stay.Id), Discharged())).Status.ShouldBe(AdmissionStatus.Discharged);
            await CleanBedAsync(nurse, stay.Id);
        }
        else
        {
            await CancelAsync(frontOffice, nurse, stay.Id);
        }

        // The EMR is told of the order, once for the lines of all three departments, and the doctor finds it cancelled, each
        // line with its department's reason.
        (await emr.AllHeardAsync(order.Id)).ShouldHaveSingleItem().PatientId.ShouldBe(patient.Id);
        var ended = await doctor.GetAsync<OrderDto>($"/api/v1/clinical/orders/{order.Id}");
        ended.Items.Select(i => (i.ServiceCode, i.Status, i.CancelReason)).ShouldBe(
            [
                (blood, OrderItemStatus.Cancelled, $"Blood request cancelled: {bloodReason}"),
                ("PROC-HERNIA", OrderItemStatus.Cancelled, $"Surgery cancelled: {surgeryReason}"),
                ("LAB-CRP", OrderItemStatus.Cancelled, testReason),
            ],
            ignoreOrder: true);
        ended.Status.ShouldBe(ClinicalOrderStatus.Cancelled);
    }

    [Fact]
    public async Task A_unit_of_a_request_of_no_stay_running_for_an_admitted_patient_holds_the_discharge()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        await server.SignInAsync(HospitalServer.Users.SecondNurse);
        var nurse = server.FromOwnAddress(await server.SignInAsync(HospitalServer.Users.Nurse));
        var officer = await OfficerAsync();
        var (patientId, visit) = await EmergencyDepartmentTests.EmergencyVisitAsync(frontOffice);
        var stay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, patientId);
        var uhid = (await frontOffice.GetAsync<PatientDetail>($"/api/v1/patients/{patientId}")).Uhid;

        // Asked for on his casualty visit while he is in a bed: the request names the visit and no stay.
        var unitId = await UnitAsync(server, officer, BloodGroup.ONegative);
        var request = await doctor.PostAsync<Created>($"{Bank}/requests", new CreateBloodRequestRequest(
            patientId, AdmissionId: null, VisitId: visit.Id, BloodComponentType.PRBC, Units: 1, BloodRequestUrgency.Emergency,
            "Haemorrhage from a forearm wound", RequiredBy: null, HaemoglobinGdl: 6.4m, PlateletCount: null));
        (await doctor.GetAsync<BloodRequestDetail>($"{Bank}/requests/{request.Id}")).AdmissionId.ShouldBeNull();
        await server.AuthoriseEmergencyReleaseAsync(request.Id, "Haemorrhage, no time to cross-match");
        var issue = await officer.PostAsync<BloodIssueDto>($"{Bank}/requests/{request.Id}/issues", new IssueBloodRequest(unitId, "Staff nurse Asha"));
        (await StartAsync(frontOffice, nurse, patientId, uhid, issue)).Status.ShouldBe(TransfusionStatus.InProgress);

        // The unit runs in his bed: the stay is not discharged under it.
        await InitiateAndClearAsync(server, nurse, stay.Id);
        (await RefusalAsync(nurse, HttpMethod.Post, Complete(stay.Id), Discharged()))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "discharge.transfusion_running"));

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<Transfusion>().IgnoreQueryFilters().Where(t => t.IssueId == issue.Id)
                .ExecuteUpdateAsync(t => t.SetProperty(x => x.Status, TransfusionStatus.Completed).SetProperty(x => x.EndedAt, DateTimeOffset.UtcNow), Ct);
        }

        (await nurse.PostAsync<DischargeResult>(Complete(stay.Id), Discharged())).Status.ShouldBe(AdmissionStatus.Discharged);
        await CleanBedAsync(nurse, stay.Id);
    }

    /// <summary>Starts the issued unit at the bedside: the consent, the second nurse's witness, the wristband and the bag.</summary>
    private async Task<TransfusionDto> StartAsync(ApiClient frontOffice, ApiClient nurse, Guid patientId, string uhid, BloodIssueDto issue)
    {
        await frontOffice.PostAsync<Created>($"/api/v1/patients/{patientId}/consents",
            new CaptureConsentRequest(ConsentType.BloodTransfusion, null, true, "Ward sister", null, null, null, null));
        var witness = await nurse.PostAsync<WitnessConfirmed>("/api/v1/auth/witness",
            new { userName = HospitalServer.Users.SecondNurse, password = server.Password, code = (string?)null, purpose = "blood.bedside_check", patientId });
        return await nurse.PostAsync<TransfusionDto>($"{Bank}/issues/{issue.Id}/transfusion",
            new StartTransfusionRequest(uhid, issue.UnitNumber, witness.ConfirmationId, Vitals, null));
    }

    [Fact]
    public async Task Dialysis_booked_at_the_opd_joins_the_stay_and_goes_back_to_the_opd_when_the_stay_is_cancelled()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Anand", "Dialysis" + Letters(8), isVip: false);
        await doctor.PutAsync<JsonElement>($"/api/v1/dialysis/patients/{patient.Id}", new SaveDialysisProfileRequest(
            DryWeightKg: 61m, VascularAccess: VascularAccessType.AVF, AccessSite: "Left radiocephalic", AccessCreatedOn: null,
            ScheduleDays: [Weekday.Monday, Weekday.Wednesday, Weekday.Friday], Shift: DialysisShift.Morning, SessionMinutes: 240,
            ReusePolicy: DialyzerReusePolicy.SingleUse, MaxDialyzerUses: 1, NephrologistId: null, PrimaryDiagnosis: "CKD stage 5",
            AnticoagulationNotes: null, IsActive: true, Version: null));
        await DialysisInfectionStatusTests.PutOnStatusAsync(server, doctor, patient.Id, SeroStatus.Negative);

        // Booked at the OPD for tomorrow, before any admission: an out-patient session.
        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5)).AddDays(1);
        var sessionId = (await nurse.PostAsync<JsonElement>("/api/v1/dialysis/sessions",
            new ScheduleDialysisRequest(patient.Id, tomorrow, DialysisShift.Afternoon, null, null, null))).GetProperty("id").GetGuid();
        (await nurse.GetAsync<DialysisSessionDetail>($"/api/v1/dialysis/sessions/{sessionId}")).AdmissionId.ShouldBeNull();

        // Admitted today, tomorrow's session is IP dialysis, charged to the stay.
        var stay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, patient.Id);
        (await nurse.GetAsync<DialysisSessionDetail>($"/api/v1/dialysis/sessions/{sessionId}")).AdmissionId.ShouldBe(stay.Id);

        // The admission was a mistake: the session goes back to the OPD, still booked.
        await CancelAsync(frontOffice, nurse, stay.Id);
        var after = await nurse.GetAsync<DialysisSessionDetail>($"/api/v1/dialysis/sessions/{sessionId}");
        (after.AdmissionId, after.Status).ShouldBe((null, DialysisSessionStatus.Scheduled));
        await nurse.PostAsync($"/api/v1/dialysis/sessions/{sessionId}/cancel", new CancelDialysisRequest("Booked only for a test of the stay", PatientDidNotCome: false));
    }

    [Fact]
    public async Task A_patient_signed_in_for_an_operation_is_the_theatres_though_not_received_in_pre_op()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var (patient, stay) = await AdmitAsync(server, frontOffice, doctor);
        var surgeonId = (await doctor.GetAsync<AuthUser>("/api/v1/auth/me")).PractitionerId.ShouldNotBeNull();
        var booking = await doctor.PostAsync<SurgeryCreated>("/api/v1/ot/bookings", new CreateSurgeryBookingRequest(
            PatientId: patient.Id, AdmissionId: stay.Id, VisitId: null, ProcedureServiceItemId: null, ProcedureCode: null, ProcedureName: "Excision of lipoma",
            Laterality: Laterality.NotApplicable, Diagnosis: "Lipoma of the back", SurgeonId: surgeonId, AssistantIds: null, AnaesthetistId: null,
            AnaesthesiaType: AnaesthesiaType.Local, Priority: SurgeryPriority.Elective, PreferredDate: null, TheatreId: null,
            ScheduledStart: null, ScheduledEnd: null, Notes: null));

        // On its day the case is taken straight to the table: the WHO Sign-in is done while it is still scheduled, never
        // received in pre-op (the theatre's own steps are covered by their tests).
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<SurgeryBooking>().IgnoreQueryFilters().Where(b => b.Id == booking.Id)
                .ExecuteUpdateAsync(b => b.SetProperty(x => x.Status, SurgeryStatus.Scheduled).SetProperty(x => x.SignInCompletedAt, DateTimeOffset.UtcNow), Ct);
        }

        await InitiateAndClearAsync(server, nurse, stay.Id);
        (await RefusalAsync(nurse, HttpMethod.Post, Complete(stay.Id), Discharged())).ShouldBe((HttpStatusCode.UnprocessableEntity, "discharge.in_theatre"));

        // Called off, the discharge goes through.
        await doctor.PostAsync($"/api/v1/ot/bookings/{booking.Id}/cancel", new SurgeryReasonRequest("Patient wishes to go home first"));
        (await nurse.PostAsync<DischargeResult>(Complete(stay.Id), Discharged())).Status.ShouldBe(AdmissionStatus.Discharged);
        await CleanBedAsync(nurse, stay.Id);
    }

    [Fact]
    public async Task Work_is_not_hung_on_another_patients_stay_or_visit()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var (_, othersStay) = await AdmitAsync(server, frontOffice, doctor);
        var (othersPatientId, othersVisit) = await EmergencyDepartmentTests.EmergencyVisitAsync(frontOffice);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Suresh", "Encounter" + Letters(8), isVip: false);
        var surgeonId = (await doctor.GetAsync<AuthUser>("/api/v1/auth/me")).PractitionerId.ShouldNotBeNull();
        othersPatientId.ShouldNotBe(patient.Id);

        (await FieldRefusalAsync(doctor, $"{Bank}/requests", new CreateBloodRequestRequest(
                patient.Id, othersStay.Id, null, BloodComponentType.PRBC, 1, BloodRequestUrgency.Routine, "Symptomatic anaemia, Hb 7.1 g/dl", null, 7.1m, null)))
            .ShouldBe("admissionId: Choose an admission of this patient.");
        (await FieldRefusalAsync(doctor, "/api/v1/ot/bookings", new CreateSurgeryBookingRequest(
                PatientId: patient.Id, AdmissionId: null, VisitId: othersVisit.Id, ProcedureServiceItemId: null, ProcedureCode: null,
                ProcedureName: "Excision of sebaceous cyst", Laterality: Laterality.NotApplicable, Diagnosis: null, SurgeonId: surgeonId, AssistantIds: null,
                AnaesthetistId: null, AnaesthesiaType: AnaesthesiaType.Local, Priority: SurgeryPriority.Elective, PreferredDate: null, TheatreId: null,
                ScheduledStart: null, ScheduledEnd: null, Notes: null)))
            .ShouldBe("visitId: Choose a visit of this patient.");

        // Nothing was booked for the patient.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<BloodRequest>().IgnoreQueryFilters().AnyAsync(r => r.PatientId == patient.Id, Ct)).ShouldBeFalse();
            (await db.Set<SurgeryBooking>().IgnoreQueryFilters().AnyAsync(b => b.PatientId == patient.Id, Ct)).ShouldBeFalse();
        }

        await CancelAsync(frontOffice, nurse, othersStay.Id);
    }

    /// <summary>The answer is 400 for one field: "field: message".</summary>
    private static async Task<string> FieldRefusalAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, text);
        using var problem = JsonDocument.Parse(text);
        var field = problem.RootElement.GetProperty("errors").EnumerateObject().ToList().ShouldHaveSingleItem();
        return $"{field.Name}: {field.Value[0].GetString()}";
    }

    private static CompleteDischargeRequest Discharged() => new(DischargeType.Normal, null, "Discharged home", NotifyPatient: false);

    /// <summary>The service of <paramref name="code"/>, as the EMR's search offers it.</summary>
    private static async Task<Guid> ServiceAsync(ApiClient doctor, string code) =>
        (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?orderable=true&search={code}")).Single(s => s.Code == code).Id;

    private async Task<ApiClient> OfficerAsync()
    {
        var userName = "it-bbstay-" + Letters(8);
        await server.CreateStaffAccountAsync(userName, SystemRoles.BloodBankOfficer);
        return await server.SignInAsync(userName);
    }

    /// <summary>A unit of <paramref name="group"/> packed red cells collected, tested and verified by a second officer.</summary>
    internal static async Task<Guid> UnitAsync(HospitalServer server, ApiClient officer, BloodGroup group)
    {
        var donor = await officer.PostAsync<Created>($"{Bank}/donors", new SaveDonorRequest(
            FirstName: "Ravi", LastName: "Donor" + Letters(8), Gender: Gender.Male, DateOfBirth: new DateOnly(1985, 1, 1).AddDays(Random.Shared.Next(3650)),
            BloodGroup: null, Phone: "9" + Digits(9), Email: null, Address: null, Occupation: null, ConsentToNotify: true, Notes: null));
        var screening = await officer.PostAsync<DonorScreeningDto>($"{Bank}/donors/{donor.Id}/screenings", new ScreenDonorRequest(
            HaemoglobinGdl: 14.2m, WeightKg: 68m, Systolic: 122, Diastolic: 78, Pulse: 74, TemperatureC: 36.8m,
            Answers: DonorEligibility.Questions.Select(q => new ScreeningAnswer(q.Key, Yes: false)).ToList()));
        var donation = await officer.PostAsync<Created>($"{Bank}/donors/{donor.Id}/donations", new CollectDonationRequest(
            ScreeningId: screening.Id, BagNumber: null, BagType: BloodBagType.Triple, VolumeMl: 450, Type: DonationType.Voluntary,
            ReplacementForPatientId: null, CollectedAt: null, DonorReaction: null, Notes: null));
        var units = await officer.PostAsync<List<BloodUnitDto>>($"{Bank}/donations/{donation.Id}/components",
            new SeparateComponentsRequest([new ComponentPlan(BloodComponentType.PRBC, 280, "Blood bank fridge 1")]));
        var loaded = await officer.GetAsync<DonationDetail>($"{Bank}/donations/{donation.Id}");
        await officer.PutAsync($"{Bank}/donations/{donation.Id}/lab-results", new RecordLabResultsRequest(
            group, TtiResult.NonReactive, TtiResult.NonReactive, TtiResult.NonReactive, TtiResult.NonReactive, TtiResult.NonReactive, loaded.Version));
        await server.VerifyDonationAsync(donation.Id);
        return units.Single().Id;
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private sealed record Created(Guid Id);
}
