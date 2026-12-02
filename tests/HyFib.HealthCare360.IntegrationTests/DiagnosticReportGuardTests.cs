using System.Net;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Imaging;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Radiology;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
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
