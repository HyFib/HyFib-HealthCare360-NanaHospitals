using System.Text.Json;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Beds;
using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Modules.Inpatient.Features.Rounds;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The doctor's ward round (EMR-01 "IP rounds") over the real API, for what the in-patient journey does not cover: a
/// restricted (VIP) patient keeps their name and diagnosis off the round, as off the bed board, while the bed, the UHID
/// and the round's reminders stay. The test admits to the female general ward, which the journeys don't use, under a
/// consultant of its own, and cancels the admission at the end.
/// </summary>
public sealed class WardRoundTests(HospitalServer server)
{
    [Fact]
    public async Task A_restricted_patient_is_on_the_round_without_their_name_or_diagnosis()
    {
        // The hospital administrator may open restricted records, so registers and admits the patient.
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);

        // The patient is admitted under a consultant of the test's own, and the doctor opens that consultant's round, as a
        // doctor covering for a colleague does. A round lists at most 200 of a doctor's patients, those admitted first
        // (WardRoundQueries), and other tests leave patients in the seeded doctor's care: past 200, this admission, the
        // newest, would not be listed.
        var consultantId = await ConsultantAsync(admin);
        var patient = await admin.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mrs.", FirstName: TestPatients.FirstName("Kavitha"), MiddleName: null, LastName: "Round" + Letters(8), Gender: Gender.Female,
            DateOfBirth: null, AgeYears: 47, AgeMonths: null, Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null,
            EmergencyContactPhone: null, EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null,
            PreferredLanguage: null, Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: true,
            Notes: null, ConfirmedNotDuplicate: false));
        var ward = (await admin.GetAsync<List<WardDto>>("/api/v1/inpatient/wards")).Single(w => w.Code == "GWF");
        var bed = await TestBeds.AddAsync(admin, ward.Id);
        var admission = await admin.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: patient.Id, BedId: bed.BedId, Type: AdmissionType.Emergency, Source: AdmissionSource.Emergency, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Acute pancreatitis", ReferredBy: null, PayerType: PayerType.Self, PayerId: null, PolicyNumber: null, IsMlc: false,
            MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null, AdmittedAt: null,
            Notes: null, NotifyPatient: false));

        try
        {
            var round = await doctor.GetAsync<WardRound>($"/api/v1/inpatient/rounds?practitionerId={consultantId}");
            var onRound = round.Patients.Single(p => p.AdmissionId == admission.Id);
            onRound.IsRestricted.ShouldBeTrue();
            onRound.PatientName.ShouldBe("Restricted patient");
            onRound.ProvisionalDiagnosis.ShouldBeNull();
            onRound.Uhid.ShouldBe(patient.Uhid, "The UHID and the bed still say whom to see.");
            onRound.BedLabel.ShouldBe(admission.BedLabel);
            onRound.WardName.ShouldBe(ward.Name);
            onRound.DayOfStay.ShouldBe(1);
            onRound.SeenToday.ShouldBeFalse();
            onRound.IsPrimaryConsultant.ShouldBeTrue();
        }
        finally
        {
            await admin.PostAsync($"/api/v1/inpatient/admissions/{admission.Id}/cancel", new CancelAdmissionRequest("Admitted for a test of the ward round"));
        }
    }

    /// <summary>The admin: adds a consultant to the practitioner master, with a code no other test uses. Their id.</summary>
    private static async Task<Guid> ConsultantAsync(ApiClient admin)
    {
        var created = await admin.PostAsync<JsonElement>("/api/v1/masters/practitioners", new SavePractitionerRequest(
            Code: $"WR{Letters(8)}", Title: "Dr.", FirstName: "Meena", LastName: "Round" + Letters(8), Gender: Gender.Female,
            Qualification: "MD (General Medicine)", RegistrationCouncil: "Tamil Nadu Medical Council", RegistrationNumber: Digits(6), HprId: null,
            SpecialtyId: null, DepartmentId: null, Kind: PractitionerKind.Consultant, Phone: null, Email: null, ConsultationFeeNew: 0m,
            ConsultationFeeFollowUp: 0m, FollowUpValidityDays: 0, Languages: null, Bio: null, PhotoFileId: null, SignatureFileId: null,
            AvailableForOnlineBooking: false, AvailableForTelehealth: false, FacilityIds: null, IsActive: true, Version: null));
        return created.GetProperty("id").GetGuid();
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
