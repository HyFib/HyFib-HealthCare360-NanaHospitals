using System.Globalization;
using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Dialysis;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Server.Persistence.Migrations;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A dialysis patient's serology over the real API: there is no default status, so a patient enrolled with no lab result behind
/// one is awaiting serology and is scheduled and started only on a machine dedicated to patients awaiting serology; and a
/// sero-negative patient whose re-screening is overdue is refused a booking or a start unless the nephrologist or the dialysis
/// medical officer goes ahead with a clinical reason (at least 10 characters), audited at Critical and kept on the session.
/// </summary>
public sealed class DialysisSerologyTests(HospitalServer server)
{
    private const string Reason = "Sample drawn this morning, result pending";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_patient_enrolled_with_no_evidence_is_awaiting_serology_and_only_an_awaiting_serology_machine_takes_them()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var patient = await RegisterPatientAsync();
        var awaitingMachine = await MachineAsync(SeroStatus.AwaitingSerology);
        var negativeMachine = await MachineAsync(SeroStatus.Negative);

        // Enrolled with the nephrologist's form alone: no status, no test date, and no re-screening to speak of.
        await doctor.PutAsync<JsonElement>($"/api/v1/dialysis/patients/{patient.Id}", DialysisInfectionStatusTests.Profile(null));
        var profile = await doctor.GetAsync<DialysisProfileDto>($"/api/v1/dialysis/patients/{patient.Id}");
        (profile.SeroStatus, profile.SeroTestedOn, profile.SeroLabResultId, profile.SeroRescreeningDue)
            .ShouldBe((SeroStatus.AwaitingSerology, null, null, false));

        // A status is never put back to "awaiting" (the validator refuses it, naming the field, with no code); a request with no
        // status is refused rather than read as sero-negative; and without a lab result none is put on record.
        var change = DialysisInfectionStatusTests.Change(patient.Id);
        (await RefusalAsync(doctor, HttpMethod.Post, change,
            new ChangeInfectionStatusRequest(SeroStatus.AwaitingSerology, Guid.CreateVersion7(), "Back to awaiting", profile.Version)))
            .ShouldBe((HttpStatusCode.BadRequest, null));
        (await RefusalAsync(doctor, HttpMethod.Post, change, new { labResultId = Guid.CreateVersion7(), reason = "No status given", version = profile.Version }))
            .ShouldBe((HttpStatusCode.BadRequest, null));
        (await RefusalAsync(doctor, HttpMethod.Post, $"/api/v1/dialysis/patients/{patient.Id}/infection-status",
            new ChangeInfectionStatusRequest(SeroStatus.Negative, Guid.CreateVersion7(), "Looks negative to me", profile.Version)))
            .ShouldBe((HttpStatusCode.BadRequest, "validation"));

