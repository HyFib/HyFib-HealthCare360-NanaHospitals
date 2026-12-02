using System.Net;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Imaging;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Radiology;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// DX-4 (review of 2 December 2026): a cancelled imaging or cardiology study's draft report, sent on from a screen opened
/// before the clinician cancelled the order, was signed, released to the record and the portal, and sent to the patient.
/// Now nothing more is done with it.
/// </summary>
public sealed class CancelledStudyReportTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_cancelled_imaging_studys_draft_report_is_never_submitted_signed_or_released()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var patient = await RegisterAsync(admin, vip: false);
        var studyId = await AddStudyAsync(admin, patient, ImagingStudyStatus.Acquired);
        var report = $"/api/v1/radiology/studies/{studyId}/report";
        var draft = await admin.PutAsync<RadiologyReportDto>(report, new SaveRadiologyReportRequest(
            null, "PA view", "Cough", null, "Both lung fields are clear.", "No active lung lesion.", false, null, null));

        // The clinician cancels the order while the draft is open on the radiologist's screen.
        await admin.PostAsync<ImagingStudyDetail>($"/api/v1/radiology/studies/{studyId}/cancel", new CancelStudyRequest("Ordered for the wrong patient"));

        (await RefusalAsync(admin, $"{report}/submit", new SubmitReportRequest(draft.Version))).ShouldBe("imaging.cancelled");
        (await RefusalAsync(admin, $"{report}/verify", new SignReportRequest(null, draft.Version))).ShouldBe("imaging.cancelled");
        (await RefusalAsync(admin, $"{report}/release", null)).ShouldBe("imaging.cancelled");
        (await admin.GetAsync<RadiologyReportDto>(report)).Status.ShouldBe(DiagnosticReportStatus.Draft);
        (await admin.GetAsync<ImagingStudyDetail>($"/api/v1/radiology/studies/{studyId}")).Status.ShouldBe(ImagingStudyStatus.Cancelled);
    }

    [Fact]
    public async Task A_cancelled_cardiology_studys_draft_report_is_never_submitted_signed_or_released()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var patient = await RegisterAsync(admin, vip: false);
        var studyId = await AddEcgAsync(admin, patient);
        var report = $"/api/v1/cardiology/studies/{studyId}/report";
        var draft = (await admin.PutAsync<CardiologyStudyDetail>(report, new SaveCardiologyReportRequest(
            null, null, null, null, null, "Normal ECG.", null, false, null, null))).Report.ShouldNotBeNull();

        await admin.PostAsync<CardiologyStudyDetail>($"/api/v1/cardiology/studies/{studyId}/cancel", new CancelCardiologyRequest("Ordered twice"));

        (await RefusalAsync(admin, $"{report}/submit", new SubmitCardiologyReportRequest(draft.Version))).ShouldBe("cardiology.cancelled");
        (await RefusalAsync(admin, $"{report}/verify", new SignCardiologyReportRequest(null, draft.Version))).ShouldBe("cardiology.cancelled");
        (await RefusalAsync(admin, $"{report}/release", null)).ShouldBe("cardiology.cancelled");
        var study = await admin.GetAsync<CardiologyStudyDetail>($"/api/v1/cardiology/studies/{studyId}");
        (study.Status, study.Report.ShouldNotBeNull().Status).ShouldBe((CardiologyStudyStatus.Cancelled, DiagnosticReportStatus.Draft));
    }

    /// <summary>An X-ray chest of the patient at the admin's facility, in <paramref name="status"/>, as the radiology screens would have left it.</summary>
    private async Task<Guid> AddStudyAsync(ApiClient admin, Guid patientId, ImagingStudyStatus status)
    {
        var facilityId = await FacilityAsync(admin);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var now = DateTimeOffset.UtcNow;
        var study = new ImagingStudy
        {
            FacilityId = facilityId,
            PatientId = patientId,
            AccessionNumber = "NHRDG" + Digits(7),
            ServiceCode = "RAD-XR-CHEST",
            StudyName = "X-ray chest PA",
            Modality = Modality.XR,
            BodyPart = "Chest",
            Priority = OrderPriority.Routine,
            OrderedAt = now.AddHours(-1),
            Status = status,
            StartedAt = status == ImagingStudyStatus.Acquired ? now.AddMinutes(-30) : null,
            AcquiredAt = status == ImagingStudyStatus.Acquired ? now.AddMinutes(-25) : null,
            ArrivedAt = status == ImagingStudyStatus.Acquired ? now.AddMinutes(-35) : null,
            StudyInstanceUid = DicomConventions.NewUid(),
        };
        db.Add(study);
        await db.SaveChangesAsync(Ct);
        return study.Id;
    }

    /// <summary>A 12-lead ECG of the patient at the admin's facility, its tracing taken.</summary>
    private async Task<Guid> AddEcgAsync(ApiClient admin, Guid patientId)
    {
        var facilityId = await FacilityAsync(admin);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var now = DateTimeOffset.UtcNow;
        var study = new CardiologyStudy
        {
            FacilityId = facilityId,
            PatientId = patientId,
            AccessionNumber = "NHCDG" + Digits(7),
            ServiceCode = "CARD-ECG",
            StudyName = "ECG (12-lead)",
            StudyType = CardiologyStudyType.Ecg,
            Priority = OrderPriority.Routine,
            OrderedAt = now.AddHours(-1),
            Status = CardiologyStudyStatus.Acquired,
            StartedAt = now.AddMinutes(-30),
            AcquiredAt = now.AddMinutes(-25),
        };
        db.Add(study);
        await db.SaveChangesAsync(Ct);
        return study.Id;
    }

    private static async Task<Guid> FacilityAsync(ApiClient admin) =>
        (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId ?? throw new InvalidOperationException("The administrator has no facility.");

    /// <summary>The code of a refusal as against the rules (422).</summary>
    private static async Task<string?> RefusalAsync(ApiClient client, string path, object? body)
    {
        using var response = await client.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))?["code"]?.GetValue<string>();
    }

    private static async Task<Guid> RegisterAsync(ApiClient admin, bool vip) =>
        (await TestPatients.RegisterAsync(admin, new RegisterPatientRequest(
            Title: null, FirstName: TestPatients.FirstName("Gopal"), MiddleName: null, LastName: "Imaging" + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1962, 1, 1).AddDays(Random.Shared.Next(7300)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: vip, Notes: null,
            ConfirmedNotDuplicate: true, NotDuplicateReason: TestPatients.NotDuplicateReason))).Id;

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));
}
