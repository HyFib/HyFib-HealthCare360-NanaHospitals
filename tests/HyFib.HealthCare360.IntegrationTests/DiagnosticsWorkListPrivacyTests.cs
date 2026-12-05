using HyFib.HealthCare360.Integrations.Laboratory;
using HyFib.HealthCare360.Integrations.Laboratory.Astm;
using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Imaging;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabSamples;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Radiology;
using HyFib.HealthCare360.Modules.Diagnostics.Features.UnmatchedResults;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The diagnostics departments' work lists (EHR-07, added at the user's request after the review of 2 December 2026): they
/// named restricted (VIP) patients to everyone in the department, as the bed board, the doctor's worklist, the ward round and
/// the OPD queue do not. A restricted patient the user may not open now reads "Restricted patient", the UHID, the numbers
/// and the test or study kept so the bench still matches the sample; a patient in a sensitive category the user does not
/// hold keeps the name and loses free text the bench does not need; whoever may open the record sees it all; and every list
/// view is recorded, once for a refresh. The statutory Form F register stays complete.
/// </summary>
public sealed class DiagnosticsWorkListPrivacyTests(HospitalServer server)
{
    private const string RestrictedName = "Restricted patient";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_restricted_patient_is_not_named_on_the_department_lists_to_those_who_may_not_open_the_record()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var radiographer = await server.SignInAsync(HospitalServer.Users.Radiographer);
        var cardiologyTechnician = await server.SignInAsync(HospitalServer.Users.CardiologyTechnician);
        var (vip, name) = await RegisterAsync(admin, vip: true);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS", vip.Id);

        // The bench: the tube on the lab worklist, its order on the accession list, and the tube found by its barcode.
        var onBench = (await lab.GetAsync<PagedResult<WorklistItem>>($"/api/v1/lab/worklist?search={tube.Barcode}")).Items.ShouldHaveSingleItem();
        (onBench.PatientName, onBench.IsRestricted, onBench.IsConfidential).ShouldBe((RestrictedName, true, false));
        (onBench.Uhid, onBench.Barcode, onBench.Tests.Count).ShouldBe((vip.Uhid, tube.Barcode, 1), "the bench still matches the sample and the patient by UHID and barcode");

        // The list is recorded as a search of patients is: what was searched for, and whom it showed.
        var listed = await AuditAsync("lab.worklist.searched", $"Searched the lab worklist for \"{tube.Barcode}\"");
        listed.Category.ShouldBe(AuditCategories.PhiAccess);
        listed.Details.ShouldNotBeNull().ShouldContain(vip.Id.ToString());
        var ordered = (await lab.GetAsync<PagedResult<LabOrderListItem>>($"/api/v1/lab/orders?patientId={vip.Id}")).Items.ShouldHaveSingleItem();
        (ordered.PatientName, ordered.IsRestricted, ordered.Uhid).ShouldBe((RestrictedName, true, vip.Uhid));
        var scanned = await lab.GetAsync<SampleLookup>($"/api/v1/lab/samples/by-barcode/{tube.Barcode}");
        (scanned.PatientName, scanned.IsRestricted, scanned.Uhid).ShouldBe((RestrictedName, true, vip.Uhid));

        // Imaging and cardiology lists the same way.
        var xray = await AddStudyAsync(admin, vip.Id);
        var onImaging = (await radiographer.GetAsync<PagedResult<ImagingStudyListItem>>($"/api/v1/radiology/studies?search={xray.Accession}"))
            .Items.ShouldHaveSingleItem();
        (onImaging.PatientName, onImaging.IsRestricted, onImaging.Uhid, onImaging.StudyName).ShouldBe((RestrictedName, true, vip.Uhid, "X-ray chest PA"));
        var ecg = await AddEcgAsync(admin, vip.Id);
        var onCardiology = (await cardiologyTechnician.GetAsync<PagedResult<CardiologyStudyListItem>>($"/api/v1/cardiology/studies?search={ecg}"))
            .Items.ShouldHaveSingleItem();
        (onCardiology.PatientName, onCardiology.IsRestricted, onCardiology.Uhid).ShouldBe((RestrictedName, true, vip.Uhid));