        // Scheduled on a sero-negative machine: refused. On the awaiting-serology machine: booked, and started only on it.
        var day = FarDay();
        (await RefusalAsync(nurse, HttpMethod.Post, "/api/v1/dialysis/sessions",
            new ScheduleDialysisRequest(patient.Id, day, DialysisShift.Morning, negativeMachine, null, null)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.sero_mismatch"));
        var session = await nurse.PostAsync<Created>("/api/v1/dialysis/sessions",
            new ScheduleDialysisRequest(patient.Id, day, DialysisShift.Morning, awaitingMachine, null, null));
        await nurse.PostAsync($"/api/v1/dialysis/sessions/{session.Id}/pre-assessment", new PreDialysisRequest(64.5m, 150, 90, 82, 36.8m, 2500));
        (await RefusalAsync(nurse, HttpMethod.Post, $"/api/v1/dialysis/sessions/{session.Id}/start", Start(negativeMachine)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.sero_mismatch"));
        await nurse.PostAsync($"/api/v1/dialysis/sessions/{session.Id}/start", Start(awaitingMachine));
        var running = await nurse.GetAsync<DialysisSessionDetail>($"/api/v1/dialysis/sessions/{session.Id}");
        (running.Status, running.SeroStatus, running.RescreeningOverdue).ShouldBe((DialysisSessionStatus.InProgress, SeroStatus.AwaitingSerology, false));
        await nurse.PostAsync($"/api/v1/dialysis/sessions/{session.Id}/complete", new CompleteDialysisRequest(62.1m, 130, 80, 78, null, [], null));

        // The verified, non-reactive results of all three screens, and a second doctor's approval, put the status on record: now only
        // a sero-negative machine takes them.
        profile = await DialysisInfectionStatusTests.PutOnStatusAsync(server, doctor, patient.Id, SeroStatus.Negative);
        profile.SeroStatus.ShouldBe(SeroStatus.Negative);
        profile.SeroTestedOn.ShouldNotBeNull();
        var near = NearDay();
        (await RefusalAsync(nurse, HttpMethod.Post, "/api/v1/dialysis/sessions",
            new ScheduleDialysisRequest(patient.Id, near, DialysisShift.Morning, awaitingMachine, null, null)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.sero_mismatch"));
        await nurse.PostAsync<Created>("/api/v1/dialysis/sessions", new ScheduleDialysisRequest(patient.Id, near, DialysisShift.Morning, negativeMachine, null, null));
    }

    [Fact]
    public async Task The_upgrade_makes_a_sero_negative_profile_typed_on_the_old_form_overdue_for_re_screening_until_verified_results_are_recorded()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var unverified = await RegisterPatientAsync();
        var verified = await RegisterPatientAsync();
        var positive = await RegisterPatientAsync();
        var machine = await MachineAsync(SeroStatus.Negative);
        foreach (var patient in new[] { unverified, verified, positive })
        {
            await doctor.PutAsync<JsonElement>($"/api/v1/dialysis/patients/{patient.Id}", DialysisInfectionStatusTests.Profile(null));
        }

        // Stand for profiles enrolled before the change: sero-negative and HBsAg-positive as typed on the form a month ago, with
        // no result behind them, and one put on sero-negative on verified results.
        var today = server.Services.GetRequiredService<TimeProvider>().Today();
        var typedOn = today.AddDays(-30);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var profiles = scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<DialysisPatientProfile>().IgnoreQueryFilters();
            await profiles.Where(p => p.PatientId == unverified.Id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.SeroStatus, SeroStatus.Negative).SetProperty(p => p.SeroTestedOn, typedOn), Ct);
            await profiles.Where(p => p.PatientId == positive.Id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.SeroStatus, SeroStatus.HBsAg).SetProperty(p => p.SeroTestedOn, typedOn), Ct);
        }

        await DialysisInfectionStatusTests.PutOnStatusAsync(server, doctor, verified.Id, SeroStatus.Negative);

        // What the upgrade runs (migration AddAwaitingSerologyAndSurgicalCountsFlag), twice: it is idempotent.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Database.ExecuteSqlRawAsync(AddAwaitingSerologyAndSurgicalCountsFlag.LegacySeroStatusSql, Ct);
            (await db.Database.ExecuteSqlRawAsync(AddAwaitingSerologyAndSurgicalCountsFlag.LegacySeroStatusSql, Ct)).ShouldBe(0);
        }

        // Typed in as sero-negative: still sero-negative, on the machines it uses, but its date rests on no result, so it is
        // overdue for re-screening (the note keeps the date typed), and a booking needs the doctor's reason.
        var legacy = await doctor.GetAsync<DialysisProfileDto>($"/api/v1/dialysis/patients/{unverified.Id}");
        (legacy.SeroStatus, legacy.SeroTestedOn, legacy.SeroRescreeningDue).ShouldBe((SeroStatus.Negative, (DateOnly?)null, true));
        legacy.SeroChangedByName.ShouldBe(
            $"HealthCare360 upgrade: tested {typedOn.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)} as typed on the old form, no verified result on record");
        var booking = new ScheduleDialysisRequest(unverified.Id, NearDay(), DialysisShift.Morning, machine, null, null);
        (await RefusalAsync(nurse, HttpMethod.Post, "/api/v1/dialysis/sessions", booking)).ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.rescreening_overdue"));

        // The others are as they were.
        (await doctor.GetAsync<DialysisProfileDto>($"/api/v1/dialysis/patients/{verified.Id}")).ShouldSatisfyAllConditions(
            p => p.SeroStatus.ShouldBe(SeroStatus.Negative), p => p.SeroTestedOn.ShouldBe(today));
        (await doctor.GetAsync<DialysisProfileDto>($"/api/v1/dialysis/patients/{positive.Id}")).ShouldSatisfyAllConditions(
            p => p.SeroStatus.ShouldBe(SeroStatus.HBsAg), p => p.SeroTestedOn.ShouldBe(typedOn));

        // Re-screened on verified results, it is no longer overdue and is booked without a reason.
        var rescreened = await DialysisInfectionStatusTests.RescreenAsync(server, doctor, unverified.Id);
        (rescreened.SeroStatus, rescreened.SeroTestedOn, rescreened.SeroRescreeningDue).ShouldBe((SeroStatus.Negative, (DateOnly?)today, false));
        await nurse.PostAsync<Created>("/api/v1/dialysis/sessions", booking);
    }

