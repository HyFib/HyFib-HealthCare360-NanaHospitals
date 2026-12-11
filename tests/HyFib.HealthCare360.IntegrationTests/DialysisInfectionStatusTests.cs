using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Dialysis;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A dialysis patient's infection status decides their machine and isolation (maker-checker, slice 15), over the real
/// API: it changes only on a verified lab result of the patient for the infection concerned; a sero-negative patient found
/// HBsAg reactive is isolated at once; taking a patient off a positive status waits for a second person (202), the status
/// in force standing meanwhile, and the one who asked never approves it. The profile form cannot change it, and a new patient
/// has none until a verified result puts one on record (awaiting serology).
/// </summary>
public sealed class DialysisInfectionStatusTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Found_positive_isolates_at_once_and_back_to_negative_waits_for_a_second_person_on_the_lab_result()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var second = await server.SignInAsync(HospitalServer.Users.SecondDoctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var profile = await EnrolAsync(doctor, patient.Id);
        profile.SeroStatus.ShouldBe(SeroStatus.AwaitingSerology, "enrolling takes no status: there is no default");
        profile = await PutOnStatusAsync(server, doctor, patient.Id, SeroStatus.Negative);

        // Not on any result: refused. On an unverified result, or one that tests for something else: refused.
        (await RefusalAsync(doctor, Change(patient.Id), new ChangeInfectionStatusRequest(SeroStatus.HBsAg, Guid.CreateVersion7(), "Screening positive", profile.Version)))
            .ShouldBe((HttpStatusCode.BadRequest, "validation"));
        var unverified = await ResultAsync(patient.Id, "LAB-HBSAG", "Reactive", verify: false);
        (await RefusalAsync(doctor, Change(patient.Id), new ChangeInfectionStatusRequest(SeroStatus.HBsAg, unverified, "Screening positive", profile.Version)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.lab_result_unverified"));
        var glucose = await ResultAsync(patient.Id, "LAB-FBS", "96", verify: true);
        (await RefusalAsync(doctor, Change(patient.Id), new ChangeInfectionStatusRequest(SeroStatus.HBsAg, glucose, "Screening positive", profile.Version)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.lab_result_mismatch"));

        // HBsAg reactive, verified: the patient is isolated at once (the stricter direction).
        var reactive = await ResultAsync(patient.Id, "LAB-HBSAG", "Reactive", verify: true);
        using (var isolated = await doctor.SendRawAsync(HttpMethod.Post, Change(patient.Id), new ChangeInfectionStatusRequest(SeroStatus.HBsAg, reactive, "Routine 3-monthly screening reactive", profile.Version)))
        {
            isolated.StatusCode.ShouldBe(HttpStatusCode.NoContent, await isolated.Content.ReadAsStringAsync(Ct));
        }

        profile = await ProfileAsync(doctor, patient.Id);
        (profile.SeroStatus, profile.SeroLabResultId, profile.SeroChangeRequestedByName).ShouldBe((SeroStatus.HBsAg, reactive, null));

        // The profile form does not change it: it carries no status.
        await doctor.PutAsync<JsonElement>($"/api/v1/dialysis/patients/{patient.Id}", Profile(profile.Version) with { DryWeightKg = 59m });
        profile = await ProfileAsync(doctor, patient.Id);
        (profile.SeroStatus, profile.DryWeightKg).ShouldBe((SeroStatus.HBsAg, 59m));

        // Back to sero-negative on a non-reactive HBsAg: asked for (202), the patient stays on the HBsAg machine meanwhile.
        var cleared = await ResultAsync(patient.Id, "LAB-HBSAG", "Non-reactive", verify: true);
        using var response = await doctor.SendRawAsync(HttpMethod.Post, Change(patient.Id),
            new ChangeInfectionStatusRequest(SeroStatus.Negative, cleared, "Repeat HBsAg non-reactive; first result a false positive", profile.Version));
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        var asked = await ApiClient.ReadAsync<ApprovalRequestDto>(response, HttpMethod.Post, Change(patient.Id));
        asked.Kind.ShouldBe("dialysis.infection_status");
        asked.Details.Single(d => d.Label == "Lab result").Value.ShouldStartWith("Hepatitis B surface antigen (HBsAg): Non-reactive");
        profile = await ProfileAsync(doctor, patient.Id);
        (profile.SeroStatus, profile.InfectionStatusPendingApprovalId).ShouldBe((SeroStatus.HBsAg, asked.Id));

        // The doctor who asked does not approve it; a second doctor does.
        (await RefusalAsync(doctor, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
            .ShouldBe((HttpStatusCode.Forbidden, "approval.self"));
        var approved = await MakerChecker.ApproveAsync(second, asked);
        profile = await ProfileAsync(doctor, patient.Id);
        profile.ShouldSatisfyAllConditions(
            p => p.SeroStatus.ShouldBe(SeroStatus.Negative),
            p => p.SeroLabResultId.ShouldBe(cleared),
            p => p.SeroChangedByName.ShouldBe(approved.DecidedByName),
            p => p.SeroChangeRequestedByName.ShouldBe(asked.RequestedByName),
            p => p.InfectionStatusPendingApprovalId.ShouldBeNull());
    }

    [Fact]
    public async Task A_screen_is_as_old_as_its_sample_so_an_old_stored_specimen_verified_today_does_not_count()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var profile = await EnrolAsync(doctor, patient.Id);
        var today = server.Services.GetRequiredService<TimeProvider>().Today();

        // An HBsAg result verified today, on a sample drawn 100 days ago and kept in the store.
        var stale = await ResultAsync(patient.Id, "LAB-HBSAG", "Reactive", verify: true);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var sampleId = await db.Set<LabResult>().IgnoreQueryFilters().Where(r => r.Id == stale).Select(r => r.SampleId).SingleAsync(Ct);
            (await db.Set<LabSample>().IgnoreQueryFilters().Where(x => x.Id == sampleId)
                .ExecuteUpdateAsync(x => x.SetProperty(t => t.CollectedAt, DateTimeOffset.UtcNow.AddDays(-100)), Ct)).ShouldBe(1);
        }

        // It is not offered and does not move the status; a fresh sample's result is offered with the day it was taken.
        (await doctor.GetAsync<List<InfectionResultDto>>($"/api/v1/dialysis/patients/{patient.Id}/infection-results")).ShouldNotContain(r => r.Id == stale);
        (await RefusalAsync(doctor, Change(patient.Id), new ChangeInfectionStatusRequest(SeroStatus.HBsAg, stale, "Screening positive", profile.Version)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "dialysis.lab_result_old"));
        var fresh = await ResultAsync(patient.Id, "LAB-HBSAG", "Reactive", verify: true);
        var offered = (await doctor.GetAsync<List<InfectionResultDto>>($"/api/v1/dialysis/patients/{patient.Id}/infection-results")).Single(r => r.Id == fresh);
        (offered.TestedOn, offered.SampleCollected).ShouldBe((today, true));
    }

    /// <summary>
    /// EHR-07: taking a patient off a positive status, asked for before the patient's record was restricted (VIP), is approved
    /// only by one who may open the record. One who may not is refused, and the patient stays on the HBsAg machine; once
    /// they break the glass, their approval makes the change.
    /// </summary>
    [Fact]
    public async Task On_a_restricted_record_a_patient_is_taken_off_a_positive_status_only_by_one_who_may_open_the_record()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        await EnrolAsync(doctor, patient.Id);
        var profile = await PutOnStatusAsync(server, doctor, patient.Id, SeroStatus.HBsAg);
        var cleared = await ResultAsync(patient.Id, "LAB-HBSAG", "Non-reactive", verify: true);
        var asked = await DischargeStays.AcceptedAsync(doctor, HttpMethod.Post, Change(patient.Id),
            new ChangeInfectionStatusRequest(SeroStatus.Negative, cleared, "Repeat HBsAg non-reactive; first result a false positive", profile.Version));
        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        var approver = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "dialysis infection status", SpecialtyCarePermissions.DialysisInfectionStatusApprove);

        await RestrictedRecordActors.ApprovedOnceTheGlassIsBrokenAsync(server, approver, asked, patient.Id);
        await RestrictedRecords.MakeVipAsync(server, patient.Id, vip: false);
        (await ProfileAsync(doctor, patient.Id)).SeroStatus.ShouldBe(SeroStatus.Negative);
    }

    internal static string Change(Guid patientId) => $"/api/v1/dialysis/patients/{patientId}/infection-status";

    internal static SaveDialysisProfileRequest Profile(uint? version) => new(
        DryWeightKg: 58m, VascularAccess: VascularAccessType.AVF, AccessSite: "Left brachiocephalic", AccessCreatedOn: null,
        ScheduleDays: [Weekday.Tuesday, Weekday.Friday], Shift: DialysisShift.Afternoon, SessionMinutes: 240,
        ReusePolicy: DialyzerReusePolicy.SingleUse, MaxDialyzerUses: 1, NephrologistId: null,
        PrimaryDiagnosis: "CKD stage 5", AnticoagulationNotes: null, IsActive: true, Version: version);

    private static async Task<DialysisProfileDto> EnrolAsync(ApiClient doctor, Guid patientId)
    {
        await doctor.PutAsync<JsonElement>($"/api/v1/dialysis/patients/{patientId}", Profile(null));
        return await ProfileAsync(doctor, patientId);
    }

    /// <summary>
    /// The patient put on <paramref name="status"/> as the unit does: HBsAg-positive on a reactive HBsAg result (made at once);
    /// sero-negative on verified, non-reactive results of all three screens (HBsAg, anti-HCV, HIV), which a second doctor
    /// approves. The profile as it is then.
    /// </summary>
    internal static async Task<DialysisProfileDto> PutOnStatusAsync(HospitalServer server, ApiClient doctor, Guid patientId, SeroStatus status)
    {
        var profile = await ProfileAsync(doctor, patientId);
        var results = status == SeroStatus.Negative
            ? await NonReactiveScreensAsync(server, patientId)
            : [await ResultAsync(server, patientId, "LAB-HBSAG", "Reactive", verify: true)];
        using var response = await doctor.SendRawAsync(HttpMethod.Post, Change(patientId),
            new ChangeInfectionStatusRequest(status, results[0], "Confirmed on the verified results", profile.Version));
        if (status == SeroStatus.Negative)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
            var asked = await ApiClient.ReadAsync<ApprovalRequestDto>(response, HttpMethod.Post, Change(patientId));
            await MakerChecker.ApproveAsync(await server.SignInAsync(HospitalServer.Users.SecondDoctor), asked);
        }
        else
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        }

        return await ProfileAsync(doctor, patientId);
    }

    /// <summary>
    /// A sero-negative patient's re-screening, recorded on fresh, verified, non-reactive results of the three screens: made at
    /// once, with no second person (the status does not change). The profile as it is then.
    /// </summary>
    internal static async Task<DialysisProfileDto> RescreenAsync(HospitalServer server, ApiClient doctor, Guid patientId)
    {
        var profile = await ProfileAsync(doctor, patientId);
        var results = await NonReactiveScreensAsync(server, patientId);
        using var response = await doctor.SendRawAsync(HttpMethod.Post, Change(patientId),
            new ChangeInfectionStatusRequest(SeroStatus.Negative, results[0], "Quarterly re-screening, all non-reactive", profile.Version));
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        return await ProfileAsync(doctor, patientId);
    }

    /// <summary>Verified, non-reactive results of the HBsAg, anti-HCV and HIV screens of the patient (the HIV test with the patient's consent).</summary>
    internal static async Task<List<Guid>> NonReactiveScreensAsync(HospitalServer server, Guid patientId) =>
    [
        await ResultAsync(server, patientId, "LAB-HBSAG", "Non-reactive", verify: true),
        await ResultAsync(server, patientId, "LAB-HCV", "Non-reactive", verify: true),
        await ResultAsync(server, patientId, "LAB-HIV", "Non-reactive", verify: true),
    ];

    internal static Task<DialysisProfileDto> ProfileAsync(ApiClient api, Guid patientId) => api.GetAsync<DialysisProfileDto>($"/api/v1/dialysis/patients/{patientId}");

    /// <summary>A result of <paramref name="testCode"/> for the patient, entered by the technician and, when asked, verified by the pathologist.</summary>
    private Task<Guid> ResultAsync(Guid patientId, string testCode, string value, bool verify) => ResultAsync(server, patientId, testCode, value, verify);

    internal static async Task<Guid> ResultAsync(HospitalServer server, Guid patientId, string testCode, string value, bool verify)
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, testCode, patientId, consented: testCode == "LAB-HIV");
        var line = (await LabVerificationTests.EnterAsync(lab, tube, new Dictionary<string, string> { [testCode] = value })).ShouldHaveSingleItem();
        if (verify)
        {
            var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
            (await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify", new VerifyResultsRequest([line.AsSeen()], null, null, Release: false)))
                .Verified.ShouldBe(1);
        }

        return line.ResultId;
    }

    private static async Task<(HttpStatusCode Status, string? Code)> RefusalAsync(ApiClient api, string path, object body, HttpMethod? method = null)
    {
        using var response = await api.SendRawAsync(method ?? HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        using var problem = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
        return (response.StatusCode, problem.RootElement.ValueKind == JsonValueKind.Object && problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null);
    }
}
