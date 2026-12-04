using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.DischargeSummaries;
using HyFib.HealthCare360.Modules.Clinical.Features.Diagnoses;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Features.MedicalRecords;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A coding's suggestions, a discharge summary's prefill and a chart's scan read the episode the record names, and each
/// reads only its own patient's records of it, whatever episode an older record names: a coding made before codings were
/// checked may name another patient's encounter, and a stay HC360 does not know may be named on another patient's records.
/// A chart is not made of another patient's stay.
/// </summary>
public sealed class EpisodeOwnershipTests(HospitalServer server)
{
    private const string Encounters = "/api/v1/emr/encounters";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_coding_that_names_another_patients_encounter_suggests_none_of_that_patients_diagnoses()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var mrd = await server.SignInAsync(Users.MrdOfficer);
        var mine = await LabVerificationTests.RegisterPatientAsync(server);
        var other = await LabVerificationTests.RegisterPatientAsync(server);
        var myNote = await doctor.PostAsync<EncounterDetail>(Encounters, Start(mine.Id, "Headache"));
        var othersNote = await doctor.PostAsync<EncounterDetail>(Encounters, Start(other.Id, "Cough for a month"));
        await doctor.PostAsync<DiagnosisDto>($"{Encounters}/{myNote.Id}/diagnoses", Diagnosis("Essential hypertension"));
        await doctor.PostAsync<DiagnosisDto>($"{Encounters}/{othersNote.Id}/diagnoses", Diagnosis("Pulmonary tuberculosis"));
        var coding = await mrd.PostAsync<CodingDto>("/api/v1/mrd/codings", new CreateCodingRequest(mine.Id, myNote.Id, null, null, null, null));
        (await mrd.GetAsync<List<CodingSuggestion>>($"/api/v1/mrd/codings/{coding.Id}/suggestions")).Select(s => s.Title).ShouldBe(["Essential hypertension"]);

        // A coding made before the episode was checked names the other patient's encounter.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<EncounterCoding>().IgnoreQueryFilters()
                .Where(c => c.Id == coding.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.EncounterId, othersNote.Id), Ct);
        }

        (await mrd.GetAsync<List<CodingSuggestion>>($"/api/v1/mrd/codings/{coding.Id}/suggestions")).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_prefill_of_a_stay_HC360_does_not_know_reads_none_of_another_patients_records_of_it()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var mine = await LabVerificationTests.RegisterPatientAsync(server);
        var other = await LabVerificationTests.RegisterPatientAsync(server);
        var othersNote = await doctor.PostAsync<EncounterDetail>(Encounters, Start(other.Id, "Cough for a month"));
        var unknownStay = Guid.CreateVersion7();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Encounter>().IgnoreQueryFilters()
                .Where(e => e.Id == othersNote.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.AdmissionId, unknownStay), Ct);
        }

        var prefill = await doctor.GetAsync<DischargeSummaryPrefill>(
            $"/api/v1/clinical/discharge-summaries/by-admission/{unknownStay}/prefill?patientId={mine.Id}");
        (prefill.PresentingComplaints, prefill.Diagnoses).ShouldBe((null, null));
    }

    [Fact]
    public async Task A_charts_scan_finds_no_gap_in_another_patients_records_and_a_chart_is_not_made_of_another_patients_stay()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var doctor = await server.SignInAsync(Users.Doctor);
        var mrd = await server.SignInAsync(Users.MrdOfficer);
        var mine = await LabVerificationTests.RegisterPatientAsync(server);
        var other = await LabVerificationTests.RegisterPatientAsync(server);
        var myNote = await doctor.PostAsync<EncounterDetail>(Encounters, Start(mine.Id, "Headache"));
        var othersNote = await doctor.PostAsync<EncounterDetail>(Encounters, Start(other.Id, "Cough for a month"));
        var chart = await mrd.PostAsync<MedicalRecordDto>("/api/v1/mrd/records", new CreateMedicalRecordRequest(mine.Id, myNote.Id, null, null, null, null, false));

        // A chart made before charts were checked names the other patient's encounter, still unsigned.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<MedicalRecord>().IgnoreQueryFilters()
                .Where(m => m.Id == chart.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.EncounterId, othersNote.Id), Ct);
        }

        (await mrd.PostAsync<MedicalRecordDto>($"/api/v1/mrd/records/{chart.Id}/scan")).Deficiencies
            .ShouldNotContain(d => d.Reference == $"encounter:{othersNote.Id}");

        var (_, stay) = await ClinicalSignOffTests.AdmitAsync(admin, await ClinicalSignOffTests.PractitionerAsync(doctor));
        try
        {
            (await ClinicalRecordTestData.FieldsAsync(mrd, HttpMethod.Post, "/api/v1/mrd/records",
                    new CreateMedicalRecordRequest(mine.Id, null, stay.Id, null, null, null, false)))
                .ShouldBe(["admissionId"]);
        }
        finally
        {
            await admin.PostAsync($"/api/v1/inpatient/admissions/{stay.Id}/cancel", new CancelAdmissionRequest("Admitted for a test of the medical records"));
        }
    }

    private static StartEncounterRequest Start(Guid patientId, string complaint) =>
        new(patientId, null, null, EncounterType.OutPatient, null, null, null, complaint);

    private static AddDiagnosisRequest Diagnosis(string title) =>
        new(null, title, DiagnosisType.Provisional, true, null, DiagnosisStatus.Active, null);
}
