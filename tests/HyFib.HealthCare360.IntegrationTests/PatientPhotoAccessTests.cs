using System.Net;
using System.Net.Http.Headers;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Files;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A patient's photo is the patient's (review of 2 December 2026, ID-4). It is uploaded before the patient is registered, so
/// the stored file names no patient and the file endpoint opened it for anyone who may read files, a restricted (VIP)
/// patient's included, and wrote nothing to the patient's access log. Found by the record that names it, it opens under
/// that record's rules, and the viewing is logged.
/// </summary>
public sealed class PatientPhotoAccessTests(HospitalServer server)
{
    // The smallest PNG there is: one transparent pixel.
    private static readonly byte[] Pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_restricted_patients_photo_opens_only_to_staff_who_may_open_the_record_and_its_viewing_is_logged()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var vip = await RegisterWithPhotoAsync(frontOffice, isVip: true);
        var other = await RegisterWithPhotoAsync(frontOffice, isVip: false);

        using (var refused = await frontOffice.SendRawAsync(HttpMethod.Get, $"/api/v1/files/{vip.PhotoId}"))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, "the front desk may not open a restricted record, nor its photo");
            (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("patient.restricted");
        }

        using (var meta = await frontOffice.SendRawAsync(HttpMethod.Get, $"/api/v1/files/{vip.PhotoId}/meta"))
        {
            meta.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        var since = DateTimeOffset.UtcNow.AddSeconds(-1);
        var hospitalAdmin = await server.SignInAsync(Users.HospitalAdmin);
        using (var opened = await hospitalAdmin.SendRawAsync(HttpMethod.Get, $"/api/v1/files/{vip.PhotoId}"))
        {
            opened.StatusCode.ShouldBe(HttpStatusCode.OK, "who may open the restricted record sees the photo");
            (await opened.Content.ReadAsByteArrayAsync(Ct)).ShouldBe(Pixel);
        }

        (await ViewingsAsync(vip.PatientId, since)).ShouldContain("Viewed the photo");

        // Any other patient's photo opens to the front desk as before, and its viewing is logged too.
        using (var ordinary = await frontOffice.SendRawAsync(HttpMethod.Get, $"/api/v1/files/{other.PhotoId}"))
        {
            ordinary.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await ViewingsAsync(other.PatientId, since)).ShouldContain("Viewed the photo");
    }

    /// <summary>A patient registered with a photo taken at the desk, as the registration screen uploads it first.</summary>
    private static async Task<(Guid PatientId, Guid PhotoId)> RegisterWithPhotoAsync(ApiClient frontOffice, bool isVip)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Pixel);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "photo.png");
        form.Add(new StringContent("photo"), "category");
        using var uploaded = await frontOffice.Http.PostAsync("/api/v1/files", form, Ct);
        var photo = await ApiClient.ReadAsync<StoredFileDto>(uploaded, HttpMethod.Post, "/api/v1/files");
        photo.PatientId.ShouldBeNull("the photo is taken before the patient is registered");

        var created = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Arvind"), MiddleName: null, LastName: TestPatients.FirstName("Photo"), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1970, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Random.Shared.Next(100_000_000, 999_999_999), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null, EmergencyContactRelation: null,
            Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null, AbhaAddress: null,
            AadhaarNumber: null, PhotoFileId: photo.Id, IsVip: isVip, Notes: null, ConfirmedNotDuplicate: true, NotDuplicateReason: TestPatients.NotDuplicateReason));
        return (created.Id, photo.Id);
    }

    /// <summary>What the patient's access log says of the viewings since <paramref name="since"/>.</summary>
    private async Task<List<string?>> ViewingsAsync(Guid patientId, DateTimeOffset since)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.PatientId == patientId && e.Category == AuditCategories.PhiAccess && e.OccurredAt >= since)
            .Select(e => e.Summary)
            .ToListAsync(Ct);
    }
}
