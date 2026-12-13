using System.Text.Json;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Modules.Inpatient.Features.Rounds;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The doctor's ward round is read a page at a time: every patient is reached, the newest admission last, and each page
/// says how many the round has in all, so none is left off without the page saying so. The test admits three patients
/// under a consultant of its own and asks for pages of two (the page size is a parameter, so 200 patients need not be
/// admitted).
/// </summary>
public sealed class WardRoundPagingTests(HospitalServer server)
{
    [Fact]
    public async Task A_round_of_more_than_a_page_is_reached_page_by_page_with_its_total()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var consultantId = await ConsultantAsync(admin);
        var ward = (await admin.GetAsync<List<WardDto>>("/api/v1/inpatient/wards")).Single(w => w.Code == "GWF");
        var admissions = new List<AdmissionCreated>();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                admissions.Add(await AdmitAsync(admin, ward.Id, consultantId));
            }

            var first = await doctor.GetAsync<WardRound>($"/api/v1/inpatient/rounds?practitionerId={consultantId}&pageSize=2");
            first.Total.ShouldBe(3);
            first.Patients.Count.ShouldBe(2);
            first.NextCursor.ShouldNotBeNull("A page that is not the last says where the next begins.");

            var second = await doctor.GetAsync<WardRound>(
                $"/api/v1/inpatient/rounds?practitionerId={consultantId}&pageSize=2&cursor={Uri.EscapeDataString(first.NextCursor)}");
            second.Total.ShouldBe(3);
            second.Patients.Count.ShouldBe(1);
            second.NextCursor.ShouldBeNull();

            var reached = first.Patients.Concat(second.Patients).Select(p => p.AdmissionId).ToList();
            reached.ShouldBe(admissions.Select(a => a.Id), ignoreOrder: true, "Every patient is on one page, none on two.");
            second.Patients.Single().AdmissionId.ShouldBe(admissions[^1].Id, "The newest admission is reached on the last page.");
        }
        finally
        {
            foreach (var admission in admissions)
            {
                await admin.PostAsync($"/api/v1/inpatient/admissions/{admission.Id}/cancel", new CancelAdmissionRequest("Admitted for a test of the ward round's pages"));
            }
        }
    }

    [Fact]
    public async Task A_page_the_server_did_not_give_is_refused()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);

        var response = await doctor.SendRawAsync(HttpMethod.Get, "/api/v1/inpatient/rounds?cursor=not-a-page");

        ((int)response.StatusCode).ShouldBe(400);
    }

    private static async Task<AdmissionCreated> AdmitAsync(ApiClient admin, Guid wardId, Guid consultantId)
    {
        var patient = await admin.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mrs.", FirstName: TestPatients.FirstName("Kavitha"), MiddleName: null, LastName: "Page" + Letters(8), Gender: Gender.Female,
            DateOfBirth: null, AgeYears: 47, AgeMonths: null, Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null,
            EmergencyContactPhone: null, EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null,
            PreferredLanguage: null, Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false,
            Notes: null, ConfirmedNotDuplicate: false));
        var bed = await TestBeds.AddAsync(admin, wardId);
        return await admin.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: patient.Id, BedId: bed.BedId, Type: AdmissionType.Emergency, Source: AdmissionSource.Emergency, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Acute pancreatitis", ReferredBy: null, PayerType: PayerType.Self, PayerId: null, PolicyNumber: null, IsMlc: false,
            MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null, AdmittedAt: null,
            Notes: null, NotifyPatient: false));
    }

    /// <summary>The admin: adds a consultant to the practitioner master, with a code no other test uses. Their id.</summary>
    private static async Task<Guid> ConsultantAsync(ApiClient admin)
    {
        var created = await admin.PostAsync<JsonElement>("/api/v1/masters/practitioners", new SavePractitionerRequest(
            Code: $"WP{Letters(8)}", Title: "Dr.", FirstName: "Meena", LastName: "Page" + Letters(8), Gender: Gender.Female,
            Qualification: "MD (General Medicine)", RegistrationCouncil: "Tamil Nadu Medical Council", RegistrationNumber: Digits(6), HprId: null,
            SpecialtyId: null, DepartmentId: null, Kind: PractitionerKind.Consultant, Phone: null, Email: null, ConsultationFeeNew: 0m,
            ConsultationFeeFollowUp: 0m, FollowUpValidityDays: 0, Languages: null, Bio: null, PhotoFileId: null, SignatureFileId: null,
            AvailableForOnlineBooking: false, AvailableForTelehealth: false, FacilityIds: null, IsActive: true, Version: null));
        return created.GetProperty("id").GetGuid();
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
