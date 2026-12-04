using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Quality.Domain;
using HyFib.HealthCare360.Modules.Quality.Domain.Audits;
using HyFib.HealthCare360.Modules.Quality.Domain.Hai;
using HyFib.HealthCare360.Modules.Quality.Features.Audits;
using HyFib.HealthCare360.Modules.Quality.Features.Capas;
using HyFib.HealthCare360.Modules.Quality.Features.Hai;
using HyFib.HealthCare360.Modules.Quality.Features.Incidents;
using HyFib.HealthCare360.Modules.Quality.Features.Mvpi;
using HyFib.HealthCare360.Modules.Quality.Services.Indicators;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Mtp;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Mtp;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QualityInvestigation = HyFib.HealthCare360.Modules.Quality.Domain.Investigation;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The quality register's records hold up, over the real API: an infection surveillance case names its patient only to a
/// user who may open the record; a sentinel event still within its 30 days is not counted as a missed root-cause analysis;
/// an audit finding whose CAPA is cancelled has none again, so the audit neither closes on it nor keeps it from changing;
/// two auditors saving the same audit are told of each other; a closed incident re-graded as sentinel opens again; and a
/// register number is never spent by a save that is refused.
/// </summary>
public sealed class QualityReviewFixTests(HospitalServer server)
{
    private const string Audits = "/api/v1/quality/audits";
    private const string Incidents = "/api/v1/quality/incidents";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));

    [Fact]
    public async Task An_infection_surveillance_case_of_a_restricted_patient_opens_only_to_who_may_open_the_record()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var quality = await server.SignInAsync(HospitalServer.Users.QualityManager);
        var vip = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Vikram", "Hai" + Letters(8), isVip: true);

        // The infection control team cannot raise or open a case naming a restricted patient; the administrator can.
        var raise = new RaiseHaiCaseRequest(HaiType.Ssi, vip.Id, null, Today, "Staphylococcus aureus", "Wound discharge on day 5");
        (await RefusalAsync(quality, HttpMethod.Post, "/api/v1/quality/hai/cases", raise)).ShouldBe((HttpStatusCode.Forbidden, "patient.restricted"));
        var raised = await admin.PostAsync<HaiCaseDetail>("/api/v1/quality/hai/cases", raise);
        raised.PatientName.ShouldBe(vip.FullName);

        var path = $"/api/v1/quality/hai/cases/{raised.Id}";
        using (var refused = await quality.SendRawAsync(HttpMethod.Get, path))
        {
            var body = await refused.Content.ReadAsStringAsync(Ct);
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, body);
            body.ShouldNotContain(vip.Uhid);
            body.ShouldNotContain(vip.LastName);
        }

        (await RefusalAsync(quality, HttpMethod.Get, $"{path}/surgeries", null)).ShouldBe((HttpStatusCode.Forbidden, "patient.restricted"));
        (await RefusalAsync(quality, HttpMethod.Put, path, new ReviewHaiCaseRequest([], Today, null, null, null, null, null, raised.Version)))
            .ShouldBe((HttpStatusCode.Forbidden, "patient.restricted"));
        (await admin.GetAsync<HaiCaseDetail>(path)).Uhid.ShouldBe(vip.Uhid);
        (await quality.GetAsync<List<HaiCaseListItem>>("/api/v1/quality/hai/cases")).Single(c => c.Id == raised.Id).Uhid.ShouldBe("Restricted record");
    }

    [Fact]
    public async Task An_infection_surveillance_case_of_a_patient_in_a_sensitive_category_opens_only_to_who_may_open_the_chart()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var quality = await server.SignInAsync(HospitalServer.Users.QualityManager);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Arun", "Hai" + Letters(8), isVip: false);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<Patient>().IgnoreQueryFilters().Where(p => p.Id == patient.Id)
                .ExecuteUpdateAsync(p => p.SetProperty(x => x.SensitiveCategories, SensitiveCategory.Hiv), Ct);
        }

        // The case is clinical record (the organism, the infection): the quality team, who do not hold the category, neither
        // raise nor open it, nor list the operations it may follow; who may open the chart does.
        var raise = new RaiseHaiCaseRequest(HaiType.Ssi, patient.Id, null, Today, "Klebsiella pneumoniae", "Wound discharge on day 4");
        (await RefusalAsync(quality, HttpMethod.Post, "/api/v1/quality/hai/cases", raise)).ShouldBe((HttpStatusCode.Forbidden, "patient.restricted"));
        var raised = await admin.PostAsync<HaiCaseDetail>("/api/v1/quality/hai/cases", raise);
        var path = $"/api/v1/quality/hai/cases/{raised.Id}";
        using (var refused = await quality.SendRawAsync(HttpMethod.Get, path))
        {
            var body = await refused.Content.ReadAsStringAsync(Ct);
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, body);
            body.ShouldNotContain("Klebsiella");
            body.ShouldNotContain("HIV", Case.Insensitive);
        }

        (await RefusalAsync(quality, HttpMethod.Get, $"{path}/surgeries", null)).ShouldBe((HttpStatusCode.Forbidden, "patient.restricted"));
        (await RefusalAsync(quality, HttpMethod.Put, path, new ReviewHaiCaseRequest([], Today, null, null, null, null, null, raised.Version)))
            .ShouldBe((HttpStatusCode.Forbidden, "patient.restricted"));
        (await admin.GetAsync<HaiCaseDetail>(path)).Organism.ShouldBe("Klebsiella pneumoniae");
    }

    [Fact]
    public async Task A_completed_audit_whose_capa_was_cancelled_before_the_unlink_rule_offers_a_new_capa_and_then_closes_on_it()
    {
        var quality = await server.SignInAsync(HospitalServer.Users.QualityManager);
        var ownerId = (await (await server.SignInAsync(HospitalServer.Users.SecondNurse)).GetAsync<AuthUser>("/api/v1/auth/me")).Id;
        var qualityId = (await quality.GetAsync<AuthUser>("/api/v1/auth/me")).Id;
        var audit = await AuditWithGapAsync(quality, qualityId, ownerId);
        var finding = audit.Findings.Single(f => f.Result == FindingResult.NonCompliant);
        audit = await quality.PostAsync<AuditDetail>($"{Audits}/{audit.Id}/complete", new CompleteAuditRequest(null, audit.Version));

        // As data from before the rule: the CAPA cancelled, still linked to its finding.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<Capa>().IgnoreQueryFilters().Where(c => c.Id == finding.CapaId)
                .ExecuteUpdateAsync(c => c.SetProperty(x => x.Status, CapaStatus.Cancelled), Ct);
        }

        // The finding shows no CAPA, so the screen offers another; the close says why it waits, and goes through once raised
        // and verified.
        audit = await quality.GetAsync<AuditDetail>($"{Audits}/{audit.Id}");
        audit.Findings.Single(f => f.Id == finding.Id).CapaId.ShouldBeNull();
        (await RefusalAsync(quality, HttpMethod.Post, $"{Audits}/{audit.Id}/close", new AuditStepRequest(audit.Version)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "audit.finding_without_capa"));
        audit = await quality.GetAsync<AuditDetail>($"{Audits}/{audit.Id}");
        audit = await quality.PostAsync<AuditDetail>($"{Audits}/{audit.Id}/findings/{finding.Id}/capa",
            new RaiseFindingCapaRequest(CapaType.Corrective, "Refill the dispensers at every shift change", ownerId, Today.AddDays(7), audit.Version));
        var capaId = audit.Findings.Single(f => f.Id == finding.Id).CapaId.ShouldNotBeNull();
        capaId.ShouldNotBe(finding.CapaId!.Value);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<Capa>().IgnoreQueryFilters().Where(c => c.Id == capaId)
                .ExecuteUpdateAsync(c => c.SetProperty(x => x.Status, CapaStatus.Verified), Ct);
        }

        audit = await quality.GetAsync<AuditDetail>($"{Audits}/{audit.Id}");
        (await quality.PostAsync<AuditDetail>($"{Audits}/{audit.Id}/close", new AuditStepRequest(audit.Version))).Status.ShouldBe(AuditStatus.Closed);
    }

    [Fact]
    public async Task A_sentinel_event_still_within_its_30_days_is_left_out_of_the_rca_indicator_not_counted_as_missed()
    {
        var quality = await server.SignInAsync(HospitalServer.Users.QualityManager);
        var facilityId = (await quality.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var open = await SentinelAsync(quality);
        var missed = await SentinelAsync(quality);
        var analysed = await SentinelAsync(quality);

        // Two were reported 35 days ago: one analysed in 10 days, one never. The third was reported now.
        var longAgo = DateTimeOffset.UtcNow.AddDays(-35);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<Incident>().IgnoreQueryFilters().Where(i => i.Id == missed.Id || i.Id == analysed.Id)
                .ExecuteUpdateAsync(i => i.SetProperty(x => x.ReportedAt, longAgo), Ct);
            db.Add(new QualityInvestigation
            {
                FacilityId = facilityId,
                IncidentId = analysed.Id,
                Method = RcaMethod.FiveWhys,
                ProblemStatement = "Patient found unresponsive after a missed observation round",
                Status = InvestigationStatus.Completed,
                StartedAt = longAgo,
                CompletedAt = longAgo.AddDays(10),
            });
            await db.SaveChangesAsync(Ct);
        }

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var measures = scope.ServiceProvider.GetRequiredService<IndicatorMeasures>();
            var result = await measures.ComputeAsync("SENTINEL-RCA", new MeasurePeriod(facilityId, Today.AddDays(-40), Today), Ct);
            MeasureRole RoleOf(IncidentReceipt r) => result.Records.Single(x => x.Reference == r.IncidentNumber).Role;
            RoleOf(open).ShouldBe(MeasureRole.Excluded);
            RoleOf(missed).ShouldBe(MeasureRole.Denominator);
            RoleOf(analysed).ShouldBe(MeasureRole.Numerator);
            result.Denominator.ShouldBe(result.Records.Count(r => r.Role != MeasureRole.Excluded));
            result.Note.ShouldNotBeNull().ShouldContain("30 days");
        }
    }

    [Fact]
    public async Task An_audit_finding_whose_capa_is_cancelled_has_none_and_the_audit_does_not_close_on_it()
    {
        var quality = await server.SignInAsync(HospitalServer.Users.QualityManager);
        var ownerId = (await (await server.SignInAsync(HospitalServer.Users.SecondNurse)).GetAsync<AuthUser>("/api/v1/auth/me")).Id;
        var qualityId = (await quality.GetAsync<AuthUser>("/api/v1/auth/me")).Id;

        // An open audit: the CAPA of a non-compliance is cancelled, and the finding can be answered again.
        var audit = await AuditWithGapAsync(quality, qualityId, ownerId);
        var gap = audit.Findings.Single(f => f.Result == FindingResult.NonCompliant);
        await quality.PostAsync($"/api/v1/quality/capas/{gap.CapaId}/cancel", new CancelCapaRequest("Raised against the wrong owner"));
        audit = await quality.GetAsync<AuditDetail>($"{Audits}/{audit.Id}");
        audit.Findings.Single(f => f.Id == gap.Id).CapaId.ShouldBeNull();
        audit.CompletionGaps.ShouldContain("1 non-compliance has no CAPA");
        audit = await quality.PostAsync<AuditDetail>($"{Audits}/{audit.Id}/findings",
            new RecordFindingRequest(gap.ItemKey, FindingResult.NotApplicable, null, audit.Version));
        audit.Findings.Single(f => f.Id == gap.Id).Result.ShouldBe(FindingResult.NotApplicable);

        // A completed audit whose CAPA is then cancelled does not close until the non-compliance has another.
        var completed = await AuditWithGapAsync(quality, qualityId, ownerId);
        var finding = completed.Findings.Single(f => f.Result == FindingResult.NonCompliant);
        completed = await quality.PostAsync<AuditDetail>($"{Audits}/{completed.Id}/complete", new CompleteAuditRequest(null, completed.Version));
        await quality.PostAsync($"/api/v1/quality/capas/{finding.CapaId}/cancel", new CancelCapaRequest("The action was a duplicate of another"));
        completed = await quality.GetAsync<AuditDetail>($"{Audits}/{completed.Id}");
        (await RefusalAsync(quality, HttpMethod.Post, $"{Audits}/{completed.Id}/close", new AuditStepRequest(completed.Version)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "audit.finding_without_capa"));
        completed = await quality.PostAsync<AuditDetail>($"{Audits}/{completed.Id}/findings/{finding.Id}/capa",
            new RaiseFindingCapaRequest(CapaType.Corrective, "Check the dispensers at every shift change", ownerId, Today.AddDays(7), completed.Version));
        completed.Findings.Single(f => f.Id == finding.Id).CapaStatus.ShouldBe(CapaStatus.Open);
        (await RefusalAsync(quality, HttpMethod.Post, $"{Audits}/{completed.Id}/close", new AuditStepRequest(completed.Version)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "audit.capas_open"));
    }

    [Fact]
    public async Task Two_auditors_recording_the_same_audit_at_once_are_told_of_each_other()
    {
        var quality = await server.SignInAsync(HospitalServer.Users.QualityManager);
        var qualityId = (await quality.GetAsync<AuthUser>("/api/v1/auth/me")).Id;
        var template = (await quality.GetAsync<List<AuditTemplateDto>>($"{Audits}/templates?chapter=Hic")).Single(t => t.Code == "HIC-BASIC");
        var audit = await quality.PostAsync<AuditDetail>(Audits, new ScheduleAuditRequest(template.Id, Today, qualityId, null, "Ward GWM", AuditRecurrence.Once));
        var read = audit.Version;

        await quality.PostAsync<AuditDetail>($"{Audits}/{audit.Id}/findings", new RecordFindingRequest(audit.Findings[0].ItemKey, FindingResult.Compliant, null, read));
        var second = audit.Findings[1].ItemKey;
        (await RefusalAsync(quality, HttpMethod.Post, $"{Audits}/{audit.Id}/findings", new RecordFindingRequest(second, FindingResult.NonCompliant, "Gloves missing", read)))
            .Status.ShouldBe(HttpStatusCode.Conflict);
        (await quality.GetAsync<AuditDetail>($"{Audits}/{audit.Id}")).Findings.Single(f => f.ItemKey == second).Result.ShouldBeNull();
        await quality.PostAsync<AuditDetail>($"{Audits}/{audit.Id}/cancel", new CancelAuditRequest("Scheduled only for a test",
            (await quality.GetAsync<AuditDetail>($"{Audits}/{audit.Id}")).Version));
    }

    [Fact]
    public async Task A_closed_incident_re_graded_as_a_sentinel_event_opens_again_for_its_root_cause_analysis()
    {
        var quality = await server.SignInAsync(HospitalServer.Users.QualityManager);
        var reported = await quality.PostAsync<IncidentReceipt>(Incidents, new ReportIncidentRequest(
            IncidentType.PatientFall, IncidentSeverity.Mild, DateTimeOffset.UtcNow.AddHours(-3), "Ward GWM, bed 4", null, null, null,
            "Patient slipped on the way to the bathroom; a bruise on the left knee.", "Seen by the duty doctor", null, null, false, false));
        await quality.PostAsync($"{Incidents}/{reported.Id}/transition", new TransitionIncidentRequest(IncidentStatus.Closed, "Minor fall, no further harm"));
        var closed = await quality.GetAsync<IncidentDetail>($"{Incidents}/{reported.Id}");
        closed.Status.ShouldBe(IncidentStatus.Closed);

        // The patient died of the head injury found later: re-graded, the incident is sentinel and open again.
        await quality.PutAsync($"{Incidents}/{reported.Id}", new UpdateIncidentRequest(
            IncidentType.PatientFall, IncidentSeverity.Death, null, false, closed.Location, null, null, null, closed.Version));
        var reopened = await quality.GetAsync<IncidentDetail>($"{Incidents}/{reported.Id}");
        (reopened.IsSentinel, reopened.Status, reopened.ReopenCount, reopened.ClosedAt).ShouldBe((true, IncidentStatus.UnderReview, 1, null));

        // It closes again only on a completed root-cause analysis.
        (await RefusalAsync(quality, HttpMethod.Post, $"{Incidents}/{reported.Id}/transition",
                new TransitionIncidentRequest(IncidentStatus.Closed, "Closing again")))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "incident.sentinel_needs_rca"));
    }

    [Fact]
    public async Task A_register_number_is_not_spent_by_a_save_that_is_refused()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var quality = await server.SignInAsync(HospitalServer.Users.QualityManager);
        var facilityId = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var qualityFacilityId = (await quality.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();

        // MvPI: a report whose dates do not fit together is refused after its number would have been taken.
        var device = MvpiDevice.Blank with { Name = "IntelliVue MX450", Manufacturer = "Philips", SerialNumber = "DE" + Letters(8).ToUpperInvariant() };
        var report = new SaveMvpiReportRequest(null, null, true, null, Today, Today.AddDays(-1), "ICU", "The monitor showed a flat SpO2 trace on its check.",
            MvpiSeriousness.None, null, MvpiPatientOutcome.Unknown, device, "Biomedical engineer", "Biomedical engineering");
        var mvpiBefore = await CounterAsync("quality.mvpi", qualityFacilityId);
        (await RefusalAsync(quality, HttpMethod.Post, "/api/v1/quality/mvpi", report)).Code.ShouldBe("mvpi.invalid");
        (await CounterAsync("quality.mvpi", qualityFacilityId)).ShouldBe(mvpiBefore);
        await quality.PostAsync<MvpiReportDto>("/api/v1/quality/mvpi", report with { AwareOn = Today });
        (await CounterAsync("quality.mvpi", qualityFacilityId)).ShouldBe(mvpiBefore + 1);

        // MTP: a case refused on its certification takes no serial number of the register.
        var woman = await WomanAsync(admin);
        await using var scope = server.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.SetAsync(MtpService.ApprovalSetting, "MTP/TN/MDU/2026/011", facilityId, false, Ct);
        try
        {
            var mtpBefore = await CounterAsync("mtp-register", facilityId);
            var refused = MtpCase(woman.Id) with
            {
                WeeksOfGestation = 22,
                Grounds = [MtpGround.InjuryToMentalHealth],
                Category = MtpRule3BCategory.ChangeOfMaritalStatus,
                Opinions = [new MtpOpinion("Dr. Meera Krishnan", "TNMC 45120", Today), new MtpOpinion("Dr. Lata Rao", "TNMC 51877", Today)],
            };
            (await RefusalAsync(admin, HttpMethod.Post, "/api/v1/mtp/cases", refused)).Code.ShouldBe("mtp.second_opinion_typed");
            (await CounterAsync("mtp-register", facilityId)).ShouldBe(mtpBefore);
            (await admin.PostAsync<MtpCaseDto>("/api/v1/mtp/cases", MtpCase(woman.Id))).SerialNumber.ShouldNotBeNullOrWhiteSpace();
            (await CounterAsync("mtp-register", facilityId)).ShouldBe(mtpBefore + 1);
        }
        finally
        {
            await settings.RemoveAsync(MtpService.ApprovalSetting, facilityId, Ct);
        }
    }

    /// <summary>
    /// A one-off audit led by the quality manager, every item answered compliant but one, which has a CAPA owned by
    /// <paramref name="ownerId"/>.
    /// </summary>
    private static async Task<AuditDetail> AuditWithGapAsync(ApiClient quality, Guid leadId, Guid ownerId)
    {
        var template = (await quality.GetAsync<List<AuditTemplateDto>>($"{Audits}/templates?chapter=Hic")).Single(t => t.Code == "HIC-BASIC");
        var audit = await quality.PostAsync<AuditDetail>(Audits, new ScheduleAuditRequest(template.Id, Today, leadId, null, "Ward GWM", AuditRecurrence.Once));
        foreach (var finding in audit.Findings.Skip(1))
        {
            audit = await quality.PostAsync<AuditDetail>($"{Audits}/{audit.Id}/findings", new RecordFindingRequest(finding.ItemKey, FindingResult.Compliant, null, audit.Version));
        }

        var gap = audit.Findings[0];
        audit = await quality.PostAsync<AuditDetail>($"{Audits}/{audit.Id}/findings",
            new RecordFindingRequest(gap.ItemKey, FindingResult.NonCompliant, "Hand-rub dispensers empty at 3 of 12 beds", audit.Version));
        return await quality.PostAsync<AuditDetail>($"{Audits}/{audit.Id}/findings/{gap.Id}/capa",
            new RaiseFindingCapaRequest(CapaType.Corrective, "Refill and check dispensers each shift", ownerId, Today.AddDays(7), audit.Version));
    }

    /// <summary>A sentinel event (a death) reported by the quality manager now.</summary>
    private static Task<IncidentReceipt> SentinelAsync(ApiClient quality) =>
        quality.PostAsync<IncidentReceipt>(Incidents, new ReportIncidentRequest(
            IncidentType.Clinical, IncidentSeverity.Death, DateTimeOffset.UtcNow.AddHours(-1), "ICU, bed 2", null, null, null,
            "Unexpected death after a missed observation round.", null, null, null, false, false));

    /// <summary>The last number <paramref name="key"/> issued in its current period for the facility (0 before the first).</summary>
    private async Task<long> CounterAsync(string key, Guid facilityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<NumberSeries>().IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.Key == key && s.FacilityId == facilityId).Select(s => (long?)s.CurrentValue).FirstOrDefaultAsync(Ct) ?? 0;
    }

    private static SaveMtpCaseRequest MtpCase(Guid patientId) => new(
        patientId, AdmissionId: null, AgeYears: 27, MentallyIll: false, MtpConsentBy.Woman, GuardianName: null, GuardianRelation: null,
        ConsentOn: Today, ConsentFileId: null, WeeksOfGestation: 9, Grounds: [MtpGround.ContraceptiveFailure], Category: null,
        MedicalBoardReference: null, Opinions: [new MtpOpinion("Dr. Meera Krishnan", "TNMC 45120", Today)]);

    private static Task<PatientCreated> WomanAsync(ApiClient api) =>
        TestPatients.RegisterAsync(api, new RegisterPatientRequest(
            Title: "Mrs.", FirstName: TestPatients.FirstName("Kavitha"), MiddleName: null, LastName: "Register" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1996, 3, 1).AddDays(Random.Shared.Next(300)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Random.Shared.Next(100_000_000, 999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture), AlternatePhone: null,
            Email: null, Address: null, BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null,
            EmergencyContactPhone: null, EmergencyContactRelation: null, Occupation: null, Religion: "Hindu", Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: true, NotDuplicateReason: TestPatients.NotDuplicateReason));

    /// <summary>The answer is a refusal: its status and code.</summary>
    private static async Task<(HttpStatusCode Status, string? Code)> RefusalAsync(ApiClient api, HttpMethod method, string path, object? body)
    {
        using var response = await api.SendRawAsync(method, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.IsSuccessStatusCode.ShouldBeFalse(text);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
        return (response.StatusCode, problem.TryGetProperty("code", out var code) ? code.GetString() : null);
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
