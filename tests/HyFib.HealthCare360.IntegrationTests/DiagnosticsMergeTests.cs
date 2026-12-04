using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.MedicalRecords;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Imaging;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabMasters;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabReports;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Portal;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Radiology;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Privacy.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A merge of duplicate patient records, through the real merge approval, leaves the duplicate's laboratory, imaging and
/// cardiology records where they were made: a tube, an image and a report carry the UHID they were issued under. The record
/// kept shows them as its own by reading across the merge links: its lab orders and cumulative results, its X-rays and heart
/// tests, the documents for a copy of its record, its patient portal and its DPDP data summary. A user who may open the
/// record kept but not a restricted duplicate does not see the duplicate's records there.
/// </summary>
public sealed class DiagnosticsMergeTests(HospitalServer server)
{
    private const string Requests = "/api/v1/mrd/record-requests";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_record_kept_shows_the_tests_and_scans_kept_under_its_merged_duplicate_to_whoever_may_open_the_duplicate()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var mrd = await server.SignInAsync(HospitalServer.Users.MrdOfficer);
        var (kept, phone) = await RegisterAsync();
        var (duplicate, _) = await RegisterAsync();
        var facilityId = (await doctor.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();

        // The record kept has a test ordered of its own. Under the duplicate UHID a CRP was drawn, resulted and released, and a
        // chest X-ray and an ECG were reported and released.
        var crpTest = (await lab.GetAsync<PagedResult<LabTestListItem>>("/api/v1/lab/tests?search=LAB-CRP")).Items.Single(t => t.Code == "LAB-CRP").Id;
        var keptOrder = (await lab.PostAsync<LabOrderCreated>("/api/v1/lab/orders", Order(kept.Id, crpTest))).Id;
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-CRP", duplicate.Id);
        var crpResult = (await LabVerificationTests.EnterAsync(lab, tube, new Dictionary<string, string> { ["LAB-CRP"] = "3.2" })).ShouldHaveSingleItem();
        await ReleaseAsync(crpResult);
        var crp = (await lab.GetAsync<PagedResult<LabOrderListItem>>($"/api/v1/lab/orders?patientId={duplicate.Id}")).Items.ShouldHaveSingleItem();
        var crpReport = crp.ReportId.ShouldNotBeNull();
        var xray = await ReleasedChestXrayAsync(facilityId, duplicate.Id);
        var ecg = await ReleasedEcgAsync(facilityId, duplicate.Id);
        (await LabOrdersAsync(doctor, kept.Id)).ShouldBe([keptOrder], "before the merge the record kept shows its own only");

        await MakerChecker.MergeAsync(mrd, await server.SignInAsync(HospitalServer.Users.MrdVerifier), duplicate.Id, kept.Id, "Registered twice at the desk");

        // Nothing moved: the tube, the report and the studies stay under the duplicate UHID, and the duplicate's own list is as it was.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<LabSample>().IgnoreQueryFilters().Where(s => s.Id == tube.Id).Select(s => s.PatientId).SingleAsync(Ct)).ShouldBe(duplicate.Id);
            (await db.Set<LabReport>().IgnoreQueryFilters().Where(r => r.Id == crpReport).Select(r => r.PatientId).SingleAsync(Ct)).ShouldBe(duplicate.Id);
            (await db.Set<ImagingStudy>().IgnoreQueryFilters().Where(s => s.Id == xray).Select(s => s.PatientId).SingleAsync(Ct)).ShouldBe(duplicate.Id);
            (await db.Set<CardiologyStudy>().IgnoreQueryFilters().Where(s => s.Id == ecg).Select(s => s.PatientId).SingleAsync(Ct)).ShouldBe(duplicate.Id);
        }

        (await LabOrdersAsync(doctor, duplicate.Id)).ShouldBe([crp.Id]);

