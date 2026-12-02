using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Features.HealthCheckups;
using HyFib.HealthCare360.Modules.Clinical.Features.MedicalRecords;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The restricted-record rule (EHR-07) on medical records and health check-ups. Coding an episode reads and writes the
/// chart's diagnoses: its suggestions, its codes and their verification are behind the chart's guard and in the PHI access
/// audit, and a coding is made only of the patient's own episode. The coding worklist, the chart and record-request lists
/// and the check-up bookings name a restricted (VIP) patient the user may not open by initials only (and so a request the
/// patient made for their own records), and leave out the free text of a patient whose chart the user may not open; the
/// UHID stays, so the work is still found.
/// </summary>
public sealed class MedicalRecordsPrivacyTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_restricted_patients_coding_is_closed_to_the_coder_and_named_by_initials_on_the_worklist()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var mrd = await server.SignInAsync(Users.MrdOfficer);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var other = await LabVerificationTests.RegisterPatientAsync(server);
        var encounter = await doctor.PostAsync<EncounterDetail>("/api/v1/emr/encounters",
            new StartEncounterRequest(patient.Id, null, null, EncounterType.OutPatient, null, null, null, "Chest pain"));

        // A coding is of the patient's own episode.
        (await ClinicalRecordTestData.FieldsAsync(mrd, HttpMethod.Post, "/api/v1/mrd/codings",
                new CreateCodingRequest(other.Id, encounter.Id, null, null, null, null)))
            .ShouldBe(["encounterId"]);
        var coding = await mrd.PostAsync<CodingDto>("/api/v1/mrd/codings",
            new CreateCodingRequest(patient.Id, encounter.Id, null, null, null, "Asked the doctor about the angiogram"));

        // Its suggestions are the chart's diagnoses: reading them is recorded as opening the chart is.
        await mrd.GetAsync<List<CodingSuggestion>>($"/api/v1/mrd/codings/{coding.Id}/suggestions");
        (await AuditSummariesAsync(patient.Id)).ShouldContain("Viewed coding suggestions");

        // Restricted now: the coder may not open the chart, so neither its suggestions, nor its codes, nor their check.
        await ClinicalRecordTestData.MakeRestrictedAsync(server, patient.Id);
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Get, $"/api/v1/mrd/codings/{coding.Id}/suggestions", null),
                     (HttpMethod.Put, $"/api/v1/mrd/codings/{coding.Id}", new SaveCodingRequest([new CodingLineRequest(CodingEntryKind.Diagnosis, "I20.9", true)], null, coding.Version)),
                     (HttpMethod.Post, $"/api/v1/mrd/codings/{coding.Id}/verify", new VerifyCodingRequest(coding.Version)),
                 })
        {
            var refused = await ClinicalRecordTestData.RefusalAsync(mrd, method, path, body);
            (refused.Status, refused.Code).ShouldBe((HttpStatusCode.Forbidden, "patient.restricted"), path);
        }

        var row = (await mrd.GetAsync<PagedResult<CodingDto>>("/api/v1/mrd/codings?status=Pending&pageSize=200")).Items.Single(c => c.Id == coding.Id);
        row.PatientName.ShouldNotBeNull().ShouldEndWith("(restricted)");
        (row.Uhid, row.Notes).ShouldBe((patient.Uhid, null));
    }

    [Fact]
    public async Task The_chart_and_request_lists_name_a_restricted_patient_by_initials_and_its_chart_is_not_worked_unopened()
    {
        var mrd = await server.SignInAsync(Users.MrdOfficer);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var today = server.Services.GetRequiredService<TimeProvider>().Today();
        var chart = await mrd.PostAsync<MedicalRecordDto>("/api/v1/mrd/records", new CreateMedicalRecordRequest(
            patient.Id, null, null, null, null, null, false, new PaperChartDetails("PF/" + patient.Uhid, false, today.AddYears(-3), null, "Old OP notes, ECG strips")));
        var request = await mrd.PostAsync<RecordRequestDto>("/api/v1/mrd/record-requests", new CreateRecordRequestRequest(
            patient.Id, chart.Id, "Ward 3 sister", "Cardiology", RecordRequestPurpose.PatientCare, "Old ECGs for comparison"));
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var fullName = (await frontOffice.GetAsync<JsonElement>($"/api/v1/patients/{patient.Id}")).GetProperty("fullName").GetString().ShouldNotBeNull();
        var own = await mrd.PostAsync<RecordRequestDto>("/api/v1/mrd/record-requests", new CreateRecordRequestRequest(
            patient.Id, chart.Id, fullName, null, RecordRequestPurpose.PatientCopy, "For a second opinion in Mumbai"));
        await ClinicalRecordTestData.MakeRestrictedAsync(server, patient.Id);

        var listed = (await mrd.GetAsync<PagedResult<MedicalRecordDto>>($"/api/v1/mrd/records?search={patient.Uhid}")).Items.Single(c => c.Id == chart.Id);
        listed.PatientName.ShouldNotBeNull().ShouldEndWith("(restricted)");
        (listed.Uhid, listed.Paper.ShouldNotBeNull().FileNumber, listed.Paper.Note).ShouldBe((patient.Uhid, "PF/" + patient.Uhid, null));

        var requests = (await mrd.GetAsync<PagedResult<RecordRequestDto>>("/api/v1/mrd/record-requests?pageSize=200")).Items;
        var asked = requests.Single(r => r.Id == request.Id);
        asked.PatientName.ShouldNotBeNull().ShouldEndWith("(restricted)");
        (asked.Details, asked.RequestedByName).ShouldBe((null, "Ward 3 sister"), "a third party who asked keeps their name");

        // The patient asked for their own records under their own name: that name is the patient's, and is not shown.
        var theirs = requests.Single(r => r.Id == own.Id);
        theirs.RequestedByName.ShouldBe(theirs.PatientName);
        theirs.RequestedByName.ShouldNotContain(fullName.Split(' ')[^1]);

        // Raising a deficiency works on the chart itself, which the officer may not open; a request is still cancelled.
        (await ClinicalRecordTestData.RefusalAsync(mrd, HttpMethod.Post, $"/api/v1/mrd/records/{chart.Id}/deficiencies",
                new AddDeficiencyRequest(DeficiencyType.Other, "Consent form missing", null, null)))
            .Code.ShouldBe("patient.restricted");
        var cancelled = await mrd.PostAsync<RecordRequestDto>($"/api/v1/mrd/record-requests/{request.Id}/cancel", new CancelRecordRequest("Asked twice"));
        cancelled.PatientName.ShouldNotBeNull().ShouldEndWith("(restricted)");
        cancelled.CancelReason.ShouldBeNull("a cancel reason may say why the patient needed the file");
    }

    [Fact]
    public async Task The_check_up_desk_lists_a_restricted_patient_by_initials_and_a_confidential_ones_booking_without_its_notes()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var restricted = await LabVerificationTests.RegisterPatientAsync(server);
        var confidential = await LabVerificationTests.RegisterPatientAsync(server);
        var ordinary = await LabVerificationTests.RegisterPatientAsync(server);
        var day = server.Services.GetRequiredService<TimeProvider>().Today().AddDays(20);
        var package = await server.SaveCheckupPackageAsync(frontOffice, new SavePackageRequest(
            "HC-PV" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), "Physician review", null, PackageGender.Any, MinAgeYears: null, MaxAgeYears: null,
            Price: 900m, IsActive: true, [new PackageItemRequest(PackageItemKind.Consultation, null, "GM", PackageGender.Any, null)], Version: null));
        foreach (var patient in new[] { restricted, confidential, ordinary })
        {
            await frontOffice.PostAsync<BookingDto>("/api/v1/health-checkups/bookings", new BookCheckupRequest(patient.Id, package.Id, day, null, "Review of HIV treatment"));
        }

        await ClinicalRecordTestData.MakeRestrictedAsync(server, restricted.Id);
        await ClinicalRecordTestData.PutInCategoryAsync(server, confidential.Id, SensitiveCategory.Hiv);

        var rows = (await frontOffice.GetAsync<PagedResult<BookingDto>>($"/api/v1/health-checkups/bookings?date={day:yyyy-MM-dd}&pageSize=200")).Items;
        var vip = rows.Single(b => b.PatientId == restricted.Id);
        vip.PatientName.ShouldNotBeNull().ShouldEndWith("(restricted)");
        (vip.Uhid, vip.Notes).ShouldBe((restricted.Uhid, null));
        var kept = rows.Single(b => b.PatientId == confidential.Id);
        kept.PatientName.ShouldNotBeNull().ShouldNotEndWith("(restricted)", customMessage: "the name stays, as on the bed board");
        kept.Notes.ShouldBeNull();
        rows.Single(b => b.PatientId == ordinary.Id).Notes.ShouldBe("Review of HIV treatment");
    }

    private async Task<List<string?>> AuditSummariesAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.PatientId == patientId && e.Action == "patient.accessed")
            .Select(e => e.Summary)
            .ToListAsync(Ct);
    }
}
