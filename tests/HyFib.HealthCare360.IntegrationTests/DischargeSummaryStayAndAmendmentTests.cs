using System.Net;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.DischargeSummaries;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Platform.Documents;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A discharge summary is written on the patient's own stay: the prefill reads only the stay of the patient whose chart was
/// opened, and a draft is not made on another patient's stay or encounter. Once signed, it is amended by the stay's consultant
/// or a doctor on its care team, as it is signed (maker-checker, slice 15), and the summary names the doctor who amended it.
/// </summary>
public sealed class DischargeSummaryStayAndAmendmentTests(HospitalServer server)
{
    private const string Summaries = "/api/v1/clinical/discharge-summaries";

    [Fact]
    public async Task The_prefill_and_a_draft_take_only_the_stay_of_the_patient_whose_chart_was_opened()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var doctor = await server.SignInAsync(Users.Doctor);
        var consultant = await ClinicalSignOffTests.PractitionerAsync(doctor);
        var (mine, myStay) = await ClinicalSignOffTests.AdmitAsync(admin, consultant);
        var (other, otherStay) = await ClinicalSignOffTests.AdmitAsync(admin, consultant, "Pulmonary tuberculosis");
        try
        {
            // The other patient's stay has its note, and the patient is restricted (VIP): the doctor may not open the record.
            var othersNote = await doctor.PostAsync<EncounterDetail>("/api/v1/emr/encounters", new StartEncounterRequest(
                other.Id, null, otherStay.Id, EncounterType.InPatient, null, null, null, "Haemoptysis for a week"));
            await ClinicalRecordTestData.MakeRestrictedAsync(server, other.Id);

            // The chart opened is my patient's: the other patient's stay is not read into the summary, nor drafted on.
            (await ClinicalRecordTestData.FieldsAsync(doctor, HttpMethod.Get, $"{Summaries}/by-admission/{otherStay.Id}/prefill?patientId={mine.Id}", null))
                .ShouldBe(["admissionId"]);
            (await ClinicalRecordTestData.FieldsAsync(doctor, HttpMethod.Put, $"{Summaries}/by-admission/{otherStay.Id}", Draft(mine.Id, null, null)))
                .ShouldBe(["admissionId"]);
            (await ClinicalRecordTestData.FieldsAsync(doctor, HttpMethod.Put, $"{Summaries}/by-admission/{myStay.Id}", Draft(mine.Id, othersNote.Id, null)))
                .ShouldBe(["encounterId"]);
            (await ClinicalRecordTestData.RefusalAsync(doctor, HttpMethod.Get, $"{Summaries}/by-admission/{otherStay.Id}")).Status
                .ShouldBe(HttpStatusCode.NotFound, "no summary was made on the other patient's stay");

            // The patient's own stay is prefilled and drafted as before.
            var myNote = await doctor.PostAsync<EncounterDetail>("/api/v1/emr/encounters", new StartEncounterRequest(
                mine.Id, null, myStay.Id, EncounterType.InPatient, null, null, null, "Fever and cough"));
            (await doctor.GetAsync<DischargeSummaryPrefill>($"{Summaries}/by-admission/{myStay.Id}/prefill?patientId={mine.Id}")).PresentingComplaints
                .ShouldBe("Fever and cough");
            (await doctor.PutAsync<DischargeSummaryDto>($"{Summaries}/by-admission/{myStay.Id}", Draft(mine.Id, myNote.Id, null))).EncounterId
                .ShouldBe(myNote.Id);
        }
        finally
        {
            await admin.PostAsync($"/api/v1/inpatient/admissions/{myStay.Id}/cancel", new CancelAdmissionRequest("Admitted for a test of the discharge summary"));
            await admin.PostAsync($"/api/v1/inpatient/admissions/{otherStay.Id}/cancel", new CancelAdmissionRequest("Admitted for a test of the discharge summary"));
        }
    }

    [Fact]
    public async Task A_signed_summary_is_amended_by_the_care_team_only_and_the_print_names_the_doctor_who_amended_it()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var doctor = await server.SignInAsync(Users.Doctor);
        var second = await server.SignInAsync(Users.SecondDoctor);
        var third = await server.SignInAsync(Users.ThirdDoctor);
        var (patient, stay) = await ClinicalSignOffTests.AdmitAsync(admin, await ClinicalSignOffTests.PractitionerAsync(doctor));
        try
        {
            var draft = await doctor.PutAsync<DischargeSummaryDto>($"{Summaries}/by-admission/{stay.Id}", Draft(patient.Id, null, null));
            var signed = await doctor.PostAsync<DischargeSummaryDto>($"{Summaries}/{draft.Id}/sign", new SignDischargeSummaryRequest(draft.Version));

            // Neither doctor is on the stay's care team: neither changes what the consultant signed.
            foreach (var stranger in new[] { second, third })
            {
                var refused = await ClinicalRecordTestData.RefusalAsync(stranger, HttpMethod.Post, $"{Summaries}/{signed.Id}/amend", Amendment(signed.Version));
                (refused.Status, refused.Code).ShouldBe((HttpStatusCode.Forbidden, "discharge_summary.not_care_team"));
            }

            // A cross-consultation puts the second doctor on the care team: the amendment is theirs, and the summary says so.
            await second.PostAsync<System.Text.Json.JsonElement>($"/api/v1/inpatient/admissions/{stay.Id}/consultant-visits",
                new RecordConsultantVisitRequest(null, null, "Cross-consult: chest medicine"));
            var amended = await second.PostAsync<DischargeSummaryDto>($"{Summaries}/{signed.Id}/amend", Amendment(signed.Version));
            amended.Status.ShouldBe(DischargeSummaryStatus.Amended);
            amended.SignedByName.ShouldNotBeNullOrWhiteSpace();
            amended.AmendedByName.ShouldNotBeNullOrWhiteSpace();
            amended.AmendedByName.ShouldNotBe(amended.SignedByName);

            var printed = await doctor.GetAsync<PrintableDocumentDto>($"{Summaries}/{signed.Id}/document");
            printed.Html.ShouldContain($"({amended.AmendedByName}: Discharge medicine dose corrected)");
            printed.Html.ShouldContain($"<div class=\"line\">{amended.SignedByName}</div>", customMessage: "the summary keeps its signer's signature");
        }
        finally
        {
            await admin.PostAsync($"/api/v1/inpatient/admissions/{stay.Id}/cancel", new CancelAdmissionRequest("Admitted for a test of the discharge summary"));
        }
    }

    [Fact]
    public async Task Where_the_hospital_lets_any_doctor_sign_any_doctor_amends()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var doctor = await server.SignInAsync(Users.Doctor);
        var third = await server.SignInAsync(Users.ThirdDoctor);
        var (patient, stay) = await ClinicalSignOffTests.AdmitAsync(admin, await ClinicalSignOffTests.PractitionerAsync(doctor));
        var facility = await ClinicalRecordTestData.FacilityAsync(doctor);
        try
        {
            var draft = await doctor.PutAsync<DischargeSummaryDto>($"{Summaries}/by-admission/{stay.Id}", Draft(patient.Id, null, null));
            var signed = await doctor.PostAsync<DischargeSummaryDto>($"{Summaries}/{draft.Id}/sign", new SignDischargeSummaryRequest(draft.Version));
            await ClinicalRecordTestData.SetAsync(server, ClinicalSignOff.DischargeSummaryCareTeamSetting, false, facility);

            (await third.PostAsync<DischargeSummaryDto>($"{Summaries}/{signed.Id}/amend", Amendment(signed.Version))).Status
                .ShouldBe(DischargeSummaryStatus.Amended);
        }
        finally
        {
            await ClinicalRecordTestData.RemoveAsync(server, ClinicalSignOff.DischargeSummaryCareTeamSetting, facility);
            await admin.PostAsync($"/api/v1/inpatient/admissions/{stay.Id}/cancel", new CancelAdmissionRequest("Admitted for a test of the discharge summary"));
        }
    }

    private static SaveDischargeSummaryRequest Draft(Guid patientId, Guid? encounterId, uint? version) => new(
        patientId, encounterId, null, null, null, "Community-acquired pneumonia", [], "Fever and cough", "Treated with IV antibiotics; afebrile for 48 hours",
        null, null, "Stable, ambulant", "Amoxicillin-clavulanate 625 mg BD x 5 days", "Plenty of fluids", null, null, version);

    private static AmendDischargeSummaryRequest Amendment(uint version) => new(
        "Discharge medicine dose corrected", "Community-acquired pneumonia", [], "Fever and cough", "Treated with IV antibiotics; afebrile for 48 hours",
        null, null, "Stable, ambulant", "Amoxicillin-clavulanate 625 mg TDS x 5 days", "Plenty of fluids", null, null, version);
}
