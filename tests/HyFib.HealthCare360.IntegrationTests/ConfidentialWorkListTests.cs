using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Features.Emr;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Rounds;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A patient whose record is in a sensitive category the doctor does not hold (here termination of pregnancy, which only
/// medical records hold by default) stays on the doctor's ward round and worklist by name, as on the bed board, but
/// without the clinical text: the diagnosis, the vital-sign details, the result's name. Break-the-glass opens it, as it
/// opens the chart. The doctor is one of the test's own, so the round and the worklist hold only its stay and result.
/// </summary>
public sealed class ConfidentialWorkListTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_record_in_a_sensitive_category_the_doctor_does_not_hold_is_on_the_round_and_worklist_without_its_clinical_text()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);

        // Other tests leave stays and results with the seeded doctor. The round comes a page at a time, which RoundReader
        // follows, but the worklist lists at most 100 results to review, critical first and then the oldest (WorklistQueries),
        // with no page after: past 100, this test's result, the newest, would not be listed. A doctor of the test's own, with
        // the seeded doctor's role, starts with an empty round and worklist.
        var doctor = await OwnDoctorAsync(admin);
        var (patient, admission) = await ClinicalSignOffTests.AdmitAsync(admin, await ClinicalSignOffTests.PractitionerAsync(doctor), "Incomplete abortion");
        try
        {
            await PutInCategoryAsync(patient.Id, SensitiveCategory.Mtp);
            var result = await new ClinicalSignOffTests(server).ResultAsync(doctor, patient.Id, critical: true, "Serum beta-hCG");

            var onRound = await RoundReader.PatientAsync(doctor, admission.Id);
            onRound.ShouldSatisfyAllConditions(
                p => p.IsConfidential.ShouldBeTrue(),
                p => p.IsRestricted.ShouldBeFalse(),
                p => p.PatientName.ShouldNotBe("Restricted patient", "the name stays, as on the bed board"),
                p => p.ProvisionalDiagnosis.ShouldBeNull(),
                p => p.VitalsFlags.ShouldBeEmpty(),
                p => p.Uhid.ShouldBe(patient.Uhid),
                p => p.HasCriticalResults.ShouldBeTrue("what needs attention stays"));

            var worklist = await doctor.GetAsync<EmrWorklist>("/api/v1/emr/worklist");
            worklist.ResultsToReview.Single(r => r.Id == result).ShouldSatisfyAllConditions(
                r => r.Title.ShouldBe("Confidential record"),
                r => r.HasCriticalFindings.ShouldBeTrue());

            // Break-the-glass opens the record, and the round shows it all while the access runs.
            await doctor.PostAsync<JsonElement>($"/api/v1/patients/{patient.Id}/break-glass", new BreakGlassRequest("Bleeding on the ward round; need the history"));
            var opened = await RoundReader.PatientAsync(doctor, admission.Id);
            (opened.IsConfidential, opened.ProvisionalDiagnosis).ShouldBe((false, "Incomplete abortion"));
            (await doctor.GetAsync<EmrWorklist>("/api/v1/emr/worklist")).ResultsToReview.Single(r => r.Id == result).Title.ShouldBe("Serum beta-hCG");
        }
        finally
        {
            await admin.PostAsync($"/api/v1/inpatient/admissions/{admission.Id}/cancel", new CancelAdmissionRequest("Admitted for a test of the ward round"));
        }
    }

    /// <summary>
    /// A doctor's account of the test's own (the seeded doctor's role, so the same permissions and no sensitive category),
    /// linked to a consultant the hospital administrator adds to the practitioner master.
    /// </summary>
    private async Task<ApiClient> OwnDoctorAsync(ApiClient admin)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var consultantId = await server.CreatePractitionerAsync(admin, new SavePractitionerRequest(
            Code: "WL" + suffix, Title: "Dr.", FirstName: "Kavya", LastName: "Worklist" + suffix, Gender: Gender.Female,
            Qualification: "MD (General Medicine)", RegistrationCouncil: "Tamil Nadu Medical Council", RegistrationNumber: "TNMC " + suffix,
            HprId: null, SpecialtyId: null, DepartmentId: null, Kind: PractitionerKind.Consultant, Phone: null, Email: null, ConsultationFeeNew: 0m,
            ConsultationFeeFollowUp: 0m, FollowUpValidityDays: 0, Languages: null, Bio: null, PhotoFileId: null, SignatureFileId: null,
            AvailableForOnlineBooking: false, AvailableForTelehealth: false, FacilityIds: null, IsActive: true, Version: null));
        return await server.CreateStaffAccountAsync("it-cwl-" + suffix, SystemRoles.Doctor, consultantId);
    }

    private async Task PutInCategoryAsync(Guid patientId, SensitiveCategory category)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var patient = await db.Set<Patient>().SingleAsync(p => p.Id == patientId, Ct);
        patient.SensitiveCategories |= category;
        await db.SaveChangesAsync(Ct);
    }
}