    [Fact]
    public async Task A_patient_whose_rescreening_is_overdue_is_refused_a_booking_or_a_start_without_a_doctors_reason_and_it_is_audited()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var patient = await RegisterPatientAsync();
        var machine = await MachineAsync(SeroStatus.Negative);
        await doctor.PutAsync<JsonElement>($"/api/v1/dialysis/patients/{patient.Id}", DialysisInfectionStatusTests.Profile(null));
        await DialysisInfectionStatusTests.PutOnStatusAsync(server, doctor, patient.Id, SeroStatus.Negative);

        // The last result is months old: a missed seroconversion would keep them on the negative machines.
        var today = server.Services.GetRequiredService<TimeProvider>().Today();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<DialysisPatientProfile>().IgnoreQueryFilters()
                .Where(p => p.PatientId == patient.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.SeroTestedOn, today.AddDays(-120)), Ct);
        }

        var profile = await doctor.GetAsync<DialysisProfileDto>($"/api/v1/dialysis/patients/{patient.Id}");
        profile.SeroRescreeningDue.ShouldBeTrue();

        // Booking: refused with no reason; a reason from the nurse, or a short one from the doctor, does not count.
        var day = FarDay();
        var schedule = new ScheduleDialysisRequest(patient.Id, day, DialysisShift.Morning, machine, null, null);
        (await RefusalAsync(nurse, HttpMethod.Post, "/api/v1/dialysis/sessions", schedule)).ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.rescreening_overdue"));
        (await RefusalAsync(nurse, HttpMethod.Post, "/api/v1/dialysis/sessions", schedule with { RescreeningReason = Reason }))
            .ShouldBe((HttpStatusCode.Forbidden, "dialysis.rescreening_override_doctor"));
        (await RefusalAsync(doctor, HttpMethod.Post, "/api/v1/dialysis/sessions", schedule with { RescreeningReason = "pending" }))
            .ShouldBe((HttpStatusCode.BadRequest, "validation"));

        // The nephrologist goes ahead on the clinical reason: booked, and the session says it is on an overdue re-screening.
        var session = await doctor.PostAsync<Created>("/api/v1/dialysis/sessions", schedule with { RescreeningReason = Reason });
        var path = $"/api/v1/dialysis/sessions/{session.Id}";
        var booked = await nurse.GetAsync<DialysisSessionDetail>(path);
        (booked.RescreeningOverdue, booked.RescreeningOverrideReason, booked.SeroRescreeningOverdueNow).ShouldBe((true, Reason, true));
        booked.RescreeningOverrideByName.ShouldNotBeNullOrWhiteSpace();
        var booking = await AuditAsync(patient.Id);
        booking.Severity.ShouldBe(AuditSeverity.Critical);
        booking.Summary.ShouldContain(Reason);

        // Starting is judged again: the nurse is refused, the doctor starts it on a reason.
        await nurse.PostAsync($"{path}/pre-assessment", new PreDialysisRequest(64.5m, 150, 90, 82, 36.8m, 2500));
        (await RefusalAsync(nurse, HttpMethod.Post, $"{path}/start", Start(machine))).ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.rescreening_overdue"));
        (await RefusalAsync(nurse, HttpMethod.Post, $"{path}/start", Start(machine) with { RescreeningReason = Reason }))
            .ShouldBe((HttpStatusCode.Forbidden, "dialysis.rescreening_override_doctor"));
        (await nurse.GetAsync<DialysisSessionDetail>(path)).Status.ShouldBe(DialysisSessionStatus.Scheduled);
        await doctor.PostAsync($"{path}/start", Start(machine) with { RescreeningReason = "Result of the repeat HBsAg awaited; sample sent at 7 am" });

        var started = await nurse.GetAsync<DialysisSessionDetail>(path);
        (started.Status, started.RescreeningOverdue, started.RescreeningOverrideReason)
            .ShouldBe((DialysisSessionStatus.InProgress, true, "Result of the repeat HBsAg awaited; sample sent at 7 am"));
        var start = await AuditAsync(patient.Id);
        start.Severity.ShouldBe(AuditSeverity.Critical);
        start.Summary.ShouldContain("repeat HBsAg awaited");
        await nurse.PostAsync($"{path}/complete", new CompleteDialysisRequest(62.1m, 130, 80, 78, null, [], null));

        // The patient is re-screened: three fresh non-reactive screens, recorded as a re-screening at once (the status does not
        // change, so no second person). A current result needs no reason at all.
        profile = await DialysisInfectionStatusTests.RescreenAsync(server, doctor, patient.Id);
        (profile.SeroStatus, profile.SeroTestedOn, profile.SeroRescreeningDue).ShouldBe((SeroStatus.Negative, (DateOnly?)today, false));
        var current = await nurse.PostAsync<Created>("/api/v1/dialysis/sessions",
            new ScheduleDialysisRequest(patient.Id, today, DialysisShift.Morning, machine, null, null));
        var currentSession = await nurse.GetAsync<DialysisSessionDetail>($"/api/v1/dialysis/sessions/{current.Id}");
        (currentSession.RescreeningOverdue, currentSession.RescreeningOverrideReason, currentSession.SeroRescreeningOverdueNow).ShouldBe((false, null, false));

        // A booking is judged on the day of the session: tested 89 days ago, the patient is not overdue today, but is a week on.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<DialysisPatientProfile>().IgnoreQueryFilters()
                .Where(p => p.PatientId == patient.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.SeroTestedOn, today.AddDays(-89)), Ct);
        }

        (await RefusalAsync(nurse, HttpMethod.Post, "/api/v1/dialysis/sessions",
            new ScheduleDialysisRequest(patient.Id, today.AddDays(7), DialysisShift.Morning, machine, null, null)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.rescreening_overdue"));
        await nurse.PostAsync<Created>("/api/v1/dialysis/sessions", new ScheduleDialysisRequest(patient.Id, today, DialysisShift.Afternoon, machine, null, null));
    }

    [Fact]
    public async Task A_patient_awaiting_serology_goes_on_sero_negative_only_on_three_non_reactive_screens_and_a_second_persons_approval()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var second = await server.SignInAsync(HospitalServer.Users.SecondDoctor);
        var patient = await RegisterPatientAsync();
        await doctor.PutAsync<JsonElement>($"/api/v1/dialysis/patients/{patient.Id}", DialysisInfectionStatusTests.Profile(null));
        var profile = await doctor.GetAsync<DialysisProfileDto>($"/api/v1/dialysis/patients/{patient.Id}");
        profile.SeroStatus.ShouldBe(SeroStatus.AwaitingSerology);
        var change = DialysisInfectionStatusTests.Change(patient.Id);
        Task<(HttpStatusCode Status, string? Code)> NegativeOn(Guid result) =>
            RefusalAsync(doctor, HttpMethod.Post, change, new ChangeInfectionStatusRequest(SeroStatus.Negative, result, "Screens non-reactive", profile.Version));

        // One screen alone is not enough, even non-reactive: the other two are missing.
        var hcv = await DialysisInfectionStatusTests.ResultAsync(server, patient.Id, "LAB-HCV", "Non-reactive", verify: true);
        (await NegativeOn(hcv)).ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.screens_missing"));
        var hiv = await DialysisInfectionStatusTests.ResultAsync(server, patient.Id, "LAB-HIV", "Non-reactive", verify: true);
        (await NegativeOn(hiv)).ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.screens_missing"));

        // A reactive HBsAg does not support sero-negative, whether it is the result chosen or the latest of its screen.
        var reactive = await DialysisInfectionStatusTests.ResultAsync(server, patient.Id, "LAB-HBSAG", "Reactive", verify: true);
        (await NegativeOn(reactive)).ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.lab_result_value"));
        (await NegativeOn(hcv)).ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.lab_result_value"));

        // A non-reactive HBsAg newer than the reactive one: all three screens read non-reactive. A second person must approve.
        var hbsag = await DialysisInfectionStatusTests.ResultAsync(server, patient.Id, "LAB-HBSAG", "Non-reactive", verify: true);
        using var response = await doctor.SendRawAsync(HttpMethod.Post, change,
            new ChangeInfectionStatusRequest(SeroStatus.Negative, hbsag, "All three screens non-reactive", profile.Version));
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        var asked = await ApiClient.ReadAsync<ApprovalRequestDto>(response, HttpMethod.Post, change);
        asked.Details.Single(d => d.Label == "Lab result").Value.ShouldContain("Hepatitis C");
        profile = await doctor.GetAsync<DialysisProfileDto>($"/api/v1/dialysis/patients/{patient.Id}");
        (profile.SeroStatus, profile.InfectionStatusPendingApprovalId).ShouldBe((SeroStatus.AwaitingSerology, asked.Id), "the patient stays awaiting serology meanwhile");

        (await RefusalAsync(doctor, HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
            .ShouldBe((HttpStatusCode.Forbidden, "approval.self"));
        await MakerChecker.ApproveAsync(second, asked);
        profile = await doctor.GetAsync<DialysisProfileDto>($"/api/v1/dialysis/patients/{patient.Id}");
        (profile.SeroStatus, profile.SeroLabResultId, profile.InfectionStatusPendingApprovalId).ShouldBe((SeroStatus.Negative, hbsag, null));
        profile.SeroTestedOn.ShouldNotBeNull();
    }

    private static DateOnly FarDay() => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(400 + Random.Shared.Next(1500));

    /// <summary>A day within the coming weeks, for a sero-negative patient tested today: a booking is judged on its own day.</summary>
    private DateOnly NearDay() => server.Services.GetRequiredService<TimeProvider>().Today().AddDays(1 + Random.Shared.Next(20));

    private static StartDialysisRequest Start(Guid machineId) =>
        new(machineId, null, new RegisterDialyzerRequest("FX80-" + Letters(8).ToUpperInvariant(), "Fresenius", "FX80", 1.8m), 2000, 500);

    /// <summary>A machine of its own, dedicated to <paramref name="dedication"/>, so that no other test's session holds it.</summary>
    private async Task<Guid> MachineAsync(SeroStatus dedication)
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        return (await admin.PostAsync<Created>("/api/v1/dialysis/machines", new SaveDialysisMachineRequest(
            "SR-" + Letters(8).ToUpperInvariant(), "Fresenius 4008S", null, null, "Test bay", dedication, DialysisMachineStatus.Available, true, null))).Id;
    }

    /// <summary>The newest audit entry of the overridden re-screening on the patient: its summary and severity.</summary>
    private async Task<(string Summary, AuditSeverity Severity)> AuditAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var entry = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.PatientId == patientId && e.Action == "dialysis.rescreening_overridden")
            .OrderByDescending(e => e.OccurredAt)
            .Select(e => new { e.Summary, e.Severity })
            .FirstAsync(Ct);
        return (entry.Summary ?? string.Empty, entry.Severity);
    }

    private static async Task<(HttpStatusCode Status, string? Code)> RefusalAsync(ApiClient api, HttpMethod method, string path, object body)
    {
        using var response = await api.SendRawAsync(method, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        using var problem = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
        return (response.StatusCode, problem.RootElement.ValueKind == JsonValueKind.Object && problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null);
    }

    private async Task<PatientCreated> RegisterPatientAsync()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        return await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Anand"), MiddleName: null, LastName: "Serology" + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1965, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private sealed record Created(Guid Id);
}