        // Whoever may open restricted records sees the name, as before.
        var seen = (await admin.GetAsync<PagedResult<WorklistItem>>($"/api/v1/lab/worklist?search={tube.Barcode}")).Items.ShouldHaveSingleItem();
        seen.PatientName.ShouldContain(name);
        seen.IsRestricted.ShouldBeFalse();
        (await admin.GetAsync<PagedResult<ImagingStudyListItem>>($"/api/v1/radiology/studies?search={xray.Accession}")).Items.ShouldHaveSingleItem()
            .PatientName.ShouldContain(name);
        (await admin.GetAsync<PagedResult<CardiologyStudyListItem>>($"/api/v1/cardiology/studies?search={ecg}")).Items.ShouldHaveSingleItem()
            .PatientName.ShouldContain(name);

        // The modality worklist's JSON shows the age, not the date of birth, beside "Restricted patient"; the modality gets both.
        var checking = (await radiographer.GetAsync<List<ModalityWorklistCheckItem>>("/api/v1/radiology/worklist/mwl")).Single(i => i.StudyId == xray.Id);
        (checking.PatientName, checking.PatientBirthDate, checking.IsRestricted, checking.PatientId).ShouldBe((RestrictedName, (string?)null, true, vip.Uhid));
        checking.PatientAge.ShouldNotBeNullOrWhiteSpace();
        var opened = (await admin.GetAsync<List<ModalityWorklistCheckItem>>("/api/v1/radiology/worklist/mwl")).Single(i => i.StudyId == xray.Id);
        opened.PatientBirthDate.ShouldNotBeNull().Length.ShouldBe(8, "yyyyMMdd, as the modality gets it");
        opened.IsRestricted.ShouldBeFalse();
        opened.PatientName.ShouldContain(name, Case.Insensitive);
    }

    /// <summary>
    /// The screens fetch their lists again every minute and on every live event: each fetch wrote an access entry, burying the
    /// real ones in the trail. The same view by the same user is recorded once in 15 minutes; a new page or filter is again.
    /// </summary>
    [Fact]
    public async Task A_refresh_of_the_same_list_is_recorded_once_and_another_page_or_filter_again()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS");
        var search = $"/api/v1/lab/worklist?search={tube.Barcode}";
        var summary = $"Searched the lab worklist for \"{tube.Barcode}\"";

        await lab.GetAsync<PagedResult<WorklistItem>>(search);
        await lab.GetAsync<PagedResult<WorklistItem>>(search);
        await lab.GetAsync<PagedResult<WorklistItem>>(search);
        (await AuditCountAsync("lab.worklist.searched", summary)).ShouldBe(1, "two refreshes of the same view record nothing new");

        await lab.GetAsync<PagedResult<WorklistItem>>($"{search}&page=2");
        await lab.GetAsync<PagedResult<WorklistItem>>($"{search}&priority=Routine");
        (await AuditCountAsync("lab.worklist.searched", summary)).ShouldBe(3, "another page, and another filter, are other views");
    }

    [Fact]
    public async Task A_patient_in_a_sensitive_category_keeps_the_name_and_the_finding_and_loses_the_notes_for_those_who_do_not_hold_it()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var (patient, name) = await RegisterAsync(admin, vip: false);
        await PutInCategoryAsync(patient.Id, SensitiveCategory.Hiv);
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-2));
        var call = await AddCriticalCallAsync(admin, patient.Id, day, "CD4 count 45 cells/µL (CriticalLow)", "Told the ART centre's doctor.");

        // The lab technician holds no HIV permission: the register names the patient and keeps the finding, as the patient's
        // result sheet shows it to them; the notes, free text the bench does not need, are left out.
        var shown = await CallAsync(lab, call, day);
        shown.PatientName.ShouldContain(name);
        (shown.Uhid, shown.IsRestricted, shown.IsConfidential).ShouldBe((patient.Uhid, false, true));
        (shown.Finding, shown.Notes).ShouldBe(("CD4 count 45 cells/µL (CriticalLow)", (string?)null));
        (shown.InformedPersonName, shown.ReadBackConfirmed).ShouldBe(("Dr. Meena", true), "who was told, and that it was read back, stay");

        // Whoever may open the record reads the call as before.
        var opened = await CallAsync(admin, call, day);
        (opened.Finding, opened.Notes, opened.IsConfidential).ShouldBe(("CD4 count 45 cells/µL (CriticalLow)", "Told the ART centre's doctor.", false));
    }

    /// <summary>
    /// The unmatched analyser results showed a restricted patient's reading and the analyser's comment to the whole bench
    /// (Codex review of #431): the list hid only the name. Now the reading reads "Restricted record", as the critical call
    /// register's finding does, and the comment goes; the barcode, UHID and channel stay, so the result is still matched.
    /// </summary>
    [Fact]
    public async Task An_unmatched_result_of_a_restricted_patient_shows_no_reading_or_comment_to_those_who_may_not_open_the_record()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var (vip, name) = await RegisterAsync(admin, vip: true);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS", vip.Id);

        // The analyser names another patient for the VIP's tube: its glucose, flagged high and commented on, is kept aside.
        await AnalyserNamesAnotherPatientAsync(tube.Barcode);

        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        (kept.PatientName, kept.IsRestricted, kept.Uhid, kept.SampleBarcode, kept.ChannelCode).ShouldBe((RestrictedName, true, vip.Uhid, tube.Barcode, "GLU"));
        (kept.Value, kept.InstrumentUnit, kept.InstrumentFlags, kept.InstrumentComment)
            .ShouldBe((WorkListPrivacy.RestrictedText, (string?)null, (string?)null, (string?)null));
        kept.Detail.ShouldNotContain(name);

        // Whoever may open restricted records reads it all, as before.
        var seen = (await UnmatchedAsync(admin, tube.Barcode)).ShouldHaveSingleItem();
        (seen.Value, seen.InstrumentUnit, seen.InstrumentFlags, seen.IsRestricted).ShouldBe(("250", "mg/dL", "H", false));
        seen.InstrumentComment.ShouldBe("Repeat on a fresh sample");
    }

    [Fact]
    public async Task Diagnostics_01_the_critical_alert_for_an_unmatched_result_of_a_restricted_patient_names_neither_the_patient_nor_the_reading()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var (vip, name) = await RegisterAsync(admin, vip: true);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS", vip.Id);

        // The analyser names another patient for the VIP's tube and flags glucose HH (critical).
        var other = await LabVerificationTests.RegisterPatientAsync(server);
        var raw = string.Join("\r",
            @"H|\^&|||EM360|||||||P|1", $"P|1|{other.Uhid}", $"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|600|mg/dL||HH||F", "L|1|N");
        var india = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
        var results = AstmMessageMapper.MapResults(AstmRecords.Parse(raw), "EM360", raw, DateTimeOffset.UtcNow, india);
        var instrument = new LabInstrumentSettings { Code = "EM360", Name = "EM360", Protocol = LabProtocol.Astm };
        (await server.Services.GetRequiredService<ILabMessageProcessor>().SubmitResultsAsync(instrument, results, raw, Ct)).Accepted.ShouldBeTrue();

        // The bench technician is alerted (the outbox delivers every two seconds); the alert is the unmatched list's row, so it hides what the list hides.
        UserNotificationDto? alert = null;
        for (var waited = 0; waited < 60 && alert is null; waited++)
        {
            alert = (await lab.GetAsync<PagedResult<UserNotificationDto>>("/api/v1/notifications?pageSize=200")).Items
                .FirstOrDefault(n => n.Title.StartsWith("Critical analyser result to match") && n.Body is { } b && b.Contains(tube.Barcode));
            if (alert is null)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            }
        }

        alert.ShouldNotBeNull("The bench was not alerted at all.");
        alert.Body!.ShouldNotContain(name);
        alert.Body!.ShouldNotContain(vip.Uhid);
        // The reading as a number: "600" is also inside this year's UHIDs (NH26000…), and the alert names the patient the
        // analyser sent, whose record is not restricted.
        alert.Body!.ShouldNotMatch(@"\b600\b");
    }

    [Fact]
    public async Task Diagnostics_02_the_critical_value_alert_to_the_verifiers_does_not_name_a_restricted_patient_or_the_value()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var (vip, name) = await RegisterAsync(admin, vip: true);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-ELECTROLYTES", vip.Id);

        await LabVerificationTests.EnterAsync(admin, tube, new Dictionary<string, string> { ["NA"] = "138", ["K"] = "7.2", ["CL"] = "101", ["HCO3"] = "24" });

        UserNotificationDto? alert = null;
        for (var waited = 0; waited < 60 && alert is null; waited++)
        {
            alert = (await pathologist.GetAsync<PagedResult<UserNotificationDto>>("/api/v1/notifications?pageSize=200")).Items
                .FirstOrDefault(n => n.Title.StartsWith("Critical value awaiting verification") && n.Body is { } b
                    && (b.Contains(name) || b.Contains(vip.Uhid) || b.Contains("Restricted", StringComparison.OrdinalIgnoreCase)));
            if (alert is null)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            }
        }

        alert.ShouldNotBeNull("The pathologist was not alerted at all.");
        alert.Body!.ShouldNotContain(name);
        // Named as the fix of diagnostics-02 names a restricted record to those who may not open it: by UHID alone (2df12b4e).
        alert.Body!.ShouldStartWith($"Restricted patient ({vip.Uhid})");
        alert.Body!.ShouldNotContain("7.2");
    }

    /// <summary>
    /// For a patient in a sensitive category the lab technician does not hold, the unmatched result keeps the name and the
    /// reading, as the patient's result sheet shows them to the lab, and loses the analyser's comment, free text the bench
    /// does not need (Codex review of #431).
    /// </summary>
    [Fact]
    public async Task An_unmatched_result_of_a_patient_in_a_sensitive_category_keeps_the_reading_and_loses_the_comment()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var (patient, name) = await RegisterAsync(admin, vip: false);
        await PutInCategoryAsync(patient.Id, SensitiveCategory.Hiv);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS", patient.Id);
        await AnalyserNamesAnotherPatientAsync(tube.Barcode);

        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        kept.PatientName.ShouldNotBeNull().ShouldContain(name);
        (kept.IsRestricted, kept.IsConfidential, kept.Value, kept.InstrumentUnit, kept.InstrumentFlags, kept.InstrumentComment)
            .ShouldBe((false, true, "250", "mg/dL", "H", (string?)null));

        (await UnmatchedAsync(admin, tube.Barcode)).ShouldHaveSingleItem().InstrumentComment.ShouldBe("Repeat on a fresh sample");
    }

    /// <summary>
    /// The PCPNDT Form F register is statutory: the Appropriate Authority receives it whole. A radiologist holds the
    /// register's permission and not restricted-read; for a restricted woman in the MTP category, the masking of the work
    /// lists had blanked her name, her husband's and the result in the register and in the CSV that is sent. Both name her in
    /// full, and each view is still audited.
    /// </summary>
    [Fact]
    public async Task The_form_f_register_names_a_restricted_woman_in_full_to_its_holders_on_screen_and_in_the_export()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var radiologistName = "it-radiologist-" + Letters(6);
        await server.CreateStaffAccountAsync(radiologistName, SystemRoles.Radiologist);
        var (radiologist, _) = await server.SignInNewSessionAsync(radiologistName);
        var facilityId = await FacilityAsync(admin);
        var (woman, name) = await RegisterAsync(admin, vip: true, Gender.Female);
        await PutInCategoryAsync(woman.Id, SensitiveCategory.Mtp);
        var study = $"/api/v1/radiology/studies/{await AddPregnancyScanAsync(facilityId, woman.Id)}";

        await using var settingScope = server.Services.CreateAsyncScope();
        var settings = settingScope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.SetAsync(FormFService.RegistrationSetting, "PNDT/TN/2026/0091", facilityId, false, Ct);
        try
        {
            var declared = await admin.PutAsync<FormFDto>($"{study}/form-f", new SaveFormFDeclarationRequest(
                AgeYears: 29, HusbandOrFatherName: "Rajesh Iyer", Address: "7, Lake Road, Madurai 625002", Phone: "9876500011",
                LivingSons: 0, LivingDaughters: 0, LastMenstrualPeriod: null, WeeksOfPregnancy: 11, FormFReferral.Doctor,
                ReferringDoctorName: "Dr. Kavitha Raman", ReferringDoctorAddress: "Raman Clinic, Anna Nagar, Madurai",
                [FormFIndication.GestationalAge], OtherIndication: null, SignedFormFileId: null, WomanDeclared: true));
            await admin.PostAsync($"{study}/start");
            await admin.PostAsync($"{study}/acquire", new AcquireStudyRequest(false, null, null, null, null));
            var completed = await admin.PostAsync<FormFDto>($"{study}/form-f/complete", new CompleteFormFRequest(
                "Single live intrauterine gestation of 11 weeks.", "Dr. Kavitha Raman", DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5)),
                false, null, DoctorDeclared: true, declared.Version));
            var day = completed.ProcedureDate.ShouldNotBeNull();

            var register = await radiologist.GetAsync<FormFRegister>($"/api/v1/radiology/form-f/register?year={day.Year}&month={day.Month}");
            var row = register.Rows.Single(r => r.FormNumber == completed.FormNumber);
            row.PatientName.ShouldContain(name);
            (row.Uhid, row.HusbandOrFatherName, row.Result, row.PatientId).ShouldBe(
                (woman.Uhid, "Rajesh Iyer", "Single live intrauterine gestation of 11 weeks.", woman.Id));
            using (var export = await radiologist.SendRawAsync(HttpMethod.Get, $"/api/v1/radiology/form-f/register/export?year={day.Year}&month={day.Month}"))
            {
                export.StatusCode.ShouldBe(System.Net.HttpStatusCode.OK);
                var csv = await export.Content.ReadAsStringAsync(Ct);
                var line = csv.Split('\n').Single(l => l.Contains(completed.FormNumber, StringComparison.Ordinal));
                line.ShouldContain(name);
                line.ShouldContain("Rajesh Iyer");
                line.ShouldContain("Single live intrauterine gestation of 11 weeks.");
                line.ShouldNotContain(RestrictedName);
            }

            var viewed = await AuditAsync("radiology.form_f.register.viewed", string.Create(
                System.Globalization.CultureInfo.InvariantCulture, $"Viewed the PCPNDT Form F register ({day.Year}-{day.Month:00}, {register.Rows.Count} forms)"));
            viewed.Details.ShouldNotBeNull().ShouldContain(woman.Id.ToString());
        }
        finally
        {
            await settings.RemoveAsync(FormFService.RegistrationSetting, facilityId, Ct);
        }
    }

    /// <summary>An ultrasound in pregnancy ordered for the woman at the facility: its Form F is declared before the scan.</summary>
    private async Task<Guid> AddPregnancyScanAsync(Guid facilityId, Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var study = new ImagingStudy
        {
            FacilityId = facilityId,
            PatientId = patientId,
            AccessionNumber = "NHRDW" + Digits(7),
            ServiceCode = "RAD-USG-OBS",
            StudyName = "USG obstetric",
            Modality = Modality.US,
            BodyPart = "Abdomen",
            Priority = OrderPriority.Routine,
            OrderedAt = DateTimeOffset.UtcNow.AddSeconds(-5),
            Status = ImagingStudyStatus.Ordered,
            RequiresFormF = true,
            StudyInstanceUid = DicomConventions.NewUid(),
        };
        db.Add(study);
        await db.SaveChangesAsync(Ct);
        return study.Id;
    }

    /// <summary>A critical call of the register for the day, as <paramref name="api"/> is shown it.</summary>
    private static async Task<CriticalCallDto> CallAsync(ApiClient api, Guid id, DateOnly day) =>
        (await api.GetAsync<PagedResult<CriticalCallDto>>($"/api/v1/lab/critical-calls?from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}&pageSize=200"))
            .Items.Single(c => c.Id == id);

    private async Task<int> AuditCountAsync(string action, string summary)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .CountAsync(e => e.Action == action && e.Summary == summary, Ct);
    }

    private async Task<AuditEvent> AuditAsync(string action, string summary)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.Action == action && e.Summary == summary)
            .OrderByDescending(e => e.Id)
            .FirstAsync(Ct);
    }

    /// <summary>Puts the patient's record in the category, as a released reactive HIV result would.</summary>
    private async Task PutInCategoryAsync(Guid patientId, SensitiveCategory category)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        (await db.Set<Patient>().IgnoreQueryFilters().Where(p => p.Id == patientId)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.SensitiveCategories, category), Ct)).ShouldBe(1);
    }

    /// <summary>A critical call documented for the patient on <paramref name="day"/>, at the admin's facility.</summary>
    private async Task<Guid> AddCriticalCallAsync(ApiClient admin, Guid patientId, DateOnly day, string finding, string notes)
    {
        var facilityId = await FacilityAsync(admin);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var call = new CriticalCallLog
        {
            FacilityId = facilityId,
            Kind = DiagnosticKind.Laboratory,
            PatientId = patientId,
            Finding = finding,
            InformedPersonName = "Dr. Meena",
            InformedPersonRole = "Medical officer",
            Method = CommunicationMethod.Phone,
            InformedAt = new DateTimeOffset(day.ToDateTime(new TimeOnly(6, 30)), TimeSpan.Zero),
            ReadBackConfirmed = true,
            Notes = notes,
        };
        db.Add(call);
        await db.SaveChangesAsync(Ct);
        return call.Id;
    }

    /// <summary>An X-ray chest of the patient at the admin's facility, ordered moments ago, so today's list holds it at any hour.</summary>
    private async Task<(Guid Id, string Accession)> AddStudyAsync(ApiClient admin, Guid patientId)
    {
        var facilityId = await FacilityAsync(admin);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var study = new ImagingStudy
        {
            FacilityId = facilityId,
            PatientId = patientId,
            AccessionNumber = "NHRDG" + Digits(7),
            ServiceCode = "RAD-XR-CHEST",
            StudyName = "X-ray chest PA",
            Modality = Modality.XR,
            BodyPart = "Chest",
            Priority = OrderPriority.Routine,
            OrderedAt = DateTimeOffset.UtcNow.AddSeconds(-5),
            Status = ImagingStudyStatus.Ordered,
            StudyInstanceUid = DicomConventions.NewUid(),
        };
        db.Add(study);
        await db.SaveChangesAsync(Ct);
        return (study.Id, study.AccessionNumber);
    }

    /// <summary>A 12-lead ECG of the patient at the admin's facility, ordered moments ago. Returns its accession number.</summary>
    private async Task<string> AddEcgAsync(ApiClient admin, Guid patientId)
    {
        var facilityId = await FacilityAsync(admin);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var study = new CardiologyStudy
        {
            FacilityId = facilityId,
            PatientId = patientId,
            AccessionNumber = "NHCDG" + Digits(7),
            ServiceCode = "CARD-ECG",
            StudyName = "ECG (12-lead)",
            StudyType = CardiologyStudyType.Ecg,
            Priority = OrderPriority.Routine,
            OrderedAt = DateTimeOffset.UtcNow.AddSeconds(-5),
            Status = CardiologyStudyStatus.Ordered,
        };
        db.Add(study);
        await db.SaveChangesAsync(Ct);
        return study.AccessionNumber;
    }

    private static async Task<Guid> FacilityAsync(ApiClient admin) =>
        (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId ?? throw new InvalidOperationException("The administrator has no facility.");

    /// <summary>A new patient, VIP or not, and the last name, which no other patient of the run has.</summary>
    private static async Task<(PatientCreated Patient, string Name)> RegisterAsync(ApiClient admin, bool vip, Gender gender = Gender.Male)
    {
        var first = TestPatients.FirstName(gender == Gender.Female ? "Meena" : "Gopal");
        var last = "Worklist" + Letters(8);
        var created = await TestPatients.RegisterAsync(admin, new RegisterPatientRequest(
            Title: null, FirstName: first, MiddleName: null, LastName: last, Gender: gender,
            DateOfBirth: new DateOnly(1962, 1, 1).AddDays(Random.Shared.Next(7300)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: vip, Notes: null,
            ConfirmedNotDuplicate: true, NotDuplicateReason: TestPatients.NotDuplicateReason));
        return (created, last);
    }

    /// <summary>
    /// The EM 360 sends a glucose of 250 mg/dL, flagged high and commented on, for the tube, naming another patient for it:
    /// a patient mismatch, so the result is kept aside among the unmatched results.
    /// </summary>
    private async Task AnalyserNamesAnotherPatientAsync(string barcode)
    {
        var other = await LabVerificationTests.RegisterPatientAsync(server);
        var raw = string.Join("\r",
            @"H|\^&|||EM360|||||||P|1", $"P|1|{other.Uhid}", $"O|1|{barcode}||^^^GLU|R", "R|1|^^^GLU|250|mg/dL||H||F",
            "C|1|I|Repeat on a fresh sample|G", "L|1|N");
        var india = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
        var results = AstmMessageMapper.MapResults(AstmRecords.Parse(raw), "EM360", raw, DateTimeOffset.UtcNow, india);
        var instrument = new LabInstrumentSettings { Code = "EM360", Name = "EM360", Protocol = LabProtocol.Astm };
        (await server.Services.GetRequiredService<ILabMessageProcessor>().SubmitResultsAsync(instrument, results, raw, Ct)).Accepted.ShouldBeTrue();
    }

    /// <summary>The facility's analyser results kept aside and still open, found by sample barcode.</summary>
    private static async Task<IReadOnlyList<UnmatchedResultDto>> UnmatchedAsync(ApiClient api, string barcode) =>
        (await api.GetAsync<PagedResult<UnmatchedResultDto>>(
            $"/api/v1/lab/unmatched-results?search={Uri.EscapeDataString(barcode)}&status={UnmatchedResultStatus.Open}&pageSize=50")).Items;

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));
}
