using System.Net;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Imaging;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Radiology;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Imaging and cardiology study and report changes (review of 2 December 2026, B3.2): they answer with the report or the
/// study as their pages show them, so they are made only by a user who may open the patient's record, as the pages open. A
/// restricted (VIP) record's report was written and returned to anyone in the department.
/// </summary>
public sealed class DiagnosticReportGuardTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_restricted_records_studies_and_reports_are_changed_only_by_those_who_may_open_the_record()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var radiographer = await server.SignInAsync(HospitalServer.Users.Radiographer);
        var cardiologyTechnician = await server.SignInAsync(HospitalServer.Users.CardiologyTechnician);
        var radiologistName = "it-radiologist-" + Letters(6);
        await server.CreateStaffAccountAsync(radiologistName, SystemRoles.Radiologist);
        var (radiologist, _) = await server.SignInNewSessionAsync(radiologistName);
        var vip = await RegisterAsync(admin, vip: true);

        // The radiographer may not open the VIP's study, so does not move it on either, and is not shown it in the answer.
        var ordered = await AddStudyAsync(admin, vip, ImagingStudyStatus.Ordered);
        (await StatusAsync(radiographer, HttpMethod.Post, $"/api/v1/radiology/studies/{ordered}/arrive", null)).ShouldBe(HttpStatusCode.Forbidden);
        (await StatusAsync(radiographer, HttpMethod.Post, $"/api/v1/radiology/studies/{ordered}/cancel", new CancelStudyRequest("Patient left"))).ShouldBe(HttpStatusCode.Forbidden);
        (await admin.GetAsync<ImagingStudyDetail>($"/api/v1/radiology/studies/{ordered}")).Status.ShouldBe(ImagingStudyStatus.Ordered, "refused, nothing changed");

        // Nor does the radiologist write the report: the answer is the report itself.
        var acquired = await AddStudyAsync(admin, vip, ImagingStudyStatus.Acquired);
        var report = new SaveRadiologyReportRequest(null, "PA view", "Fever", null, "Right lower lobe consolidation.", "Pneumonia.", false, null, null);
        (await StatusAsync(radiologist, HttpMethod.Put, $"/api/v1/radiology/studies/{acquired}/report", report)).ShouldBe(HttpStatusCode.Forbidden);
        using (var opened = await radiologist.SendRawAsync(HttpMethod.Get, $"/api/v1/radiology/studies/{acquired}/report"))
        {
            opened.StatusCode.ShouldBe(HttpStatusCode.Forbidden, "the report's page is closed to them too");
        }

        // Whoever may open restricted records writes it, as before.
        var written = await admin.PutAsync<RadiologyReportDto>($"/api/v1/radiology/studies/{acquired}/report", report);
        written.Impression.ShouldBe("Pneumonia.");
        (await StatusAsync(radiologist, HttpMethod.Post, $"/api/v1/radiology/studies/{acquired}/report/submit", new SubmitReportRequest(written.Version)))
            .ShouldBe(HttpStatusCode.Forbidden);

        // The cardiology technician's changes answer with the study and its report: refused as well.
        var ecg = await AddEcgAsync(admin, vip);
        (await StatusAsync(cardiologyTechnician, HttpMethod.Put, $"/api/v1/cardiology/studies/{ecg}/report",
            new SaveCardiologyReportRequest(null, null, null, null, null, "Sinus rhythm.", null, false, null, null))).ShouldBe(HttpStatusCode.Forbidden);
        (await StatusAsync(cardiologyTechnician, HttpMethod.Post, $"/api/v1/cardiology/studies/{ecg}/cancel", new CancelCardiologyRequest("Patient left")))
            .ShouldBe(HttpStatusCode.Forbidden);
        var ecgNow = await admin.GetAsync<CardiologyStudyDetail>($"/api/v1/cardiology/studies/{ecg}");
        (ecgNow.Status, ecgNow.Report).ShouldBe((CardiologyStudyStatus.Acquired, (CardiologyReportDto?)null));
    }

    [Fact]
    public async Task A_restricted_records_lab_results_are_entered_verified_and_reopened_only_by_those_who_may_open_the_record()
    {
        // The sheet was refused to the bench, yet entering, verifying and reopening its results was not, and each answered
        // with the result (diagnostics-03, review of 4 December 2026).
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var vip = await RegisterAsync(admin, vip: true);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS", vip);
        Guid resultId;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            resultId = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<LabResult>().IgnoreQueryFilters()
                .Where(r => r.SampleId == tube.Id).Select(r => r.Id).SingleAsync(Ct);
        }

        (await StatusAsync(lab, HttpMethod.Get, $"/api/v1/lab/samples/{tube.Id}/results", null)).ShouldBe(HttpStatusCode.Forbidden);
        var entry = new EnterResultsRequest([new ResultEntry(resultId, "92", null, null, null, null)]);
        (await StatusAsync(lab, HttpMethod.Post, "/api/v1/lab/results", entry)).ShouldBe(HttpStatusCode.Forbidden);

        // Whoever may open it enters the value; the pathologist who may not neither verifies nor reopens it.
        await admin.PostAsync<object>("/api/v1/lab/results", entry);
        var sheet = await admin.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results");
        var line = sheet.Lines.Single(r => r.ResultId == resultId);
        line.Value.ShouldBe("92");
        (await StatusAsync(pathologist, HttpMethod.Post, "/api/v1/lab/results/verify",
            new VerifyResultsRequest([new VerifiedResult(resultId, line.Version)], null, null, Release: false))).ShouldBe(HttpStatusCode.Forbidden);
        (await StatusAsync(pathologist, HttpMethod.Post, $"/api/v1/lab/results/{resultId}/reopen", new ReopenResultRequest("Haemolysed sample")))
            .ShouldBe(HttpStatusCode.Forbidden);
        (await admin.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results")).Lines.Single(r => r.ResultId == resultId).Version
            .ShouldBe(line.Version, "refused, nothing changed");
    }

    [Fact]
    public async Task Diagnostics_03_a_restricted_records_lab_results_are_entered_only_by_those_who_may_open_the_record()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var vip = await RegisterAsync(admin, vip: true);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS", vip);
        var sheetPath = $"/api/v1/lab/samples/{tube.Id}/results";
        var sheet = await admin.GetAsync<ResultSheet>(sheetPath);
        (await StatusAsync(lab, HttpMethod.Get, sheetPath, null)).ShouldBe(HttpStatusCode.Forbidden, "the technician may not open the VIP's sheet");

        var entry = new EnterResultsRequest([.. sheet.Lines.Select(l => new ResultEntry(l.ResultId, "95", null, null, null, null))]);
        (await StatusAsync(lab, HttpMethod.Post, "/api/v1/lab/results", entry)).ShouldBe(HttpStatusCode.Forbidden,
            "entering results answers with the sheet lines, so it is closed to them as the sheet is");
        (await admin.GetAsync<ResultSheet>(sheetPath)).Lines.ShouldAllBe(l => l.Status == LabResultStatus.Pending, "refused, nothing changed");
    }

    /// <summary>
    /// The AI engine's findings on a restricted record's study (review of 2 December 2026): they are the patient's clinical
    /// record, yet any radiologist read them and their review notes, with no access log, and reviewed one. They open and are
    /// reviewed only by those who may open the record, and every look is recorded as access to the record. The engine posts
    /// its finding for every study it reads, a restricted record's too, so a VIP's study keeps its triage: its account holds
    /// no restricted-read, which would open every chart to a machine.
    /// </summary>
    [Fact]
    public async Task A_restricted_records_ai_findings_open_and_are_reviewed_only_for_those_who_may_open_the_record()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var radiographer = await server.SignInAsync(HospitalServer.Users.Radiographer);
        var radiologistName = "it-radiologist-" + Letters(6);
        await server.CreateStaffAccountAsync(radiologistName, SystemRoles.Radiologist);
        var (radiologist, _) = await server.SignInNewSessionAsync(radiologistName);
        var vip = await RegisterAsync(admin, vip: true);
        var acquired = await AddStudyAsync(admin, vip, ImagingStudyStatus.Acquired);
        var submitted = new SubmitAiFindingRequest("ChestAI", "2.1", "Right lower lobe opacity, possible consolidation.", 0.91m, IsUrgent: false);

        // The engine's account (here the radiographer's, with the worklist permission and no restricted-read) posts the finding.
        var finding = await radiographer.PostAsync<AiFindingDto>($"/api/v1/radiology/studies/{acquired}/ai-findings", submitted);
        finding.Status.ShouldBe(AiFindingStatus.Preliminary);

        // The radiologist may not open the record: the findings are neither shown nor reviewed.
        (await StatusAsync(radiologist, HttpMethod.Get, $"/api/v1/radiology/studies/{acquired}/ai-findings", null)).ShouldBe(HttpStatusCode.Forbidden);
        (await StatusAsync(radiologist, HttpMethod.Post, $"/api/v1/radiology/ai-findings/{finding.Id}/review", new ReviewAiFindingRequest(true, "Agree.")))
            .ShouldBe(HttpStatusCode.Forbidden);
        (await StatusAsync(radiologist, HttpMethod.Post, $"/api/v1/radiology/ai-findings/{Guid.NewGuid()}/review", new ReviewAiFindingRequest(true, null)))
            .ShouldBe(HttpStatusCode.NotFound);

        // Whoever may open it reads and reviews them, and each look is recorded as access to the record.
        (await admin.PostAsync<AiFindingDto>($"/api/v1/radiology/ai-findings/{finding.Id}/review", new ReviewAiFindingRequest(true, "Agree.")))
            .Status.ShouldBe(AiFindingStatus.Acknowledged);
        (await admin.GetAsync<List<AiFindingDto>>($"/api/v1/radiology/studies/{acquired}/ai-findings")).ShouldHaveSingleItem().Finding
            .ShouldBe("Right lower lobe opacity, possible consolidation.");
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
                .CountAsync(e => e.PatientId == vip && e.Action == "patient.accessed" && e.Summary!.StartsWith("Viewed the AI findings of imaging study "), Ct))
            .ShouldBe(1, "the refused look is not a look");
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

    private static async Task<HttpStatusCode> StatusAsync(ApiClient client, HttpMethod method, string path, object? body)
    {
        using var response = await client.SendRawAsync(method, path, body);
        return response.StatusCode;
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
