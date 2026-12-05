using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Privacy;
using HyFib.HealthCare360.Modules.Privacy.Domain;
using HyFib.HealthCare360.Modules.Privacy.Features.Breaches;
using HyFib.HealthCare360.Modules.Privacy.Features.Requests;
using HyFib.HealthCare360.Modules.Privacy.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Files;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The restricted-record rules reach the places that were missed: a patient's documents list, attaching and removing, and
/// the data summary follow the chart's rule for sensitive categories (HIV, mental health, MTP, sexual violence) and
/// break-the-glass, as the file itself does, with a refusal that names no category and no role; the Documents tab's upload is refused before it
/// is stored for a patient whose documents the user may not open (other categories are not checked); and a restricted (VIP) patient's name shows as initials
/// in the visitor passes, the privacy-request register (and a request's detail), the breach register and the erasure holds
/// to users who may not open the record, a patient merged into a restricted record (however long the chain) included.
/// </summary>
public sealed class RestrictedNamesAndDocumentsTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_hiv_report_is_not_listed_attached_removed_or_downloaded_by_the_desk_and_opens_to_a_doctor_who_holds_the_category()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Hema", "Sensitive" + Letters(8), isVip: false);
        var documents = $"/api/v1/patients/{patient.Id}/documents";
        var fileId = await PatientDocumentTests.UploadAsync(admin, patient.Id);
        await admin.PostAsync(documents, new AttachDocumentRequest(fileId, PatientDocumentType.ExternalReport, "HIV reactive report", null, "ICTC", null));
        var categories = $"/api/v1/patients/{patient.Id}/sensitive-categories";
        var before = await admin.GetAsync<SensitiveCategoriesDto>(categories);
        await admin.PutAsync<SensitiveCategoriesDto>(categories, new SetSensitiveCategoriesRequest([SensitiveCategory.Hiv], "HIV reactive at the ICTC", before.Version));

        // The desk sees nothing of the document, not its name, type or date, and cannot fetch the file. It is told only that the
        // record is restricted, not the category, and that it cannot break the glass.
        using (var list = await frontOffice.SendRawAsync(HttpMethod.Get, documents))
        {
            list.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            var body = await list.Content.ReadAsStringAsync(Ct);
            body.ShouldContain("patient.restricted");
            body.ShouldNotContain("HIV");
            body.ShouldContain("\"breakGlassAvailable\":false");
            body.ShouldContain(PatientAccessGuard.RestrictedMessage);
            ShouldNameNoCategoryOrRole(body);
            body.ShouldNotContain("break-the-glass", Case.Insensitive);
        }

        foreach (var path in new[] { $"/api/v1/files/{fileId}", $"/api/v1/files/{fileId}/meta" })
        {
            using var file = await frontOffice.SendRawAsync(HttpMethod.Get, path);
            file.StatusCode.ShouldBe(HttpStatusCode.Forbidden, path);
            var body = await file.Content.ReadAsStringAsync(Ct);
            body.ShouldNotContain("HIV", customMessage: path);
        }

        // Attaching a document follows the same rule, and removing one.
        var second = await PatientDocumentTests.UploadAsync(admin, patient.Id);
        using (var attach = await frontOffice.SendRawAsync(HttpMethod.Post, documents,
                   new AttachDocumentRequest(second, PatientDocumentType.ExternalReport, "Another report", null, null, null)))
        {
            attach.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await attach.Content.ReadAsStringAsync(Ct)).ShouldNotContain("HIV");
        }

        // Uploading a file for the patient is refused before anything is stored.
        var storedBefore = await StoredFilesAsync(patient.Id);
        using (var form = new MultipartFormDataContent())
        {
            var bytes = new ByteArrayContent("%PDF-1.7\n%%EOF"u8.ToArray());
            bytes.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
            form.Add(bytes, "file", "report.pdf");
            form.Add(new StringContent("patient-document"), "category");
            form.Add(new StringContent(patient.Id.ToString()), "patientId");
            using var upload = await frontOffice.Http.PostAsync("/api/v1/files", form, Ct);
            upload.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            var body = await upload.Content.ReadAsStringAsync(Ct);
            body.ShouldContain("patient.restricted");
            ShouldNameNoCategoryOrRole(body);
        }

        (await StoredFilesAsync(patient.Id)).ShouldBe(storedBefore);

        var listed = (await admin.GetAsync<List<PatientDocumentDto>>(documents)).ShouldHaveSingleItem();
        using (var remove = await frontOffice.SendRawAsync(HttpMethod.Delete, $"/api/v1/patients/documents/{listed.Id}"))
        {
            remove.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await remove.Content.ReadAsStringAsync(Ct)).ShouldNotContain("HIV");
        }

        // A doctor holds the HIV category by default.
        (await doctor.GetAsync<List<PatientDocumentDto>>(documents)).ShouldHaveSingleItem().Title.ShouldBe("HIV reactive report");
        using (var download = await doctor.SendRawAsync(HttpMethod.Get, $"/api/v1/files/{fileId}"))
        {
            download.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task A_doctor_without_the_category_is_refused_the_documents_and_opens_them_by_breaking_the_glass_audited_as_critical()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Kala", "Termination" + Letters(8), isVip: false);
        var documents = $"/api/v1/patients/{patient.Id}/documents";
        var fileId = await PatientDocumentTests.UploadAsync(admin, patient.Id);
        await admin.PostAsync(documents, new AttachDocumentRequest(fileId, PatientDocumentType.ExternalReport, "MTP certificate", null, null, null));
        var categories = $"/api/v1/patients/{patient.Id}/sensitive-categories";
        var before = await admin.GetAsync<SensitiveCategoriesDto>(categories);
        await admin.PutAsync<SensitiveCategoriesDto>(categories, new SetSensitiveCategoriesRequest([SensitiveCategory.Mtp], "MTP certified", before.Version));

        // Doctors and nurses do not hold the MTP category by default, but they may break the glass: the refusal says so, and
        // does not name the category.
        using (var refused = await doctor.SendRawAsync(HttpMethod.Get, documents))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            var body = await refused.Content.ReadAsStringAsync(Ct);
            body.ShouldContain("patient.restricted");
            body.ShouldContain("\"breakGlassAvailable\":true");
            body.ShouldNotContain("MTP");
            body.ShouldNotContain("termination", Case.Insensitive);
            body.ShouldNotContain("MTP certificate");
            body.ShouldContain(PatientAccessGuard.RestrictedMessage);
            ShouldNameNoCategoryOrRole(body);
        }

        // The front office may not break the glass at all.
        using (var desk = await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/patients/{patient.Id}/break-glass", new BreakGlassRequest("Collapsed at the desk, needed now")))
        {
            desk.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        await doctor.PostAsync<BreakGlassGrant>($"/api/v1/patients/{patient.Id}/break-glass", new BreakGlassRequest("Collapsed in casualty, the certificate is needed now"));
        (await doctor.GetAsync<List<PatientDocumentDto>>(documents)).ShouldHaveSingleItem().Title.ShouldBe("MTP certificate");
        using (var download = await doctor.SendRawAsync(HttpMethod.Get, $"/api/v1/files/{fileId}"))
        {
            download.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var auditor = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var entry = (await auditor.GetAsync<PagedResult<AuditEventDto>>($"/api/v1/admin/audit?patientId={patient.Id}&action=patient.break_glass")).Items.ShouldHaveSingleItem();
        (entry.Severity, entry.UserName).ShouldBe((AuditSeverity.Critical, HospitalServer.Users.Doctor));
    }

    [Fact]
    public async Task A_visitor_pass_shows_a_vip_patient_as_initials_unless_the_user_may_open_the_record()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lastName = "Passed" + Letters(8);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", lastName, isVip: true);
        var visitor = "Visitor" + Letters(6);
        await frontOffice.PostAsync("/api/v1/front-office/visitor-passes", new IssueVisitorPassRequest(
            patient.Id, visitor, null, "Son", null, null, "Visit", null, false, 2));

        var masked = (await frontOffice.GetAsync<PagedResult<VisitorPassDto>>($"/api/v1/front-office/visitor-passes?search={visitor}")).Items.ShouldHaveSingleItem();
        masked.PatientName.ShouldBe($"R. {char.ToUpperInvariant(lastName[0])}. (restricted)");
        masked.PatientUhid.ShouldBe(patient.Uhid);

        var shown = (await admin.GetAsync<PagedResult<VisitorPassDto>>($"/api/v1/front-office/visitor-passes?search={visitor}")).Items.ShouldHaveSingleItem();
        shown.PatientName.ShouldBe(patient.FullName);
    }

    [Fact]
    public async Task The_privacy_request_register_shows_a_vip_principal_as_initials_unless_the_user_may_open_the_record()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var mrd = await server.SignInAsync(HospitalServer.Users.MrdOfficer);
        var lastName = "Register" + Letters(8);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", lastName, isVip: true);
        var created = await admin.PostAsync<JsonElement>("/api/v1/privacy/requests", new CreateDataRequestRequest(
            DataRequestType.Access, DataRequestChannel.FrontDesk, patient.Id, null, null, null, RequesterRelation.Self, null, "Wants a copy of the record", null, null, null));
        var number = created.GetProperty("requestNumber").GetString();
        var path = $"/api/v1/privacy/requests?search={number}";

        var masked = (await mrd.GetAsync<PagedResult<DataRequestListItem>>(path)).Items.ShouldHaveSingleItem();
        masked.PrincipalName.ShouldBe($"R. {char.ToUpperInvariant(lastName[0])}. (restricted)");
        masked.Uhid.ShouldBe(patient.Uhid);

        (await admin.GetAsync<PagedResult<DataRequestListItem>>(path)).Items.ShouldHaveSingleItem().PrincipalName.ShouldBe(patient.FullName);
    }

    [Fact]
    public async Task A_vip_principals_privacy_request_is_acted_on_only_by_those_who_may_open_the_record()
    {
        // Only Get, the summary and erasure checked the record; starting, verifying, assigning, noting, deciding corrections and
        // closing the request did not (authz-privacy-03, review of 4 December 2026).
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var mrd = await server.SignInAsync(HospitalServer.Users.MrdOfficer);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", "Acted" + Letters(8), isVip: true);
        var created = await admin.PostAsync<JsonElement>("/api/v1/privacy/requests", new CreateDataRequestRequest(
            DataRequestType.Access, DataRequestChannel.FrontDesk, patient.Id, null, null, null, RequesterRelation.Self, null, "Wants a copy of the record", null, null, null));
        var path = $"/api/v1/privacy/requests/{created.GetProperty("id").GetGuid()}";

        foreach (var (action, body) in new (string, object?)[]
                 {
                     ("start", null),
                     ("verify", new VerifyIdentityRequest(IdentityCheck.PhotoId, "Aadhaar seen")),
                     ("assign", new AssignDataRequestRequest(null)),
                     ("notes", new DataRequestNoteRequest("Called the patient")),
                     ("corrections", new DecideCorrectionsRequest([new CorrectionDecisionInput(0, CorrectionDecision.Accepted, null)])),
                     ("close", new CloseDataRequestRequest(DataRequestStatus.Declined, "Not the principal")),
                 })
        {
            (await TheatreCases.RefusalAsync(mrd, HttpMethod.Post, $"{path}/{action}", body)).Status.ShouldBe(HttpStatusCode.Forbidden, action);
        }

        await admin.PostAsync($"{path}/start");
    }

    [Fact]
    public async Task The_breach_register_shows_a_vip_patient_as_initials_unless_the_user_may_open_the_record()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var quality = await server.SignInAsync(HospitalServer.Users.QualityManager);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lastName = "Breached" + Letters(8);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", lastName, isVip: true);
        var aware = DateTimeOffset.UtcNow.AddHours(-3);
        var breach = await admin.PostAsync<BreachCreated>("/api/v1/privacy/breaches", new SaveBreachRequest(
            "Discharge summary e-mailed to the wrong address", "A discharge summary was e-mailed to another patient.", aware, aware.AddHours(-1), null,
            [BreachNature.Confidentiality], "Ward e-mail", [BreachDataCategory.Health], 1, null, null, null, null, null, null, null, null));
        var path = $"/api/v1/privacy/breaches/{breach.Id}";
        await admin.PostAsync<AddAffectedResult>($"{path}/affected", new AddAffectedRequest([patient.Id], null));
        var initials = $"R. {char.ToUpperInvariant(lastName[0])}. (restricted)";

        // The list: initials for the quality manager, the UHID and the masked phone stay; the administrator sees the name.
        var masked = (await quality.GetAsync<PagedResult<AffectedPatientItem>>($"{path}/affected")).Items.ShouldHaveSingleItem();
        (masked.FullName, masked.Uhid).ShouldBe((initials, patient.Uhid));
        (await admin.GetAsync<PagedResult<AffectedPatientItem>>($"{path}/affected")).Items.ShouldHaveSingleItem().FullName.ShouldBe(patient.FullName);

        // The request to take the patient off the list, which the Data Protection Officer reads, never carries the name.
        using var asked = await quality.SendRawAsync(HttpMethod.Post, $"{path}/affected/remove", new RemoveAffectedRequest([patient.Id], "Listed by mistake"));
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var body = await asked.Content.ReadAsStringAsync(Ct);
        body.ShouldContain(patient.Uhid);
        body.ShouldNotContain(lastName);

        // Whoever asks: a removal asked for by the hospital administrator, who sees the name in the list, carries only initials and the UHID
        // too. It is asked on a breach of its own, as a second request of the same kind for one breach waits for the first.
        var second = await admin.PostAsync<BreachCreated>("/api/v1/privacy/breaches", new SaveBreachRequest(
            "Discharge summary e-mailed to the wrong address, again", "A discharge summary was e-mailed to another patient.", aware, aware.AddHours(-1), null,
            [BreachNature.Confidentiality], "Ward e-mail", [BreachDataCategory.Health], 1, null, null, null, null, null, null, null, null));
        var secondPath = $"/api/v1/privacy/breaches/{second.Id}";
        await admin.PostAsync<AddAffectedResult>($"{secondPath}/affected", new AddAffectedRequest([patient.Id], null));
        using var askedByAdmin = await admin.SendRawAsync(HttpMethod.Post, $"{secondPath}/affected/remove", new RemoveAffectedRequest([patient.Id], "Listed by mistake, again"));
        askedByAdmin.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var adminBody = await askedByAdmin.Content.ReadAsStringAsync(Ct);
        adminBody.ShouldContain(patient.Uhid);
        adminBody.ShouldNotContain(lastName);

        // And what the approval stored, as the inbox reads it back.
        var approvalId = JsonDocument.Parse(adminBody).RootElement.GetProperty("id").GetGuid();
        var stored = await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{approvalId}");
        var storedText = stored.Summary + " " + string.Join(" ", stored.Details.Select(d => d.Label + " " + d.Value)) + " " + stored.Reason;
        storedText.ShouldContain(patient.Uhid);
        storedText.ShouldNotContain(lastName);
    }

    [Fact]
    public async Task A_lab_technician_and_the_insurance_desk_still_upload_files_of_other_categories_for_a_patient_in_the_hiv_category()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Hema", "Outsourced" + Letters(8), isVip: false);
        var categories = $"/api/v1/patients/{patient.Id}/sensitive-categories";
        var before = await admin.GetAsync<SensitiveCategoriesDto>(categories);
        await admin.PutAsync<SensitiveCategoriesDto>(categories, new SetSensitiveCategoriesRequest([SensitiveCategory.Hiv], "HIV reactive at the ICTC", before.Version));

        // Only the Documents tab's upload follows the chart rule: the lab's outsourced report and the claim attachment do not.
        foreach (var (user, category) in new[] { (HospitalServer.Users.Lab, "lab-report"), (HospitalServer.Users.InsuranceDesk, "insurance") })
        {
            var client = await server.SignInAsync(user);
            using var form = new MultipartFormDataContent();
            var bytes = new ByteArrayContent("%PDF-1.7\n%%EOF"u8.ToArray());
            bytes.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
            form.Add(bytes, "file", "outside.pdf");
            form.Add(new StringContent(category), "category");
            form.Add(new StringContent(patient.Id.ToString()), "patientId");
            using var upload = await client.Http.PostAsync("/api/v1/files", form, Ct);
            upload.StatusCode.ShouldBe(HttpStatusCode.Created, user + ": " + await upload.Content.ReadAsStringAsync(Ct));
        }

        // The same user's Documents-tab upload is refused.
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        using var tab = new MultipartFormDataContent();
        var tabBytes = new ByteArrayContent("%PDF-1.7\n%%EOF"u8.ToArray());
        tabBytes.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        tab.Add(tabBytes, "file", "outside.pdf");
        tab.Add(new StringContent("patient-document"), "category");
        tab.Add(new StringContent(patient.Id.ToString()), "patientId");
        using var refused = await lab.Http.PostAsync("/api/v1/files", tab, Ct);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("patient.restricted");
    }

    [Fact]
    public async Task The_erasure_holds_of_the_retention_review_show_a_vip_principal_as_initials_unless_the_user_may_open_the_record()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lastName = "Held" + Letters(8);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", lastName, isVip: true);
        var created = await admin.PostAsync<JsonElement>("/api/v1/privacy/requests", new CreateDataRequestRequest(
            DataRequestType.Erasure, DataRequestChannel.FrontDesk, patient.Id, null, null, null, RequesterRelation.Self, null, "Wants the data erased", null, null, null));
        var requestId = created.GetProperty("id").GetGuid();
        var number = created.GetProperty("requestNumber").GetString();

        // The law keeps the rest for three years: the request is completed with a hold.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();
            var request = await db.Set<DataRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).SingleAsync(r => r.Id == requestId, Ct);
            request.VerifyIdentity(IdentityCheck.PhotoId, null, null, time.GetUtcNow()).IsSuccess.ShouldBeTrue();
            request.RecordErasure(["contacts"], "Contact details erased", time.Today().AddYears(3), false, null, time.GetUtcNow()).IsSuccess.ShouldBeTrue();
            request.Close(DataRequestStatus.PartlyCompleted, "The clinical record is kept by law.", null, null, time.GetUtcNow()).IsSuccess.ShouldBeTrue();
            await db.SaveChangesAsync(Ct);
        }

        // A user who may run the retention review but may not open restricted records.
        var suffix = Letters(8).ToLowerInvariant();
        var role = await server.CreateRoleAsync(await server.SignInAsync(HospitalServer.Users.Admin), new SaveRoleRequest(
            "IT retention reviewer " + suffix, "Reviews what retention holds (tests)", [PrivacyPermissions.RetentionManage], Version: null));
        await server.CreateStaffAccountAsync("it-retention-" + suffix, role.Name);
        var reviewer = await server.SignInAsync("it-retention-" + suffix);

        var masked = (await reviewer.GetAsync<RetentionReview>("/api/v1/privacy/retention/review")).ErasureHolds.Single(h => h.RequestNumber == number);
        masked.PrincipalName.ShouldBe($"R. {char.ToUpperInvariant(lastName[0])}. (restricted)");
        (await admin.GetAsync<RetentionReview>("/api/v1/privacy/retention/review")).ErasureHolds.Single(h => h.RequestNumber == number)
            .PrincipalName.ShouldBe(patient.FullName);
    }

    [Fact]
    public async Task A_pass_and_a_request_of_a_patient_merged_into_a_vip_record_are_masked_by_the_record_kept()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var mrd = await server.SignInAsync(HospitalServer.Users.MrdOfficer);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var lastName = "Duplicate" + Letters(8);
        var kept = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", "Kept" + Letters(8), isVip: true);
        var duplicate = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", lastName, isVip: false);
        var visitor = "Visitor" + Letters(6);
        await frontOffice.PostAsync("/api/v1/front-office/visitor-passes", new IssueVisitorPassRequest(
            duplicate.Id, visitor, null, "Son", null, null, "Visit", null, false, 2));
        var created = await admin.PostAsync<JsonElement>("/api/v1/privacy/requests", new CreateDataRequestRequest(
            DataRequestType.Access, DataRequestChannel.FrontDesk, duplicate.Id, null, null, null, RequesterRelation.Self, null, "Wants a copy of the record", null, null, null));
        var number = created.GetProperty("requestNumber").GetString();
        var requestId = created.GetProperty("id").GetGuid();
        var fileId = await PatientDocumentTests.UploadAsync(admin, duplicate.Id);

        // The merge (done here as the data change it is) leaves the pass, the request and the file pointing at the duplicate.
        await MergeAsync(duplicate.Id, kept.Id);

        var initials = $"R. {char.ToUpperInvariant(lastName[0])}. (restricted)";
        (await frontOffice.GetAsync<PagedResult<VisitorPassDto>>($"/api/v1/front-office/visitor-passes?search={visitor}")).Items.ShouldHaveSingleItem()
            .PatientName.ShouldBe(initials);
        (await mrd.GetAsync<PagedResult<DataRequestListItem>>($"/api/v1/privacy/requests?search={number}")).Items.ShouldHaveSingleItem()
            .PrincipalName.ShouldBe(initials);
        (await admin.GetAsync<PagedResult<VisitorPassDto>>($"/api/v1/front-office/visitor-passes?search={visitor}")).Items.ShouldHaveSingleItem()
            .PatientName.ShouldBe(duplicate.FullName);

        // The request's detail and its data summary are judged by the record kept too, not one click past the masked list.
        foreach (var path in new[] { $"/api/v1/privacy/requests/{requestId}", $"/api/v1/privacy/requests/{requestId}/summary" })
        {
            using var refused = await mrd.SendRawAsync(HttpMethod.Get, path);
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, path);
            var body = await refused.Content.ReadAsStringAsync(Ct);
            body.ShouldContain("patient.restricted");
            body.ShouldContain(PatientAccessGuard.RestrictedMessage, customMessage: path);
            body.ShouldNotContain("break-the-glass", Case.Insensitive, path);
            body.ShouldNotContain(lastName, customMessage: path);
        }

        using (var opened = await admin.SendRawAsync(HttpMethod.Get, $"/api/v1/privacy/requests/{requestId}"))
        {
            opened.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // A stored file of the duplicate is guarded as the record kept.
        using var file = await doctor.SendRawAsync(HttpMethod.Get, $"/api/v1/files/{fileId}");
        file.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await file.Content.ReadAsStringAsync(Ct)).ShouldContain("patient.restricted");
    }

    [Fact]
    public async Task The_documents_of_a_patient_merged_into_a_vip_record_are_listed_added_and_removed_by_the_record_kept()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var kept = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", "Kept" + Letters(8), isVip: true);
        var duplicate = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", "Duplicate" + Letters(8), isVip: false);
        var documents = $"/api/v1/patients/{duplicate.Id}/documents";
        var fileId = await PatientDocumentTests.UploadAsync(admin, duplicate.Id);
        await admin.PostAsync(documents, new AttachDocumentRequest(fileId, PatientDocumentType.ExternalReport, "Discharge summary from Madurai", null, null, null));
        var documentId = (await doctor.GetAsync<List<PatientDocumentDto>>(documents)).ShouldHaveSingleItem().Id;

        // Merged into the VIP record, the duplicate's documents follow its rule: the doctor, who has not broken the glass on
        // it, neither lists them, nor adds one, nor removes one through the duplicate's id.
        await MergeAsync(duplicate.Id, kept.Id);
        var another = await PatientDocumentTests.UploadAsync(doctor, null);
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Get, documents, null),
                     (HttpMethod.Post, documents, new AttachDocumentRequest(another, PatientDocumentType.ExternalReport, "Another report", null, null, null)),
                     (HttpMethod.Delete, $"/api/v1/patients/documents/{documentId}", null),
                 })
        {
            using var refused = await doctor.SendRawAsync(method, path, body);
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path}");
            (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("patient.restricted");
        }

        // Someone who may open the VIP record still sees them, and nothing was added or removed.
        (await admin.GetAsync<List<PatientDocumentDto>>(documents)).ShouldHaveSingleItem().Id.ShouldBe(documentId);
    }

    [Fact]
    public async Task A_patient_merged_into_a_record_that_was_later_merged_into_a_vip_record_is_masked_through_the_whole_chain()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lastName = "Chained" + Letters(8);
        var vip = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", "Kept" + Letters(8), isVip: true);
        var middle = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", "Middle" + Letters(8), isVip: false);
        var first = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", lastName, isVip: false);
        var visitor = "Visitor" + Letters(6);
        await frontOffice.PostAsync("/api/v1/front-office/visitor-passes", new IssueVisitorPassRequest(
            first.Id, visitor, null, "Son", null, null, "Visit", null, false, 2));
        var created = await admin.PostAsync<JsonElement>("/api/v1/privacy/requests", new CreateDataRequestRequest(
            DataRequestType.Access, DataRequestChannel.FrontDesk, first.Id, null, null, null, RequesterRelation.Self, null, "Wants a copy of the record", null, null, null));
        var number = created.GetProperty("requestNumber").GetString();
        var mrd = await server.SignInAsync(HospitalServer.Users.MrdOfficer);

        // First into the middle record, which was not restricted then; the middle record is merged into the VIP one later.
        await MergeAsync(first.Id, middle.Id);
        await MergeAsync(middle.Id, vip.Id);

        var initials = $"R. {char.ToUpperInvariant(lastName[0])}. (restricted)";
        (await frontOffice.GetAsync<PagedResult<VisitorPassDto>>($"/api/v1/front-office/visitor-passes?search={visitor}")).Items.ShouldHaveSingleItem()
            .PatientName.ShouldBe(initials);
        (await mrd.GetAsync<PagedResult<DataRequestListItem>>($"/api/v1/privacy/requests?search={number}")).Items.ShouldHaveSingleItem()
            .PrincipalName.ShouldBe(initials);
    }

    [Fact]
    public async Task The_data_summary_of_a_request_follows_the_chart_rule_for_a_sensitive_category()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var quality = await server.SignInAsync(HospitalServer.Users.QualityManager);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Hema", "Summary" + Letters(8), isVip: false);
        var categories = $"/api/v1/patients/{patient.Id}/sensitive-categories";
        var before = await admin.GetAsync<SensitiveCategoriesDto>(categories);
        await admin.PutAsync<SensitiveCategoriesDto>(categories, new SetSensitiveCategoriesRequest([SensitiveCategory.Hiv], "HIV reactive at the ICTC", before.Version));
        var created = await admin.PostAsync<JsonElement>("/api/v1/privacy/requests", new CreateDataRequestRequest(
            DataRequestType.Access, DataRequestChannel.FrontDesk, patient.Id, null, null, null, RequesterRelation.Self, null, "Wants a copy of the record", null, null, null));
        var summary = $"/api/v1/privacy/requests/{created.GetProperty("id").GetGuid()}/summary";

        using (var refused = await quality.SendRawAsync(HttpMethod.Get, summary))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            var body = await refused.Content.ReadAsStringAsync(Ct);
            body.ShouldContain("patient.restricted");
            body.ShouldNotContain("HIV");
            body.ShouldContain(PatientAccessGuard.RestrictedMessage);
            ShouldNameNoCategoryOrRole(body);
        }

        using var opened = await admin.SendRawAsync(HttpMethod.Get, summary);
        opened.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>The merge, done as the data change it is: the duplicate points to the record kept.</summary>
    private async Task MergeAsync(Guid duplicateId, Guid keptId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>().Where(p => p.Id == duplicateId)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.MergedIntoPatientId, keptId), Ct);
    }

    private async Task<int> StoredFilesAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<StoredFile>().IgnoreQueryFilters()
            .CountAsync(f => f.PatientId == patientId, Ct);
    }

    /// <summary>The neutral refusal names no sensitive category, no document and no role.</summary>
    private static void ShouldNameNoCategoryOrRole(string body)
    {
        using var problem = JsonDocument.Parse(body);
        var message = problem.RootElement.GetProperty("detail").GetString()!;
        foreach (var word in new[] { "HIV", "MTP", "mental", "termination", "violence", "document", "doctor", "nurse", "physician", "clinician", "admin", "role" })
        {
            message.ShouldNotContain(word, Case.Insensitive);
        }
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
