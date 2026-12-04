using System.Net;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Emr;
using HyFib.HealthCare360.Modules.Clinical.Features.Flags;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The banner's allergies and alerts (EHR-03) are the safety facts every carer needs: the pharmacist and the laboratory see
/// them for a patient whose record is in a sensitive category, though the chart stays closed to them, so a contrast or drug
/// allergy is never hidden from the person about to give it. A restricted (VIP) record stays closed. A refusal of the chart
/// does not name the category, since the person refused is the one who may not know it.
/// </summary>
public sealed class SafetyFlagsOnConfidentialRecordTests(HospitalServer server)
{
    [Fact]
    public async Task Staff_who_may_not_open_a_confidential_chart_still_see_its_allergies_and_alerts()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var lab = await server.SignInAsync(Users.Lab);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        await doctor.PostAsync<AllergyDto>($"/api/v1/emr/patients/{patient.Id}/allergies",
            new RecordAllergyRequest("Iodinated contrast", AllergyType.Drug, "Urticaria and wheeze", AllergySeverity.Severe, null, null));
        await ClinicalRecordTestData.PutInCategoryAsync(server, patient.Id, SensitiveCategory.Hiv);

        foreach (var carer in new[] { pharmacist, lab })
        {
            var flags = await carer.GetAsync<PatientFlags>($"/api/v1/emr/patients/{patient.Id}/flags");
            flags.Allergies.ShouldHaveSingleItem().Allergen.ShouldBe("Iodinated contrast");
        }
    }

    [Fact]
    public async Task A_restricted_records_flags_stay_closed_to_staff_who_may_not_open_it()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        await ClinicalRecordTestData.MakeRestrictedAsync(server, patient.Id);

        var refused = await ClinicalRecordTestData.RefusalAsync(pharmacist, HttpMethod.Get, $"/api/v1/emr/patients/{patient.Id}/flags");
        (refused.Status, refused.Code).ShouldBe((HttpStatusCode.Forbidden, "patient.restricted"));
    }

    [Fact]
    public async Task The_charts_refusal_names_no_category_and_reads_as_a_restricted_records_does()
    {
        var nurse = await server.SignInAsync(Users.Nurse);
        var confidential = await LabVerificationTests.RegisterPatientAsync(server);
        var restricted = await LabVerificationTests.RegisterPatientAsync(server);

        // Nurses do not hold the termination-of-pregnancy or the sexual-violence category by default.
        await ClinicalRecordTestData.PutInCategoryAsync(server, confidential.Id, SensitiveCategory.Mtp | SensitiveCategory.SexualViolence);
        await ClinicalRecordTestData.MakeRestrictedAsync(server, restricted.Id);

        var category = await ClinicalRecordTestData.RefusalAsync(nurse, HttpMethod.Get, $"/api/v1/emr/patients/{confidential.Id}/diagnoses");
        var vip = await ClinicalRecordTestData.RefusalAsync(nurse, HttpMethod.Get, $"/api/v1/emr/patients/{restricted.Id}/diagnoses");

        (category.Status, category.Code, category.Detail).ShouldBe((HttpStatusCode.Forbidden, "patient.restricted", PatientAccessGuard.ChartRefusal));
        vip.Detail.ShouldBe(category.Detail, "a refusal tells a restricted record and a confidential one apart by nothing");
        foreach (var word in new[] { "termination", "pregnancy", "MTP", "violence", "HIV", "mental", "confidential" })
        {
            category.Detail.ShouldNotBeNull().ShouldNotContain(word, Case.Insensitive);
        }
    }
}