        // The record kept shows them as its own, each under the UHID it was issued with.
        (await doctor.GetAsync<PagedResult<LabOrderListItem>>($"/api/v1/lab/orders?patientId={kept.Id}")).Items.Select(o => (o.Id, o.Uhid))
            .ShouldBe([(keptOrder, kept.Uhid), (crp.Id, duplicate.Uhid)], ignoreOrder: true);
        (await HistoryAsync(doctor, kept.Id)).ShouldBe([crpResult.ResultId]);
        (await StudiesAsync(doctor, kept.Id)).ShouldBe([xray]);
        (await HeartTestsAsync(doctor, kept.Id)).ShouldBe([ecg]);

        // Medical records lists the three reports for a copy of the record kept, and issues one with the lab report.
        var request = (await mrd.PostAsync<RecordRequestDto>(Requests, new CreateRecordRequestRequest(
            kept.Id, null, "The patient, in person", null, RecordRequestPurpose.PatientCopy, null))).Id;
        (await DocumentsAsync(mrd, request)).ShouldBe(
            [("diagnostics.lab-report", crpReport), ("diagnostics.radiology-report", xray), ("diagnostics.cardiology-report", ecg)], ignoreOrder: true);
        using (var issued = await IssueAsync(mrd, request, new RecordCopyDocument("diagnostics.lab-report", crpReport)))
        {
            issued.StatusCode.ShouldBe(HttpStatusCode.OK, await issued.Content.ReadAsStringAsync(Ct));
            (await issued.Content.ReadFromJsonAsync<RecordRequestDto>(ApiClient.Json, Ct)).ShouldNotBeNull().Files.ShouldNotBeNull().ShouldHaveSingleItem();
        }

        // The portal lists the three reports as the patient's own, and opens the lab report, which names the UHID it was issued under.
        var portal = await server.SignInToPortalAsync(phone);
        var onPortal = await portal.GetAsync<List<PortalReportItem>>($"/api/v1/portal/reports?patientId={kept.Id}");
        onPortal.Select(r => (r.Kind, r.Id)).ShouldBe([(DiagnosticKind.Laboratory, crpReport), (DiagnosticKind.Radiology, xray), (DiagnosticKind.Cardiology, ecg)], ignoreOrder: true);
        onPortal.ShouldAllBe(r => r.PatientId == kept.Id);
        var report = await portal.GetAsync<LabReportView>($"/api/v1/portal/reports/lab/{crpReport}");
        (report.Patient.Id, report.Patient.Uhid).ShouldBe((kept.Id, duplicate.Uhid));

        // The DPDP data summary counts them with the patient's own (whose order has its report still a draft).
        var tests = (await portal.GetAsync<DataSummary>($"/api/v1/portal/privacy/summary?patientId={kept.Id}")).Categories.Single(c => c.Key == "tests")
            .Items.ToDictionary(i => i.Key, i => i.Count);
        (tests["diagnostics.lab_orders"], tests["diagnostics.lab_reports"]).ShouldBe((2, 2));
        (tests["diagnostics.imaging_studies"], tests["diagnostics.radiology_reports"]).ShouldBe((1, 1));
        (tests["diagnostics.cardiology_studies"], tests["diagnostics.cardiology_reports"]).ShouldBe((1, 1));

        // New work goes to the record kept: the duplicate takes no order.
        using (var refused = await lab.SendRawAsync(HttpMethod.Post, "/api/v1/lab/orders", Order(duplicate.Id, crpTest)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await CodeAsync(refused)).ShouldBe("patient.merged");
        }

