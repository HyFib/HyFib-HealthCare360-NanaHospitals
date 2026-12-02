using System.Globalization;
using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Rpm;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Telehealth;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The remote monitoring worklist, the alert queue and the video consultation list show a patient whose chart the user may
/// not open as the doctor's worklist does (EHR-07, review IV-5): a restricted (VIP) patient as "Restricted patient", and a
/// patient in a sensitive category the doctor does not hold by name; either way an alert carries no reading. Who may open
/// the chart (the hospital administrator, or the doctor after break-the-glass) sees it all; and the front desk cancelling
/// a restricted patient's video consultation is not shown its details. The in-app notices of a restricted patient's alerts
/// name them by UHID only, with no reading, and enrolling them again is refused without their name. A doctor who may not
/// open the chart starts no video consultation, and one whose break-the-glass ran out mid-call ends it without its details.
/// </summary>
public sealed class VirtualCareWorkListPrivacyTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_monitoring_lists_and_the_video_consultations_follow_the_charts_rule()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var vip = await RegisterAsync(frontOffice, vip: true);
        var confidential = await RegisterAsync(frontOffice, vip: false);
        await PutInCategoryAsync(confidential.Id, SensitiveCategory.Mtp);
        var vipEnrollment = await EnrolAsync(doctor, vip.Id);
        var confidentialEnrollment = await EnrolAsync(doctor, confidential.Id);
        foreach (var enrollment in new[] { vipEnrollment, confidentialEnrollment })
        {
            (await nurse.PostAsync<IngestResult>($"/api/v1/rpm/enrollments/{enrollment}/readings", new RecordReadingsRequest(
                [new ManualReading(RpmReadingType.SystolicBp, 196, "mmHg", DateTimeOffset.UtcNow.AddMinutes(-5), TextValue: null)]))).AlertsRaised.ShouldBe(1);
        }

        // The in-app notices every alert handler reads: the restricted patient by UHID only, with no reading; the
        // confidential one as before (only the lists follow the chart's rule for a sensitive category).
        var vipNotices = await NoticesAsync(vipEnrollment);
        vipNotices.ShouldNotBeEmpty();
        vipNotices.ShouldAllBe(n => n.Title.StartsWith("Critical alert", StringComparison.Ordinal)
                                    && n.Title.EndsWith($"Restricted patient ({vip.Uhid})", StringComparison.Ordinal)
                                    && n.Body!.StartsWith("Restricted record", StringComparison.Ordinal) && !n.Body.Contains("196", StringComparison.Ordinal));
        vipNotices.ShouldAllBe(n => !n.Title.Contains(vip.FullName.Split(' ', StringSplitOptions.None)[0], StringComparison.Ordinal));
        (await NoticesAsync(confidentialEnrollment)).ShouldContain(n => n.Body!.Contains("196", StringComparison.Ordinal));

        // Enrolling the restricted patient again is refused without naming them.
        using (var again = await doctor.SendRawAsync(HttpMethod.Post, "/api/v1/rpm/enrollments", await EnrolmentAsync(doctor, vip.Id)))
        {
            again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var refusal = await again.Content.ReadAsStringAsync(Ct);
            refusal.ShouldContain("This patient is already enrolled in");
            refusal.ShouldNotContain(vip.FullName);
        }

        // The alert queue: the restricted patient is nobody, the confidential one keeps the name; neither alert has its reading.
        var vipAlert = (await doctor.GetAsync<PagedResult<RpmAlertDto>>($"/api/v1/rpm/alerts?enrollmentId={vipEnrollment}")).Items.ShouldHaveSingleItem();
        (vipAlert.PatientName, vipAlert.Uhid, vipAlert.Message, vipAlert.Value, vipAlert.ReadingType).ShouldBe(
            ("Restricted patient", vip.Uhid, "Restricted record", (decimal?)null, (RpmReadingType?)null));
        vipAlert.Severity.ShouldBe(RpmAlertSeverity.Critical, "what needs attention stays");
        var confidentialAlert = (await doctor.GetAsync<PagedResult<RpmAlertDto>>($"/api/v1/rpm/alerts?enrollmentId={confidentialEnrollment}")).Items.ShouldHaveSingleItem();
        (confidentialAlert.PatientName, confidentialAlert.Message, confidentialAlert.Value).ShouldBe((confidential.FullName, "Confidential record", (decimal?)null));

        // The monitoring worklist.
        (await doctor.GetAsync<PagedResult<RpmEnrollmentListItem>>($"/api/v1/rpm/enrollments?search={vip.Uhid}")).Items.Single(e => e.Id == vipEnrollment)
            .ShouldSatisfyAllConditions(e => e.PatientName.ShouldBe("Restricted patient"), e => e.Uhid.ShouldBe(vip.Uhid), e => e.CriticalAlerts.ShouldBe(1));
        (await doctor.GetAsync<PagedResult<RpmEnrollmentListItem>>($"/api/v1/rpm/enrollments?search={confidential.Uhid}")).Items.Single(e => e.Id == confidentialEnrollment)
            .PatientName.ShouldBe(confidential.FullName);

        // The video consultations of the day: the restricted patient is nobody to the doctor, and themself to the administrator.
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var session = await frontOffice.PostAsync<TelehealthLinkIssued>("/api/v1/telehealth/sessions", new CreateTelehealthSessionRequest(
            AppointmentId: null, vip.Id, practitionerId, DateTimeOffset.UtcNow.AddMinutes(30), DurationMinutes: 15, SendLink: false));
        var days = $"date={server.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&to={server.Today.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        (await doctor.GetAsync<List<TelehealthSessionListItem>>($"/api/v1/telehealth/sessions?mine=true&{days}")).Single(s => s.Id == session.SessionId)
            .PatientName.ShouldBe("Restricted patient");
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        (await admin.GetAsync<List<TelehealthSessionListItem>>($"/api/v1/telehealth/sessions?practitionerId={practitionerId}&{days}")).Single(s => s.Id == session.SessionId)
            .PatientName.ShouldBe(vip.FullName);

        // The front desk calls it off from the list: done, and nothing of it shown.
        using (var cancelled = await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/telehealth/sessions/{session.SessionId}/cancel",
                   new CancelTelehealthSessionRequest("The patient asked to come in person")))
        {
            cancelled.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await admin.GetAsync<TelehealthSessionDetail>($"/api/v1/telehealth/sessions/{session.SessionId}")).Status.ShouldBe(TelehealthStatus.Cancelled);

        // Break-the-glass opens the restricted record: the doctor then sees the patient and the reading.
        await doctor.PostAsync<JsonElement>($"/api/v1/patients/{vip.Id}/break-glass", new BreakGlassRequest("Called about a reading of 196; need to review her monitoring"));
        var opened = (await doctor.GetAsync<PagedResult<RpmAlertDto>>($"/api/v1/rpm/alerts?enrollmentId={vipEnrollment}")).Items.ShouldHaveSingleItem();
        (opened.PatientName, opened.Value).ShouldBe((vip.FullName, (decimal?)196));
    }

    [Fact]
    public async Task A_doctor_who_may_not_open_the_chart_starts_nothing_and_an_end_after_break_the_glass_ran_out_shows_nothing()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var vip = await RegisterAsync(frontOffice, vip: true);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var session = await frontOffice.PostAsync<TelehealthLinkIssued>("/api/v1/telehealth/sessions", new CreateTelehealthSessionRequest(
            AppointmentId: null, vip.Id, practitionerId, DateTimeOffset.UtcNow.AddMinutes(5), DurationMinutes: 15, SendLink: false));
        var path = $"/api/v1/telehealth/sessions/{session.SessionId}";

        // The doctor may not open the record, so could neither join the call nor write its notes: nothing is started.
        using (var refused = await doctor.SendRawAsync(HttpMethod.Post, $"{path}/start", null))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain(PatientAccessGuard.RestrictedMessage, Case.Sensitive, "the refusal names no category");
        }

        var untouched = await admin.GetAsync<TelehealthSessionDetail>(path);
        (untouched.Status, untouched.VisitId).ShouldBe((TelehealthStatus.Scheduled, (Guid?)null));

        // After break-the-glass the doctor records the patient's consent and starts the call.
        await doctor.PostAsync<JsonElement>($"/api/v1/patients/{vip.Id}/break-glass", new BreakGlassRequest("Video review she asked for; her own doctor is away"));
        await doctor.PostAsync<TelehealthSessionDetail>($"{path}/telehealth-consent", new TelehealthConsentRequest("Told this is a video consultation; she agreed."));
        (await doctor.PostAsync<TelehealthSessionDetail>($"{path}/start")).Status.ShouldBe(TelehealthStatus.InProgress);

        // Break-the-glass runs out during the call: ending it is done, and answered without the details.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<BreakGlassAccess>().Where(b => b.PatientId == vip.Id)
                .ExecuteUpdateAsync(b => b.SetProperty(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct);
        }

        using (var ended = await doctor.SendRawAsync(HttpMethod.Post, $"{path}/end", new EndTelehealthSessionRequest(null)))
        {
            ended.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await admin.GetAsync<TelehealthSessionDetail>(path)).Status.ShouldBe(TelehealthStatus.Completed);
    }

    /// <summary>The in-app notices about the enrolment's alerts, as the alert handlers got them.</summary>
    private async Task<List<UserNotification>> NoticesAsync(Guid enrollmentId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var link = $"/rpm/enrollments/{enrollmentId}";
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserNotification>().AsNoTracking()
            .Where(n => n.Link != null && n.Link.StartsWith(link)).ToListAsync(Ct);
    }

    private sealed record Registered(Guid Id, string Uhid, string FullName);

    private async Task<Registered> RegisterAsync(ApiClient frontOffice, bool vip)
    {
        var created = await TestPatients.RegisterAsync(frontOffice, AbdmExportTests.Registration(AbdmExportTests.NewAbha(), null) with { IsVip = vip });
        await using var scope = server.Services.CreateAsyncScope();
        var name = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>().AsNoTracking()
            .Where(p => p.Id == created.Id).Select(p => p.FullName).SingleAsync(Ct);
        return new Registered(created.Id, created.Uhid, name);
    }

    private async Task PutInCategoryAsync(Guid patientId, SensitiveCategory category)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var patient = await db.Set<Patient>().SingleAsync(p => p.Id == patientId, Ct);
        patient.SensitiveCategories |= category;
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>The doctor enrols the patient in hypertension monitoring, with themself as the care team.</summary>
    private static async Task<Guid> EnrolAsync(ApiClient doctor, Guid patient) =>
        (await doctor.PostAsync<ScopedRecordSharingTests.Created>("/api/v1/rpm/enrollments", await EnrolmentAsync(doctor, patient))).Id;

    private static async Task<EnrollPatientRequest> EnrolmentAsync(ApiClient doctor, Guid patient)
    {
        var practitioner = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var program = (await doctor.GetAsync<List<RpmProgramDto>>("/api/v1/rpm/programs")).Single(p => p.Code == "HTN");
        return new EnrollPatientRequest(patient, program.Id, [practitioner], practitioner, StartDate: null, Goals: null, Notes: null);
    }
}
