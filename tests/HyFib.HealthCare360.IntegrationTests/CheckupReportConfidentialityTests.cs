using System.Net;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.HealthCheckups;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// DX-3: the full health check-up report, as a document and as a PDF, carries every released result of the package, an
/// HIV test's among them. It used the VIP-only guard, so the desk, which books check-ups, printed the report of a record
/// in the HIV category. It now opens as the chart does, and the desk is refused in words that name no category.
/// </summary>
public sealed class CheckupReportConfidentialityTests(HospitalServer server)
{
    private const string Bookings = "/api/v1/health-checkups/bookings";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_desk_does_not_print_the_checkup_report_of_a_record_in_a_sensitive_category()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var package = await server.SaveCheckupPackageAsync(admin, new SavePackageRequest(
            $"HC-CF{Letters(8).ToUpperInvariant()}", "Executive check-up", null, PackageGender.Any, MinAgeYears: null, MaxAgeYears: null, Price: 3200m,
            IsActive: true, [new PackageItemRequest(PackageItemKind.Consultation, null, "GM", PackageGender.Any, null)], Version: null));
        var patient = await RegisterAsync(frontOffice);
        var booking = await frontOffice.PostAsync<BookingDto>(Bookings, new BookCheckupRequest(patient, package.Id, Today(), null, null));
        var document = $"{Bookings}/{booking.Id}/report/document";
        (await StatusAsync(frontOffice, document)).ShouldBe(HttpStatusCode.OK, "an ordinary record's report is the desk's to print");

        var categories = await doctor.GetAsync<SensitiveCategoriesDto>($"/api/v1/patients/{patient}/sensitive-categories");
        await doctor.PutAsync<SensitiveCategoriesDto>($"/api/v1/patients/{patient}/sensitive-categories",
            new SetSensitiveCategoriesRequest([SensitiveCategory.Hiv], "Reactive HIV result confirmed at the ICTC", categories.Version));

        foreach (var path in new[] { document, $"{Bookings}/{booking.Id}/report/pdf" })
        {
            using var refused = await frontOffice.SendRawAsync(HttpMethod.Get, path);
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, path);
            var body = await refused.Content.ReadAsStringAsync(Ct);
            body.ShouldContain(PatientAccessGuard.RestrictedMessage);
            body.ShouldNotContain("HIV", Case.Insensitive);
            body.ShouldNotContain("confidential", Case.Insensitive);
        }

        (await StatusAsync(doctor, document)).ShouldBe(HttpStatusCode.OK, "the doctor holds the HIV category, so the chart, and its report, open to them");
    }

    private static async Task<HttpStatusCode> StatusAsync(ApiClient client, string path)
    {
        using var response = await client.SendRawAsync(HttpMethod.Get, path);
        return response.StatusCode;
    }

    private static async Task<Guid> RegisterAsync(ApiClient frontOffice) =>
        (await TestPatients.RegisterAsync(frontOffice, new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Prakash"), MiddleName: null, LastName: "Checkup" + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1968, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: true, NotDuplicateReason: TestPatients.NotDuplicateReason))).Id;

    /// <summary>Today in India, where the hospital's day turns.</summary>
    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
