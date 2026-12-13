using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Discharge;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Dialysis;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Features;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Dialysis and the blood bank under their switches, over the real API (MODULE-ROLLOUT-PLAN.md, section 9, items 2 and
/// 5). While one is off, every endpoint of it answers 503 <c>feature.disabled</c> before its handler, so a write records
/// nothing, and it works again when turned back on; the other, and the theatre beside them in the same module, keep
/// working. A doctor's blood order in the EMR makes a request on the blood bank's list only while the blood bank is on,
/// and none is made afterwards for an order saved while it was off. What keeps the two in step still runs while they are
/// off (section 3.4): cancelling an order cancels the request it made, and an admission takes over the dialysis sessions
/// and the blood asked for before it. What was recorded stands: a unit being transfused still holds the discharge, and
/// the ward ends it once the blood bank is back on. The switches are hospital-wide, so this class is in the feature
/// switch collection and turns each switch back on in a <c>finally</c> block.
/// </summary>
[Collection(FeatureSwitchCollection.Name)]
public sealed class DepartmentSwitchTests(HospitalServer server)
{
    private const string Machines = "/api/v1/dialysis/machines";
    private const string Sessions = "/api/v1/dialysis/sessions";
    private const string BloodRequests = "/api/v1/blood-bank/requests";
    private const string Theatres = "/api/v1/ot/theatres";

    private static readonly TransfusionObservationValues Vitals = new(36.8m, 84, 118, 76, 16, 98);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Dialysis_answers_that_it_is_off_while_switched_off_and_works_again_when_switched_on()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var code = "SW-" + Letters(6).ToUpperInvariant();

        (await nurse.GetAsync<List<DialysisMachineDto>>(Machines)).ShouldNotBeEmpty();
        try
        {
            await SwitchAsync(FeatureKeys.Dialysis, enabled: false);

            await RefusedAsync(nurse, HttpMethod.Get, Machines, FeatureCatalog.Dialysis);
            await RefusedAsync(nurse, HttpMethod.Get, Sessions, FeatureCatalog.Dialysis);
            await RefusedAsync(admin, HttpMethod.Post, Machines, FeatureCatalog.Dialysis, new SaveDialysisMachineRequest(
                code, "4008S", "Fresenius", null, "Station 9", SeroStatus.Negative, DialysisMachineStatus.Available, IsActive: true, Version: null));

            // The blood bank and the theatre, beside dialysis in the same module, keep working.
            await AnsweredAsync(nurse, BloodRequests);
            await AnsweredAsync(nurse, Theatres);
        }
        finally
        {
            await SwitchAsync(FeatureKeys.Dialysis, enabled: true);
        }

        (await nurse.GetAsync<List<DialysisMachineDto>>(Machines)).ShouldNotContain(m => m.Code == code, "A write refused while dialysis was off records nothing.");
        await AnsweredAsync(nurse, Sessions);
    }

    [Fact]
    public async Task The_blood_bank_answers_that_it_is_off_while_switched_off_and_works_again_when_switched_on()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var officer = await server.SignInAsync(HospitalServer.Users.BloodBankOfficer);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var patient = await RegisterPatientAsync();

        await AnsweredAsync(doctor, BloodRequests);
        try
        {
            await SwitchAsync(FeatureKeys.BloodBank, enabled: false);

            // Each of its groups: requests and issues, the stock, donors and donations, and the bedside.
            await RefusedAsync(doctor, HttpMethod.Get, BloodRequests, FeatureCatalog.BloodBank);
            await RefusedAsync(doctor, HttpMethod.Get, "/api/v1/blood-bank/units", FeatureCatalog.BloodBank);
            await RefusedAsync(officer, HttpMethod.Get, "/api/v1/blood-bank/donors", FeatureCatalog.BloodBank);
            await RefusedAsync(nurse, HttpMethod.Get, $"/api/v1/blood-bank/patients/{patient.Id}/units", FeatureCatalog.BloodBank);
            await RefusedAsync(doctor, HttpMethod.Post, BloodRequests, FeatureCatalog.BloodBank, new CreateBloodRequestRequest(
                patient.Id, null, null, BloodComponentType.PRBC, 2, BloodRequestUrgency.Routine, "Symptomatic anaemia before surgery", null, 7.2m, null));

            // Dialysis and the theatre keep working.
            await AnsweredAsync(nurse, Machines);
            await AnsweredAsync(nurse, Theatres);
        }
        finally
        {
            await SwitchAsync(FeatureKeys.BloodBank, enabled: true);
        }

        (await RequestsAsync(patient.Id)).ShouldBeEmpty("A write refused while the blood bank was off records nothing.");
        await AnsweredAsync(doctor, BloodRequests);
    }

    [Fact]
    public async Task A_blood_order_from_the_emr_reaches_the_blood_bank_only_while_it_is_on()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await RegisterPatientAsync();
        OrderDto whileOff;
        try
        {
            await SwitchAsync(FeatureKeys.BloodBank, enabled: false);

            // The order is saved, to be printed and sent on paper, and nothing lands on the blood bank's list.
            whileOff = await OrderBloodAsync(doctor, patient.Id);
            whileOff.Items.ShouldHaveSingleItem().ServiceCode.ShouldBe("BB-PRBC");
            (await RequestsAsync(patient.Id)).ShouldBeEmpty();
        }
        finally
        {
            await SwitchAsync(FeatureKeys.BloodBank, enabled: true);
        }

        // Turning the blood bank on fills nothing in afterwards; an order placed now makes its request at once.
        (await RequestsAsync(patient.Id)).ShouldBeEmpty();
        var whileOn = await OrderBloodAsync(doctor, patient.Id);
        var request = (await RequestsAsync(patient.Id)).ShouldHaveSingleItem();
        request.OrderItemId.ShouldBe(whileOn.Items.Single().Id);
        request.OrderItemId.ShouldNotBe(whileOff.Items.Single().Id);
        (request.Status, request.UnitsRequested).ShouldBe((BloodRequestStatus.Pending, 2));
    }

    [Fact]
    public async Task What_keeps_dialysis_and_the_blood_bank_in_step_still_runs_while_they_are_off()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var today = server.Services.GetRequiredService<TimeProvider>().Today();

        // Before the stay: blood asked for twice from the EMR, and a dialysis session booked for today.
        var patient = await RegisterPatientAsync();
        var kept = await OrderBloodAsync(doctor, patient.Id);
        var cancelled = await OrderBloodAsync(doctor, patient.Id);
        await doctor.PutAsync<JsonElement>($"/api/v1/dialysis/patients/{patient.Id}", new SaveDialysisProfileRequest(
            DryWeightKg: 58m, VascularAccess: VascularAccessType.AVF, AccessSite: "Left brachiocephalic", AccessCreatedOn: null,
            ScheduleDays: [Weekday.Tuesday, Weekday.Friday], Shift: DialysisShift.Afternoon, SessionMinutes: 240,
            ReusePolicy: DialyzerReusePolicy.SingleUse, MaxDialyzerUses: 1, NephrologistId: null,
            PrimaryDiagnosis: "CKD stage 5", AnticoagulationNotes: null, IsActive: true, Version: null));
        var sessionId = (await nurse.PostAsync<JsonElement>(Sessions, new ScheduleDialysisRequest(patient.Id, today, DialysisShift.Night, null, null, null)))
            .GetProperty("id").GetGuid();

        try
        {
            await SwitchAsync(FeatureKeys.Dialysis, enabled: false);
            await SwitchAsync(FeatureKeys.BloodBank, enabled: false);

            // Cancelling an order cancels the request it made, though the blood bank is off.
            await doctor.PostAsync($"/api/v1/clinical/orders/items/{cancelled.Items.Single().Id}/cancel", new CancelOrderRequest("Haemoglobin rose after iron"));

            // The admission takes over the session and the blood still asked for, as the copy of who is in a bed is kept.
            var admission = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, patient.Id);

            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<AdmissionRecord>().IgnoreQueryFilters().AnyAsync(a => a.Id == admission.Id, Ct)).ShouldBeTrue();
            (await db.Set<DialysisSession>().IgnoreQueryFilters().SingleAsync(s => s.Id == sessionId, Ct)).AdmissionId.ShouldBe(admission.Id);
            var requests = await RequestsAsync(patient.Id);
            requests.Single(r => r.OrderItemId == cancelled.Items.Single().Id).Status.ShouldBe(BloodRequestStatus.Cancelled);
            requests.Single(r => r.OrderItemId == kept.Items.Single().Id).AdmissionId.ShouldBe(admission.Id);
        }
        finally
        {
            await SwitchAsync(FeatureKeys.BloodBank, enabled: true);
            await SwitchAsync(FeatureKeys.Dialysis, enabled: true);
        }
    }

    [Fact]
    public async Task A_unit_being_transfused_still_holds_the_discharge_while_the_blood_bank_is_off()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var officer = await server.SignInAsync(HospitalServer.Users.BloodBankOfficer);
        var discharge = new CompleteDischargeRequest(DischargeType.Normal, null, "Discharged home", NotifyPatient: false);

        // On the ward: an emergency unit issued for the stay and started at the bedside, and the discharge cleared by billing.
        var patient = await RegisterPatientAsync();
        var stay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, patient.Id);
        var issue = await BloodBedsideCheckTests.IssueUnitAsync(server, officer, doctor, patient.Id, stay.Id, BloodGroup.ONegative, emergency: true);
        await frontOffice.PostAsync($"/api/v1/patients/{patient.Id}/consents",
            new CaptureConsentRequest(ConsentType.BloodTransfusion, null, true, "Ward sister", null, null, null, null));
        var witness = await server.WitnessAsync(nurse, HospitalServer.Users.SecondNurse, "blood.bedside_check", patient.Id);
        var started = await nurse.PostAsync<TransfusionDto>($"/api/v1/blood-bank/issues/{issue.Id}/transfusion",
            new StartTransfusionRequest(patient.Uhid, issue.UnitNumber, witness.ConfirmationId, Vitals, ConsentDeferredReason: null));
        await DischargeStays.InitiateAndClearAsync(server, nurse, stay.Id);
        var end = $"/api/v1/blood-bank/transfusions/{started.Id}/end";
        var completed = new EndTransfusionRequest(null, Stopped: false, StopReason: null, VolumeMl: 280, Vitals, started.Version);

        try
        {
            await SwitchAsync(FeatureKeys.BloodBank, enabled: false);

            // Turning the blood bank off does not end the unit: the stay waits for it, and the bedside, where the ward ends
            // it, answers that the blood bank is off.
            (await DischargeStays.RefusalAsync(nurse, HttpMethod.Post, DischargeStays.Complete(stay.Id), discharge))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, "discharge.transfusion_running"));
            await RefusedAsync(nurse, HttpMethod.Post, end, FeatureCatalog.BloodBank, completed);
        }
        finally
        {
            await SwitchAsync(FeatureKeys.BloodBank, enabled: true);
        }

        // Back on, the ward ends the unit and the patient goes home.
        (await nurse.PostAsync<TransfusionDto>(end, completed)).Status.ShouldBe(TransfusionStatus.Completed);
        (await nurse.PostAsync<DischargeResult>(DischargeStays.Complete(stay.Id), discharge)).Status.ShouldBe(AdmissionStatus.Discharged);
        await DischargeStays.CleanBedAsync(nurse, stay.Id);
    }

    /// <summary>Turns a feature on or off hospital-wide, as the Features screen does.</summary>
    private async Task SwitchAsync(string feature, bool enabled)
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        (await admin.SetFeatureAsync(feature, new SetFeatureRequest(enabled))).Enabled.ShouldBe(enabled);
    }

    /// <summary>The request is refused with 503 <c>feature.disabled</c>, in the words the catalogue gives the department.</summary>
    private static async Task RefusedAsync(ApiClient api, HttpMethod method, string path, FeatureDefinition feature, object? body = null)
    {
        using var response = await api.SendRawAsync(method, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, $"{method} {path}");
        response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
        problem.GetProperty("code").GetString().ShouldBe(FeatureProblems.Code);
        problem.GetProperty("title").GetString().ShouldBe(feature.OffTitle);
        problem.GetProperty("data").GetProperty("feature").GetString().ShouldBe(feature.Code);
    }

    /// <summary>The request is answered as usual.</summary>
    private static async Task AnsweredAsync(ApiClient api, string path)
    {
        using var response = await api.SendRawAsync(HttpMethod.Get, path);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"GET {path}");
    }

    /// <summary>The doctor orders two units of packed red cells from the EMR.</summary>
    private static async Task<OrderDto> OrderBloodAsync(ApiClient doctor, Guid patientId)
    {
        var prbc = (await doctor.GetAsync<List<ServiceItemDto>>("/api/v1/masters/lookups/services?search=BB-PRBC")).Single(s => s.Code == "BB-PRBC");
        return await doctor.PostAsync<OrderDto>("/api/v1/clinical/orders", new PlaceOrderRequest(
            patientId, EncounterId: null, VisitId: null, AdmissionId: null, OrderPriority.Routine, "Hb 6.8, symptomatic anaemia",
            [new OrderLineRequest(prbc.Id, Notes: null, Quantity: 2)], OrderSetId: null, ConfirmDuplicates: true));
    }

    /// <summary>The patient's blood requests, as stored, whatever the switches.</summary>
    private async Task<List<BloodRequest>> RequestsAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        return await db.Set<BloodRequest>().IgnoreQueryFilters().AsNoTracking().Where(r => r.PatientId == patientId).ToListAsync(Ct);
    }

    private async Task<PatientCreated> RegisterPatientAsync()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        return await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mrs.", FirstName: TestPatients.FirstName("Lakshmi"), MiddleName: null, LastName: "Switch" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1970, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