        // Once the duplicate is restricted (VIP), the doctor and medical records, who may open the record kept but not the
        // duplicate, no longer see its records there. Whoever may open restricted records still does, and so does the patient.
        await SetVipAsync(duplicate.Id);
        (await LabOrdersAsync(doctor, kept.Id)).ShouldBe([keptOrder]);
        (await HistoryAsync(doctor, kept.Id)).ShouldBeEmpty();
        (await StudiesAsync(doctor, kept.Id)).ShouldBeEmpty();
        (await HeartTestsAsync(doctor, kept.Id)).ShouldBeEmpty();
        (await DocumentsAsync(mrd, request)).ShouldBeEmpty();
        var superAdmin = await server.SignInAsync(HospitalServer.Users.Admin);
        (await LabOrdersAsync(superAdmin, kept.Id)).ShouldBe([keptOrder, crp.Id], ignoreOrder: true);
        (await StudiesAsync(superAdmin, kept.Id)).ShouldBe([xray]);
        (await HeartTestsAsync(superAdmin, kept.Id)).ShouldBe([ecg]);
        (await portal.GetAsync<List<PortalReportItem>>($"/api/v1/portal/reports?patientId={kept.Id}")).Count.ShouldBe(3);
    }

    [Fact]
    public async Task Diagnostics_04_the_delta_check_of_the_record_kept_compares_with_the_results_kept_under_its_merged_duplicate()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var mrd = await server.SignInAsync(HospitalServer.Users.MrdOfficer);
        var (kept, _) = await RegisterAsync();
        var (duplicate, _) = await RegisterAsync();

        // A CRP of 3.2 was resulted and released under the duplicate's UHID, which is merged into the record kept.
        var earlier = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-CRP", duplicate.Id);
        await ReleaseAsync((await LabVerificationTests.EnterAsync(lab, earlier, new Dictionary<string, string> { ["LAB-CRP"] = "3.2" })).ShouldHaveSingleItem());
        await MakerChecker.MergeAsync(mrd, await server.SignInAsync(HospitalServer.Users.MrdVerifier), duplicate.Id, kept.Id, "Registered twice at the desk");

        // A CRP of 90 on the record kept is far from it: the delta check holds it, as it would under one UHID.
        var later = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-CRP", kept.Id);
        var line = (await LabVerificationTests.EnterAsync(lab, later, new Dictionary<string, string> { ["LAB-CRP"] = "90" })).ShouldHaveSingleItem();

        (line.PreviousValue, line.DeltaExceeded).ShouldBe((3.2m, true));
    }

    private static CreateLabOrderRequest Order(Guid patientId, Guid testId) =>
        new(patientId, null, [testId], OrderPriority.Routine, LabOrderSource.WalkIn, null, null, null);

    /// <summary>The pathologist verifies the result as the result sheet showed it (its version), and releases it.</summary>
    [Fact]
    public async Task A_value_far_from_one_kept_under_the_merged_duplicate_fails_the_delta_check()
    {
        // The delta check read only the record's own history, so a wrong-patient tube passed it when the patient's earlier
        // values were all under the merged duplicate's UHID (diagnostics-04, review of 4 December 2026).
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var mrd = await server.SignInAsync(HospitalServer.Users.MrdOfficer);
        var (kept, _) = await RegisterAsync();
        var (duplicate, _) = await RegisterAsync();
        var earlier = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-CRP", duplicate.Id);
        await ReleaseAsync((await LabVerificationTests.EnterAsync(lab, earlier, new Dictionary<string, string> { ["LAB-CRP"] = "3.2" })).ShouldHaveSingleItem());
        await MakerChecker.MergeAsync(mrd, await server.SignInAsync(HospitalServer.Users.MrdVerifier), duplicate.Id, kept.Id, "Registered twice at the desk");

        var now = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-CRP", kept.Id);
        var entered = (await LabVerificationTests.EnterAsync(lab, now, new Dictionary<string, string> { ["LAB-CRP"] = "96" })).ShouldHaveSingleItem();

        entered.DeltaExceeded.ShouldBeTrue();
        entered.DeltaPercent.ShouldNotBeNull().ShouldBeGreaterThan(50m);
    }

    [Fact]
    public async Task A_results_previous_value_is_found_however_much_newer_history_another_patient_in_the_batch_has()
    {
        // The history of a batch was capped at 1000 rows before it was grouped, so a patient whose earlier value was older than
        // another patient's thousand lost it, and passed the delta check (diagnostics-05, review of 4 December 2026).
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var (first, _) = await RegisterAsync();
        var (busy, _) = await RegisterAsync();
        var earlier = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-CRP", first.Id);
        await ReleaseAsync((await LabVerificationTests.EnterAsync(lab, earlier, new Dictionary<string, string> { ["LAB-CRP"] = "3.2" })).ShouldHaveSingleItem());
        var theirs = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-CRP", busy.Id);
        var busyLine = (await LabVerificationTests.EnterAsync(lab, theirs, new Dictionary<string, string> { ["LAB-CRP"] = "3.0" })).ShouldHaveSingleItem();
        await ReleaseAsync(busyLine);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            // A thousand more of the other patient's, all newer than the first patient's.
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Database.ExecuteSqlAsync($"""
                CREATE TEMP TABLE busy_history AS SELECT r.* FROM diagnostics.lab_results r CROSS JOIN generate_series(1, 1000) WHERE r.id = {busyLine.ResultId};
                UPDATE busy_history SET id = gen_random_uuid(), verified_at = now();
                INSERT INTO diagnostics.lab_results SELECT * FROM busy_history;
                DROP TABLE busy_history;
                """, TestContext.Current.CancellationToken);
        }

        // Both patients' next tubes are entered in one batch.
        var mine = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-CRP", first.Id);
        var next = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-CRP", busy.Id);
        var mineId = (await lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{mine.Id}/results")).Lines.ShouldHaveSingleItem().ResultId;
        var nextId = (await lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{next.Id}/results")).Lines.ShouldHaveSingleItem().ResultId;
        var entered = await lab.PostAsync<List<ResultSheetLine>>("/api/v1/lab/results", new EnterResultsRequest(
            [new ResultEntry(mineId, "96", null, null, null, null), new ResultEntry(nextId, "3.1", null, null, null, null)]));

        entered.Single(l => l.ResultId == mineId).DeltaExceeded.ShouldBeTrue();
        entered.Single(l => l.ResultId == nextId).DeltaExceeded.ShouldBeFalse();
    }

    private async Task ReleaseAsync(ResultSheetLine line)
    {
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        (await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify", new VerifyResultsRequest([line.AsSeen()], null, null, Release: true)))
            .ReleasedItemIds.ShouldHaveSingleItem();
    }

    /// <summary>A chest X-ray of the patient, reported, signed off and released: its study's id.</summary>
    private async Task<Guid> ReleasedChestXrayAsync(Guid facilityId, Guid patientId)
    {
        var report = await AbdmExportTests.ChestXrayAsync(server, facilityId, patientId);
        var study = Guid.Empty;
        await AbdmExportTests.RadiologyAsync(server, report, (r, s, now) =>
        {
            study = s.Id;
            return AbdmExportTests.SignOff(r, s, null, now);
        });
        await AbdmExportTests.RadiologyAsync(server, report, (r, s, now) => r.Release(s, null, now));
        return study;
    }

    /// <summary>
    /// A resting ECG of the patient, recorded twenty minutes ago with its tracing, reported, signed off and released: its
    /// study's id. The steps are taken through the domain's own rules, as the ABDM export's tests take them.
    /// </summary>
    private async Task<Guid> ReleasedEcgAsync(Guid facilityId, Guid patientId)
    {
        var now = DateTimeOffset.UtcNow;
        var study = new CardiologyStudy
        {
            FacilityId = facilityId,
            PatientId = patientId,
            AccessionNumber = "NHCD" + Digits(7),
            ServiceCode = "CARD-ECG",
            StudyName = "ECG 12 lead",
            StudyType = CardiologyStudyType.Ecg,
            Priority = OrderPriority.Routine,
            OrderedAt = now.AddMinutes(-40),
            Status = CardiologyStudyStatus.Ordered,
        };
        study.Start(null, "ECG cart 1", now.AddMinutes(-25)).IsSuccess.ShouldBeTrue();
        study.AttachFiles([Guid.CreateVersion7()]).IsSuccess.ShouldBeTrue();
        study.Complete(null, null, now.AddMinutes(-20)).IsSuccess.ShouldBeTrue();
        var report = new CardiologyReport { FacilityId = facilityId, CardiologyStudyId = study.Id, PatientId = patientId, StudyType = study.StudyType };
        report.Save(new CardiologyReportContent(
            new EcgFindings { HeartRate = 78, Rhythm = "Sinus rhythm", PrInterval = 160, QrsDuration = 88, QtcInterval = 420, Interpretation = "Normal ECG" },
            null, null, null, null, "Normal sinus rhythm. No ST-T changes.", null, IsCriticalFinding: false, CriticalFindingNote: null)).IsSuccess.ShouldBeTrue();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            db.AddRange(study, report);
            await db.SaveChangesAsync(Ct);
        }

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var saved = await db.Set<CardiologyReport>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).SingleAsync(r => r.Id == report.Id, Ct);
            var savedStudy = await db.Set<CardiologyStudy>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).SingleAsync(s => s.Id == study.Id, Ct);
            savedStudy.MarkVerified(DateTimeOffset.UtcNow);
            saved.Verify(null, DateTimeOffset.UtcNow).IsSuccess.ShouldBeTrue();
            saved.Release(savedStudy, null, DateTimeOffset.UtcNow).IsSuccess.ShouldBeTrue();
            await db.SaveChangesAsync(Ct);
        }

        return study.Id;
    }

    private static async Task<List<Guid>> LabOrdersAsync(ApiClient api, Guid patientId) =>
        [.. (await api.GetAsync<PagedResult<LabOrderListItem>>($"/api/v1/lab/orders?patientId={patientId}")).Items.Select(o => o.Id)];

    /// <summary>The results on the patient's cumulative report.</summary>
    private static async Task<List<Guid>> HistoryAsync(ApiClient api, Guid patientId) =>
        [.. (await api.GetAsync<List<PatientLabHistory>>($"/api/v1/lab/patients/{patientId}/history")).SelectMany(h => h.Points).Select(p => p.ResultId)];

    private static async Task<List<Guid>> StudiesAsync(ApiClient api, Guid patientId) =>
        [.. (await api.GetAsync<PagedResult<ImagingStudyListItem>>($"/api/v1/radiology/studies?patientId={patientId}")).Items.Select(s => s.Id)];

    private static async Task<List<Guid>> HeartTestsAsync(ApiClient api, Guid patientId) =>
        [.. (await api.GetAsync<PagedResult<CardiologyStudyListItem>>($"/api/v1/cardiology/studies?patientId={patientId}")).Items.Select(s => s.Id)];

    /// <summary>This module's documents a copy of the request can hold.</summary>
    private static async Task<List<(string Kind, Guid Id)>> DocumentsAsync(ApiClient mrd, Guid request) =>
        [.. (await mrd.GetAsync<List<RecordDocumentEntry>>($"{Requests}/{request}/documents"))
            .Where(d => d.Kind.StartsWith("diagnostics.", StringComparison.Ordinal)).Select(d => (d.Kind, d.Id))];

    /// <summary>Issues a copy of the request with the document, its PDF made by the test renderer (<see cref="TestPdfRenderer"/>).</summary>
    private static Task<HttpResponseMessage> IssueAsync(ApiClient mrd, Guid request, RecordCopyDocument document)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, $"{Requests}/{request}/issue")
        {
            Content = JsonContent.Create(new IssueRecordRequest(null, [document]), options: ApiClient.Json),
        };
        message.Headers.Add(TestPdfRenderer.Header, TestPdfRenderer.Made);
        return mrd.Http.SendAsync(message, Ct);
    }

    private async Task SetVipAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>().IgnoreQueryFilters()
            .Where(p => p.Id == patientId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsVip, true), Ct);
    }

    private async Task<(PatientCreated Patient, string Phone)> RegisterAsync()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var phone = "9" + Digits(9);
        var patient = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Iqbal"), MiddleName: null, LastName: "Merged" + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1965, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
        return (patient, phone);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(Ct)).TryGetProperty("code", out var code) ? code.GetString() : null;

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
