using System.Linq.Expressions;
using System.Net;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.SupportServices;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Cssd;
using HyFib.HealthCare360.Modules.SupportServices.Features.Cssd;
using HyFib.HealthCare360.Modules.SupportServices.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Server.Persistence.Migrations;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// CSSD release and recall follow the biological indicator (BI) through the API, as AAMI ST79 and NABH expect (CSSD-04/05).
/// Each sterilizer is first qualified by an empty BI test cycle that passes. Monday's BI test passes; Tuesday's and Wednesday's
/// loads carry no BI, so with no BI test on their days they are held and go out only early, on a clinical reason; Thursday's
/// BI fails. Every load since Monday's pass is recalled in one recall, with its packs on the shelf and the wards and every
/// issue, the patient listed, and one critical alert; the sterilizer then takes nothing but empty BI test cycles until one run
/// after the failure was recorded passes. An implant set left unticked is held for its own BI, and goes out early only on a
/// reason and a passed Class 5 integrator, audited at Critical. Each test runs on a sterilizer of its own, and the days are
/// set by dating each cycle's start back.
/// </summary>
public sealed class CssdBiologicalMonitoringTests(HospitalServer server)
{
    private const string Loads = "/api/v1/cssd/loads";
    private const string Issues = "/api/v1/cssd/issues";
    private const string Sterilizers = "/api/v1/cssd/sterilizers";
    private const string Reason = "Elective list of the day; no BI test cycle was run on this sterilizer that morning";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Scenario_B_a_failed_bi_recalls_every_load_since_the_last_pass_reaching_its_packs_and_issues_and_the_sterilizer_waits_for_a_passing_test()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        var major = await SetAsync(cssd, "MAJOR-TRAY");
        var theatre = await DepartmentAsync(cssd);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // The days, counted back from a moment ago, so that Thursday's failed cycle ran before anything run now. The sterilizer
        // was qualified on Saturday.
        var thursday = DateTimeOffset.UtcNow.AddHours(-2);
        var (sunday, monday, tuesday, wednesday) = (thursday.AddDays(-4), thursday.AddDays(-3), thursday.AddDays(-2), thursday.AddDays(-1));
        await CssdSterilizers.QualifyAsync(server, cssd, sterilizer, sunday.AddDays(-1));

        // Sunday: a load with a BI of its own goes out on its chemical indicator. Monday: the BI test cycle passes.
        var sundayLoad = await RunAsync(cssd, Load(sterilizer, major.Id, 1, biologicalIndicator: true), sunday);
        sundayLoad = await cssd.PostAsync<LoadDto>($"{Loads}/{sundayLoad.Id}/release");
        var mondayTest = await RunAsync(cssd, Load(sterilizer, major.Id, 1, biologicalIndicator: true), monday);
        mondayTest = await cssd.PostAsync<LoadDto>($"{Loads}/{mondayTest.Id}/release");
        await cssd.PostAsync<LoadDto>($"{Loads}/{mondayTest.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Pass, "BI-MON"));

        // Tuesday and Wednesday: no BI in the loads and none run those days. Each is held, and goes out early on a reason.
        var tuesdayLoad = await RunAsync(cssd, Load(sterilizer, major.Id, 2), tuesday);
        tuesdayLoad.Hold.ShouldNotBeNull().Code.ShouldBe("cssd.bi_overdue");
        (await RefusedAsync(cssd, $"{Loads}/{tuesdayLoad.Id}/release", null)).ShouldBe("cssd.bi_overdue");
        tuesdayLoad = await cssd.PostAsync<LoadDto>($"{Loads}/{tuesdayLoad.Id}/release-early", new EarlyReleaseRequest(Reason));
        (tuesdayLoad.Status, tuesdayLoad.EarlyRelease).ShouldBe((LoadStatus.Released, EarlyReleaseKind.BiologicalIndicatorOverdue));
        tuesdayLoad.Packs.ShouldAllBe(p => p.ReleasedEarly && p.Status == PackStatus.Available);
        var wednesdayLoad = await RunAsync(cssd, Load(sterilizer, major.Id, 1), wednesday);
        wednesdayLoad = await cssd.PostAsync<LoadDto>($"{Loads}/{wednesdayLoad.Id}/release-early", new EarlyReleaseRequest(Reason));

        // One of Tuesday's packs goes to the theatre and is used on a patient; the other stays on the shelf.
        var used = (await cssd.PostAsync<List<SetIssueDto>>(Issues, new IssuePacksRequest(theatre, null, "Scrub nurse", [tuesdayLoad.Packs[0].Id]))).Single();
        await cssd.PostAsync($"{Issues}/{used.Id}/use", new RecordPackUseRequest(patient.Id, null));

        // Thursday: the BI test cycle goes out on its chemical indicator, and its pack to the theatre.
        var thursdayTest = await RunAsync(cssd, Load(sterilizer, major.Id, 1, biologicalIndicator: true), thursday);
        thursdayTest = await cssd.PostAsync<LoadDto>($"{Loads}/{thursdayTest.Id}/release");
        var onWard = (await cssd.PostAsync<List<SetIssueDto>>(Issues, new IssuePacksRequest(theatre, null, "Scrub nurse", [thursdayTest.Packs[0].Id]))).Single();
        var since = DateTimeOffset.UtcNow;

        // Thursday's BI fails.
        var failed = await cssd.PostAsync<LoadDto>($"{Loads}/{thursdayTest.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Fail, "BI-THU"));
        failed.Status.ShouldBe(LoadStatus.Failed);
        failed.LoadsRecalledInLookBack.ShouldBe(2);

        // Every load since Monday's pass is recalled, recorded as recalled by Thursday's; Monday's and Sunday's are not.
        var report = await cssd.GetAsync<RecallReport>($"{Loads}/{thursdayTest.Id}/recall");
        report.RecallRequired.ShouldBeTrue();
        report.Loads.ShouldNotBeNull().Select(l => l.CycleNumber).ShouldBe([tuesdayLoad.CycleNumber, wednesdayLoad.CycleNumber, thursdayTest.CycleNumber]);
        foreach (var recalled in new[] { tuesdayLoad, wednesdayLoad })
        {
            var now = await cssd.GetAsync<LoadDto>($"{Loads}/{recalled.Id}");
            (now.Status, now.RecalledByLoadId).ShouldBe((LoadStatus.Failed, thursdayTest.Id));
        }

        (await cssd.GetAsync<LoadDto>($"{Loads}/{mondayTest.Id}")).Status.ShouldBe(LoadStatus.Released);
        (await cssd.GetAsync<LoadDto>($"{Loads}/{sundayLoad.Id}")).Packs.ShouldAllBe(p => p.Status == PackStatus.Available);

        // The recall reaches the packs on the shelf and on the ward, and every issue, with the patient for infection control.
        (await PackStatusesAsync(tuesdayLoad.Packs[1].Id, wednesdayLoad.Packs[0].Id, thursdayTest.Packs[0].Id)).ShouldAllBe(s => s == PackStatus.Recalled);
        report.Issues.Select(i => i.IssueId).ShouldBe([used.Id, onWard.Id], ignoreOrder: true);
        report.Issues.ShouldAllBe(i => i.RecallFlaggedAt != null);
        report.Issues.Single(i => i.IssueId == used.Id).PatientId.ShouldBe(patient.Id);
        report.PatientsExposed.ShouldBe(1);
        var open = await cssd.GetAsync<PagedResult<SetIssueDto>>($"{Issues}?openRecalls=true&pageSize=200");
        open.Items.Select(i => i.Id).ShouldContain(used.Id);
        open.Items.Select(i => i.Id).ShouldContain(onWard.Id);

        // One recall: one critical audit entry, and one critical alert to each holder, saying a load went out early and naming the patient.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var entries = await db.Set<AuditEvent>().AsNoTracking()
                .Where(e => e.Action == "cssd.recall" && e.EntityId == thursdayTest.Id.ToString())
                .ToListAsync(Ct);
            entries.ShouldHaveSingleItem().Severity.ShouldBe(AuditSeverity.Critical);
            var alerts = await AlertsAsync(n => n.CreatedAt >= since && n.Title.StartsWith($"CSSD recall: load {thursdayTest.CycleNumber}"));
            alerts.ShouldNotBeEmpty();
            alerts.GroupBy(a => a.UserId).ShouldAllBe(g => g.Count() == 1);
            alerts.ShouldAllBe(a => a.Severity == "critical" && a.Title == $"CSSD recall: load {thursdayTest.CycleNumber} and 2 more on {sterilizer}");
            alerts[0].Body.ShouldNotBeNull().ShouldContain($"Load {tuesdayLoad.CycleNumber} was released early");
            alerts[0].Body.ShouldNotBeNull().ShouldContain($"({patient.Uhid})");

            // Queued once, in the recall's own transaction.
            (await QueuedAlertsAsync($"/cssd/loads/{thursdayTest.Id}")).ShouldHaveSingleItem()
                .Read<CssdAlert>().ShouldSatisfyAllConditions(a => a.Permission.ShouldBe(SupportServicesPermissions.CssdRecalls), a => a.Severity.ShouldBe("critical"));
        }

        // The sterilizer is out of use: no load with packs, only an empty BI test cycle, until one passes.
        var status = (await cssd.GetAsync<List<SterilizerStatusDto>>(Sterilizers)).Single(s => s.Name == sterilizer);
        status.OutOfUse.ShouldNotBeNull().FailedCycleNumber.ShouldBe(thursdayTest.CycleNumber);
        (await RefusedAsync(cssd, Loads, Load(sterilizer, major.Id, 1, biologicalIndicator: true))).ShouldBe("cssd.sterilizer_out_of_use");

        var test = await cssd.PostAsync<LoadDto>(Loads, Load(sterilizer, null, 0, biologicalIndicator: true));
        test.Packs.ShouldBeEmpty();
        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/start");
        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Pass, "BI-REQ"));

        // Back in use, and the failed load keeps when it came back: its look-back window stays as it is.
        (await cssd.GetAsync<List<SterilizerStatusDto>>(Sterilizers)).Single(s => s.Name == sterilizer).OutOfUse.ShouldBeNull();
        (await LoadAsync(thursdayTest.Id)).RequalifiedAt.ShouldNotBeNull().ShouldBe((await LoadAsync(test.Id)).StartedAt!.Value);
        (await cssd.PostAsync<LoadDto>(Loads, Load(sterilizer, major.Id, 1))).Status.ShouldBe(LoadStatus.Loaded);
    }

    [Fact]
    public async Task Scenario_A_an_implant_set_left_unticked_waits_for_its_bi_and_goes_out_early_only_on_a_reason_and_a_passed_integrator()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        await CssdSterilizers.EnsureInUseAsync(cssd, sterilizer);

        // The CSSD keeps an orthopaedic implant set, marked as one in the master.
        var code = $"IMP-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var implants = await cssd.PostAsync<InstrumentSetDto>("/api/v1/cssd/sets", new SaveInstrumentSetRequest(
            code, "Orthopaedic implant set", "Orthopaedics", null, SterilizationMethod.Steam, 30, true, null,
            [new InstrumentSetItemDto("Cortical screw 4.5 mm", 12), new InstrumentSetItemDto("DCP plate 8-hole", 1)], null, IsImplantSet: true));
        implants.IsImplantSet.ShouldBeTrue();

        // Loaded with "contains implants" unticked, and no BI: refused. With a BI: an implant load all the same.
        (await RefusedAsync(cssd, Loads, Load(sterilizer, implants.Id, 1))).ShouldBe("cssd.implant_needs_bi");
        var load = await cssd.PostAsync<LoadDto>(Loads, Load(sterilizer, implants.Id, 1, biologicalIndicator: true));
        load.ContainsImplants.ShouldBeTrue();
        await cssd.PostAsync<LoadDto>($"{Loads}/{load.Id}/start");

        // The cycle passes on its chemical indicator, with no Class 5 integrator read: held for the BI, and no early release.
        load = await cssd.PostAsync<LoadDto>($"{Loads}/{load.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
        load.Hold.ShouldNotBeNull().Code.ShouldBe("cssd.implant_quarantine");
        load.Hold.CanReleaseEarly.ShouldBeFalse();
        (await RefusedAsync(cssd, $"{Loads}/{load.Id}/release", null)).ShouldBe("cssd.implant_quarantine");
        (await RefusedAsync(cssd, $"{Loads}/{load.Id}/release-early", new EarlyReleaseRequest(Reason))).ShouldBe("cssd.integrator_not_passed");

        // A second implant load whose integrator passed goes out early on the surgeon's reason, audited at Critical.
        var urgent = await cssd.PostAsync<LoadDto>(Loads, Load(sterilizer, implants.Id, 1, biologicalIndicator: true));
        await cssd.PostAsync<LoadDto>($"{Loads}/{urgent.Id}/start");
        urgent = await cssd.PostAsync<LoadDto>($"{Loads}/{urgent.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass, IndicatorResult.Pass));
        urgent.Hold.ShouldNotBeNull().CanReleaseEarly.ShouldBeTrue();
        using (var tooShort = await cssd.SendRawAsync(HttpMethod.Post, $"{Loads}/{urgent.Id}/release-early", new EarlyReleaseRequest("Urgent")))
        {
            tooShort.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        var surgeon = "Neck of femur fracture on the table; no other implant set in the hospital";
        urgent = await cssd.PostAsync<LoadDto>($"{Loads}/{urgent.Id}/release-early", new EarlyReleaseRequest(surgeon));
        (urgent.Status, urgent.EarlyRelease, urgent.EarlyReleaseReason).ShouldBe((LoadStatus.Released, EarlyReleaseKind.BeforeBiologicalIndicator, surgeon));
        urgent.Packs.ShouldAllBe(p => p.ReleasedEarly);

        await using var scope = server.Services.CreateAsyncScope();
        var entry = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .SingleAsync(e => e.Action == "cssd.release_early" && e.EntityId == urgent.Id.ToString(), Ct);
        entry.Severity.ShouldBe(AuditSeverity.Critical);
        entry.Summary.ShouldNotBeNull().ShouldContain(surgeon);
    }

    [Fact]
    public async Task Only_an_empty_bi_test_cycle_run_after_the_failure_was_recorded_brings_the_sterilizer_back_and_the_failed_tests_report_shows_its_recall()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        var major = await SetAsync(cssd, "MAJOR-TRAY");

        // Yesterday, in India: the sterilizer was qualified at 07:00. L1, an empty BI test cycle, runs at 09:00; then P, a load
        // without a BI released on it; L2, a production load whose rapid BI passes at once; and L3, another empty BI test
        // cycle, still incubating.
        var start = IndiaClock.AtLocal(IndiaClock.LocalDate(DateTimeOffset.UtcNow).AddDays(-1), new TimeOnly(9, 0));
        await CssdSterilizers.QualifyAsync(server, cssd, sterilizer, start.AddHours(-2));
        var l1 = await RunAsync(cssd, Load(sterilizer, null, 0, biologicalIndicator: true), start);
        var p = await RunAsync(cssd, Load(sterilizer, major.Id, 1), start.AddMinutes(30));
        p = await cssd.PostAsync<LoadDto>($"{Loads}/{p.Id}/release");
        var l2 = await RunAsync(cssd, Load(sterilizer, major.Id, 1, biologicalIndicator: true), start.AddHours(1));
        await cssd.PostAsync<LoadDto>($"{Loads}/{l2.Id}/release");
        await cssd.PostAsync<LoadDto>($"{Loads}/{l2.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Pass, "BI-L2"));
        var l3 = await RunAsync(cssd, Load(sterilizer, null, 0, biologicalIndicator: true), start.AddHours(2));

        // L1's BI fails. L2's pass, from a production load, does not keep the sterilizer in use: it is out of use at once.
        var failed = await cssd.PostAsync<LoadDto>($"{Loads}/{l1.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Fail, "BI-L1"));
        failed.Sterilizer.ShouldNotBeNull().OutOfUse.ShouldNotBeNull().FailedLoadId.ShouldBe(l1.Id);
        (await cssd.GetAsync<List<SterilizerStatusDto>>(Sterilizers)).Single(s => s.Name == sterilizer).OutOfUse.ShouldNotBeNull().FailedCycleNumber.ShouldBe(l1.CycleNumber);
        (await RefusedAsync(cssd, Loads, Load(sterilizer, major.Id, 1, biologicalIndicator: true))).ShouldBe("cssd.sterilizer_out_of_use");

        // L3, failed by the look-back, takes no BI result afterwards, and the sterilizer stays out of use.
        (await RefusedAsync(cssd, $"{Loads}/{l3.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Pass, "BI-L3"))).ShouldBe("cssd.bi_load_in_lookback");
        var l3Now = await cssd.GetAsync<LoadDto>($"{Loads}/{l3.Id}");
        (l3Now.Status, l3Now.RecalledByLoadId, l3Now.BiologicalIndicator).ShouldBe((LoadStatus.Failed, l1.Id, IndicatorResult.Pending));
        (await cssd.GetAsync<List<SterilizerStatusDto>>(Sterilizers)).Single(s => s.Name == sterilizer).OutOfUse.ShouldNotBeNull();

        // The failed test cycle, never released itself, shows the recall its look-back made.
        failed.LoadsRecalledInLookBack.ShouldBe(3);
        var report = await cssd.GetAsync<RecallReport>($"{Loads}/{l1.Id}/recall");
        report.RecallRequired.ShouldBeTrue();
        report.Loads.ShouldNotBeNull().Select(l => l.LoadId).ShouldBe([l1.Id, p.Id, l2.Id, l3.Id]);
        report.Loads.Where(l => l.LoadId == p.Id || l.LoadId == l2.Id).ShouldAllBe(l => l.Status == LoadStatus.Failed && l.ReleasedAt != null && l.PacksRecalled == 1);
        report.PacksOnShelfRecalled.ShouldBe(2);

        // An empty BI test cycle run now passes: back in use.
        var requalify = await cssd.PostAsync<LoadDto>(Loads, CssdSterilizers.TestCycle(sterilizer));
        await cssd.PostAsync<LoadDto>($"{Loads}/{requalify.Id}/start");
        await cssd.PostAsync<LoadDto>($"{Loads}/{requalify.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
        (await cssd.PostAsync<LoadDto>($"{Loads}/{requalify.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Pass, "BI-REQ")))
            .Sterilizer.ShouldNotBeNull().OutOfUse.ShouldBeNull();
        (await LoadAsync(l1.Id)).RequalifiedAt.ShouldNotBeNull().ShouldBe((await LoadAsync(requalify.Id)).StartedAt!.Value);
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .CountAsync(e => e.Action == "cssd.sterilizer_requalified" && e.EntityId == l1.Id.ToString(), Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task An_implant_set_saved_without_the_flag_keeps_it_and_unmarking_it_needs_a_reason_and_is_audited_critical()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var code = $"IMP-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var items = new[] { new InstrumentSetItemDto("Cortical screw 4.5 mm", 12) };
        var set = await cssd.PostAsync<InstrumentSetDto>("/api/v1/cssd/sets", new SaveInstrumentSetRequest(
            code, "Orthopaedic implant set", "Orthopaedics", null, SterilizationMethod.Steam, 30, true, null, items, null, IsImplantSet: true));
        set.IsImplantSet.ShouldBeTrue();

        // A save that leaves the flag out (a tab still on the old screen, a script) keeps it.
        await cssd.PutAsync($"/api/v1/cssd/sets/{set.Id}", new SaveInstrumentSetRequest(
            code, "Orthopaedic implant set", "Orthopaedics", null, SterilizationMethod.Steam, 30, true, "Renamed notes", items, set.Version));
        set = await cssd.GetAsync<InstrumentSetDto>($"/api/v1/cssd/sets/{set.Id}");
        set.IsImplantSet.ShouldBeTrue();

        // Unmarking without a reason is refused; the set stays an implant set.
        using (var refused = await cssd.SendRawAsync(HttpMethod.Put, $"/api/v1/cssd/sets/{set.Id}", new SaveInstrumentSetRequest(
                   code, "Orthopaedic implant set", "Orthopaedics", null, SterilizationMethod.Steam, 30, true, null, items, set.Version, IsImplantSet: false)))
        {
            var text = await refused.Content.ReadAsStringAsync(Ct);
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, text);
            System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("code").GetString().ShouldBe("cssd.implant_unmark_reason");
        }

        (await cssd.GetAsync<InstrumentSetDto>($"/api/v1/cssd/sets/{set.Id}")).IsImplantSet.ShouldBeTrue();

        var why = "The plates were taken out of this tray and it is now a plain instrument tray";
        await cssd.PutAsync($"/api/v1/cssd/sets/{set.Id}", new SaveInstrumentSetRequest(
            code, "Orthopaedic implant set", "Orthopaedics", null, SterilizationMethod.Steam, 30, true, null, items, set.Version,
            IsImplantSet: false, ImplantUnmarkReason: why));
        (await cssd.GetAsync<InstrumentSetDto>($"/api/v1/cssd/sets/{set.Id}")).IsImplantSet.ShouldBeFalse();

        await using var scope = server.Services.CreateAsyncScope();
        var entry = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .SingleAsync(e => e.Action == "cssd.implant_set_unmarked" && e.EntityId == set.Id.ToString(), Ct);
        entry.Severity.ShouldBe(AuditSeverity.Critical);
        entry.Summary.ShouldNotBeNull().ShouldContain(why);
    }

    [Fact]
    public async Task A_failed_bi_that_finds_nothing_to_recall_still_writes_the_critical_recall_entry_and_alerts_that_the_sterilizer_is_out_of_use()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        await CssdSterilizers.EnsureInUseAsync(cssd, sterilizer);
        var since = DateTimeOffset.UtcNow.AddMinutes(-1);

        // An empty BI test cycle that fails: no load and no pack follows the sterilizer's last pass, so nothing is recalled.
        var test = await cssd.PostAsync<LoadDto>(Loads, CssdSterilizers.TestCycle(sterilizer));
        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/start");
        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Fail, "BI-F"));

        (await cssd.GetAsync<List<SterilizerStatusDto>>(Sterilizers)).Single(s => s.Name == sterilizer).OutOfUse.ShouldNotBeNull();
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        (await db.Set<AuditEvent>().AsNoTracking().Where(e => e.Action == "cssd.recall" && e.EntityId == test.Id.ToString()).ToListAsync(Ct))
            .ShouldHaveSingleItem().Severity.ShouldBe(AuditSeverity.Critical);
        var alerts = await AlertsAsync(n => n.CreatedAt >= since && n.Title.StartsWith($"CSSD recall: load {test.CycleNumber}"));
        alerts.ShouldNotBeEmpty();
        alerts.ShouldAllBe(a => a.Severity == "critical");
        alerts[0].Body.ShouldNotBeNull().ShouldContain($"{sterilizer} is out of use");
    }

    [Fact]
    public async Task A_sterilizer_no_load_has_named_or_a_new_spelling_takes_only_an_empty_bi_test_cycle_until_one_passes()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var sterilizer = $"Autoclave 7 {suffix}";
        var major = await SetAsync(cssd, "MAJOR-TRAY");

        // New to HC360: a load with packs is refused, an empty BI test cycle is taken.
        (await RefusedAsync(cssd, Loads, Load(sterilizer, major.Id, 1, biologicalIndicator: true))).ShouldBe("cssd.sterilizer_not_qualified");
        var test = await cssd.PostAsync<LoadDto>(Loads, CssdSterilizers.TestCycle(sterilizer));
        var status = (await cssd.GetAsync<List<SterilizerStatusDto>>(Sterilizers)).Single(s => s.Key == SterilizerKeys.Of(sterilizer));
        var outOfUse = status.OutOfUse.ShouldNotBeNull();
        (outOfUse.FailedLoadId, outOfUse.PassesNeeded).ShouldBe((null, 1));
        outOfUse.Message.ShouldContain("no passed biological indicator test cycle on record");

        // Its BI passes: the sterilizer takes loads.
        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/start");
        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Pass, "BI-NEW"));
        (await cssd.PostAsync<LoadDto>(Loads, Load(sterilizer, major.Id, 1, biologicalIndicator: true))).Status.ShouldBe(LoadStatus.Loaded);

        // The same sterilizer typed another way ("07" for "7") is another key, with nothing on record: it escapes nothing.
        (await RefusedAsync(cssd, Loads, Load($"Autoclave 07 {suffix}", major.Id, 1, biologicalIndicator: true))).ShouldBe("cssd.sterilizer_not_qualified");
    }

    [Fact]
    public async Task Two_facilities_with_a_sterilizer_of_the_same_name_never_reach_each_others_look_back_or_monitoring()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        var major = await SetAsync(cssd, "MAJOR-TRAY");
        var annexe = await AnnexeAsync();
        var now = DateTimeOffset.UtcNow;

        // At the main facility: qualified two days ago, a released load with a BI of its own yesterday, and an empty BI test
        // cycle two hours ago.
        await CssdSterilizers.QualifyAsync(server, cssd, sterilizer, now.AddDays(-2));
        var released = await RunAsync(cssd, Load(sterilizer, major.Id, 1, biologicalIndicator: true), now.AddDays(-1));
        released = await cssd.PostAsync<LoadDto>($"{Loads}/{released.Id}/release");
        var test = await RunAsync(cssd, Load(sterilizer, null, 0, biologicalIndicator: true), now.AddHours(-2));

        // At the annexe, a sterilizer of the same name: a BI test cycle that passed after the main facility's released load, and
        // a released load since.
        var annexePass = OtherFacilitysLoad(annexe, sterilizer, now.AddDays(-1).AddHours(2), LoadStatus.Completed, IndicatorResult.Pass, setId: null);
        var annexeReleased = OtherFacilitysLoad(annexe, sterilizer, now.AddHours(-3), LoadStatus.Released, IndicatorResult.Pending, major.Id);
        await SaveAsync(annexePass, annexeReleased);

        // The main facility's BI test fails: its look-back goes back to its own last pass, the qualification, whatever passed at
        // the annexe since, and takes in its own released load and nothing of the annexe's.
        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Fail, "BI-MAIN"));
        var report = await cssd.GetAsync<RecallReport>($"{Loads}/{test.Id}/recall");
        report.Loads.ShouldNotBeNull().Select(l => l.LoadId).ShouldBe([released.Id, test.Id]);
        (await cssd.GetAsync<LoadDto>($"{Loads}/{released.Id}")).RecalledByLoadId.ShouldBe(test.Id);
        var annexeNow = await LoadAsync(annexeReleased.Id);
        (annexeNow.Status, annexeNow.RecalledByLoadId).ShouldBe((LoadStatus.Released, null));
        (await PackStatusesAsync(annexeReleased.Packs[0].Id)).ShouldBe([PackStatus.Available]);

        // The main facility requalifies its sterilizer; then the annexe's BI of the same name fails, with no test cycle run since.
        // The main facility's sterilizer stays in use.
        await CssdSterilizers.EnsureInUseAsync(cssd, sterilizer);
        var annexeFailed = OtherFacilitysLoad(annexe, sterilizer, DateTimeOffset.UtcNow.AddMinutes(-50), LoadStatus.Failed, IndicatorResult.Fail, setId: null);
        await SaveAsync(annexeFailed);
        (await cssd.GetAsync<List<SterilizerStatusDto>>(Sterilizers)).Single(s => s.Name == sterilizer).OutOfUse.ShouldBeNull();

        // Read outside any facility (the facility filter off, as for a Super Administrator in none), a load still sees only its
        // own facility's sterilizer; and nothing that changes a sterilizer's monitoring is done outside a facility.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var loads = scope.ServiceProvider.GetRequiredService<SterilizationService>();
            (await loads.GetAsync(released.Id, Ct)).Value.Sterilizer.ShouldNotBeNull().OutOfUse.ShouldBeNull();
            (await loads.SterilizersAsync(Ct)).ShouldBeEmpty();
            (await loads.RecordBiologicalIndicatorAsync(annexeReleased.Id, new BiologicalIndicatorRequest(IndicatorResult.Fail, "BI-X"), Ct))
                .Error.ShouldNotBeNull().Code.ShouldBe("facility.required");
            (await loads.ReleaseAsync(released.Id, Ct)).Error.ShouldNotBeNull().Code.ShouldBe("facility.required");
            (await loads.StartAsync(released.Id, Ct)).Error.ShouldNotBeNull().Code.ShouldBe("facility.required");
            (await loads.ReleaseEarlyAsync(released.Id, new EarlyReleaseRequest(Reason), Ct)).Error.ShouldNotBeNull().Code.ShouldBe("facility.required");
        }

        (await LoadAsync(annexeReleased.Id)).BiologicalIndicator.ShouldBe(IndicatorResult.Pending);
    }

    [Fact]
    public async Task A_released_load_whose_cycle_record_no_longer_shows_a_valid_cycle_recalls_its_own_packs_when_its_bi_fails()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        var major = await SetAsync(cssd, "MAJOR-TRAY");
        var theatre = await DepartmentAsync(cssd);
        var now = DateTimeOffset.UtcNow;
        await CssdSterilizers.QualifyAsync(server, cssd, sterilizer, now.AddDays(-1));

        // An earlier load goes out, then this one, with a BI of its own; one of its packs goes to the theatre. Its stored
        // readings then lack the exposure (a row from before it was recorded).
        var earlier = await RunAsync(cssd, Load(sterilizer, major.Id, 1, biologicalIndicator: true), now.AddHours(-4));
        earlier = await cssd.PostAsync<LoadDto>($"{Loads}/{earlier.Id}/release");
        var load = await RunAsync(cssd, Load(sterilizer, major.Id, 2, biologicalIndicator: true), now.AddHours(-3));
        load = await cssd.PostAsync<LoadDto>($"{Loads}/{load.Id}/release");
        var issued = (await cssd.PostAsync<List<SetIssueDto>>(Issues, new IssuePacksRequest(theatre, null, "Scrub nurse", [load.Packs[0].Id]))).Single();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<SterilizationLoad>().IgnoreQueryFilters()
                .Where(l => l.Id == load.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.ExposureMinutes, (int?)null), Ct)).ShouldBe(1);
        }

        var since = DateTimeOffset.UtcNow;
        var failed = await cssd.PostAsync<LoadDto>($"{Loads}/{load.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Fail, "BI-OLD"));

        // Its own recall runs as for any released load whose BI fails: packs pulled back, the issue flagged, one alert and one
        // critical audit entry. Its BI does not test the sterilizer: no look-back, and it stays in use.
        failed.Status.ShouldBe(LoadStatus.Failed);
        (await PackStatusesAsync(load.Packs[0].Id, load.Packs[1].Id)).ShouldAllBe(s => s == PackStatus.Recalled);
        var report = await cssd.GetAsync<RecallReport>($"{Loads}/{load.Id}/recall");
        (report.RecallRequired, report.Loads.ShouldNotBeNull().Count).ShouldBe((true, 1));
        report.Issues.ShouldHaveSingleItem().IssueId.ShouldBe(issued.Id);
        report.Issues[0].RecallFlaggedAt.ShouldNotBeNull();
        (await cssd.GetAsync<LoadDto>($"{Loads}/{earlier.Id}")).Status.ShouldBe(LoadStatus.Released);
        (await cssd.GetAsync<List<SterilizerStatusDto>>(Sterilizers)).Single(s => s.Name == sterilizer).OutOfUse.ShouldBeNull();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<AuditEvent>().AsNoTracking().SingleAsync(e => e.Action == "cssd.recall" && e.EntityId == load.Id.ToString(), Ct))
                .Severity.ShouldBe(AuditSeverity.Critical);
            var alerts = await AlertsAsync(n => n.CreatedAt >= since && n.Title == $"CSSD recall: load {load.CycleNumber}");
            alerts.ShouldNotBeEmpty();
            alerts.ShouldAllBe(a => a.Severity == "critical" && a.Body!.Contains("2 packs pulled back"));
        }
    }

    [Fact]
    public async Task A_bi_unread_past_the_longest_incubation_no_longer_releases_the_loads_after_it_and_cssd_is_told_once()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        var major = await SetAsync(cssd, "MAJOR-TRAY");

        // Three days ago in India: the sterilizer was qualified the day before; a BI test cycle ran at 09:00, its BI never read;
        // a load without a BI ran at 10:00.
        var day = IndiaClock.LocalDate(DateTimeOffset.UtcNow).AddDays(-3);
        await CssdSterilizers.QualifyAsync(server, cssd, sterilizer, IndiaClock.AtLocal(day.AddDays(-1), new TimeOnly(9, 0)));
        var test = await RunAsync(cssd, Load(sterilizer, major.Id, 1, biologicalIndicator: true), IndiaClock.AtLocal(day, new TimeOnly(9, 0)),
            completedAt: IndiaClock.AtLocal(day, new TimeOnly(9, 45)));
        var load = await RunAsync(cssd, Load(sterilizer, major.Id, 1), IndiaClock.AtLocal(day, new TimeOnly(10, 0)));

        // The test's BI is unread past 48 hours: it no longer counts, and the load is held.
        load.Hold.ShouldNotBeNull().Code.ShouldBe("cssd.bi_overdue");
        (await RefusedAsync(cssd, $"{Loads}/{load.Id}/release", null)).ShouldBe("cssd.bi_overdue");

        // The job tells the CSSD staff who record BIs, once.
        var since = DateTimeOffset.UtcNow;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var loads = scope.ServiceProvider.GetRequiredService<SterilizationService>();
            (await loads.NotifyOverdueBiologicalIndicatorsAsync(Ct)).ShouldBeGreaterThan(0);
            await loads.NotifyOverdueBiologicalIndicatorsAsync(Ct);
        }

        // The mark that CSSD was told is saved with its one alert on the outbox, so the alert is never lost once the mark stops
        // the job from telling again: a delivery that fails is tried again.
        var marked = await LoadAsync(test.Id);
        marked.BiOverdueAlertedAt.ShouldNotBeNull();
        (await QueuedAlertsAsync($"/cssd/loads/{test.Id}")).ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            m => m.FacilityId.ShouldBe(marked.FacilityId),
            m => m.Read<CssdAlert>().Permission.ShouldBe(SupportServicesPermissions.CssdRelease));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var alerts = await AlertsAsync(n => n.CreatedAt >= since && n.Title == $"Biological indicator of load {test.CycleNumber} not read");
            alerts.ShouldNotBeEmpty();
            alerts.GroupBy(a => a.UserId).ShouldAllBe(g => g.Count() == 1);
            alerts.ShouldAllBe(a => a.Severity == "warning" && a.Link == $"/cssd/loads/{test.Id}");
            (await db.Set<AuditEvent>().AsNoTracking().CountAsync(e => e.Action == "cssd.bi_overdue" && e.EntityId == test.Id.ToString(), Ct)).ShouldBe(1);
        }

        // Read at last, and passed: the load it covers goes out.
        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Pass, "BI-LATE"));
        (await cssd.PostAsync<LoadDto>($"{Loads}/{load.Id}/release")).Status.ShouldBe(LoadStatus.Released);
    }

    [Fact]
    public async Task A_release_and_a_failed_bi_of_the_same_sterilizer_take_turns_and_the_load_never_stays_out()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        var major = await SetAsync(cssd, "MAJOR-TRAY");
        var now = DateTimeOffset.UtcNow;
        await CssdSterilizers.QualifyAsync(server, cssd, sterilizer, now.AddDays(-1));
        var test = await RunAsync(cssd, Load(sterilizer, null, 0, biologicalIndicator: true), now.AddHours(-2));
        var load = await RunAsync(cssd, Load(sterilizer, major.Id, 2, biologicalIndicator: true), now.AddHours(-1));
        load.Hold.ShouldBeNull("it carries a BI of its own: it goes out on its chemical indicator");

        // Hold the sterilizer's lock, send the release and the failed BI, and let them go only once both wait for it.
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facilityId = await db.Set<SterilizationLoad>().IgnoreQueryFilters().Where(l => l.Id == load.Id).Select(l => l.FacilityId).SingleAsync(Ct);
        var key = SterilizationService.SterilizerLockKey(facilityId, SterilizerKeys.Of(sterilizer));
        HttpResponseMessage released, failed;
        await using (var holding = await db.Database.BeginTransactionAsync(Ct))
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({key})", Ct);
            var release = cssd.SendRawAsync(HttpMethod.Post, $"{Loads}/{load.Id}/release");
            var bi = cssd.SendRawAsync(HttpMethod.Post, $"{Loads}/{test.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Fail, "BI-RACE"));
            await WaitersAsync(key, 2);
            await holding.RollbackAsync(Ct);
            (released, failed) = (await release, await bi);
        }

        using (released)
        using (failed)
        {
            // The failed BI is recorded; the release either went first (and its load is then recalled) or is refused.
            failed.StatusCode.ShouldBe(HttpStatusCode.OK, await failed.Content.ReadAsStringAsync(Ct));
            released.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity);
        }

        var after = await cssd.GetAsync<LoadDto>($"{Loads}/{load.Id}");
        (after.Status, after.RecalledByLoadId).ShouldBe((LoadStatus.Failed, test.Id));
        after.Packs.ShouldAllBe(p => p.Status == PackStatus.Recalled || p.Status == PackStatus.Reprocess);
    }

    [Fact]
    public async Task A_completed_bi_test_cycle_is_not_aborted_once_a_load_went_out_on_it()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        var major = await SetAsync(cssd, "MAJOR-TRAY");
        var now = SameIndiaDay(hoursBack: 3);
        await CssdSterilizers.QualifyAsync(server, cssd, sterilizer, now.AddDays(-1));

        // Today's BI test cycle, its BI still incubating, and a load without a BI of its own that goes out on it.
        var test = await RunAsync(cssd, Load(sterilizer, null, 0, biologicalIndicator: true), now.AddHours(-3));
        var load = await RunAsync(cssd, Load(sterilizer, major.Id, 1), now.AddHours(-2));
        load.Hold.ShouldBeNull("today's BI test cycle covers it");
        (await cssd.PostAsync<LoadDto>($"{Loads}/{load.Id}/release")).Status.ShouldBe(LoadStatus.Released);

        // The test cycle is no longer aborted: the load went out on it. Its BI is recorded instead, and it still counts.
        (await RefusedAsync(cssd, $"{Loads}/{test.Id}/abort", new FailLoadRequest("Printout shows a pressure dip")))
            .ShouldBe(SterilizationService.TestCycleReliedOn);
        (await cssd.GetAsync<LoadDto>($"{Loads}/{test.Id}")).Status.ShouldBe(LoadStatus.Completed);
        (await RunAsync(cssd, Load(sterilizer, major.Id, 1), now.AddHours(-1))).Hold.ShouldBeNull();

        // A test cycle nothing has gone out on since it completed is aborted, as before.
        var second = await RunAsync(cssd, Load(sterilizer, null, 0, biologicalIndicator: true), now.AddMinutes(-50));
        (await cssd.PostAsync<LoadDto>($"{Loads}/{second.Id}/abort", new FailLoadRequest("Door seal fault at the end of the cycle")))
            .Status.ShouldBe(LoadStatus.Failed);
    }

    [Fact]
    public async Task After_a_failed_bi_a_test_cycle_still_incubating_keeps_the_sterilizer_out_of_use_until_it_is_read_or_aborted()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        var major = await SetAsync(cssd, "MAJOR-TRAY");
        var now = DateTimeOffset.UtcNow;
        await CssdSterilizers.QualifyAsync(server, cssd, sterilizer, now.AddDays(-1));

        // The BI of an empty test cycle fails: the sterilizer is out of use.
        var failed = await RunAsync(cssd, Load(sterilizer, null, 0, biologicalIndicator: true), now.AddHours(-6));
        await cssd.PostAsync<LoadDto>($"{Loads}/{failed.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Fail, "BI-F"));

        // Two test cycles run after it: the first's BI still incubating, the second's read as passed. The first may yet fail, so
        // the pass after it does not bring the sterilizer back.
        var unread = await cssd.PostAsync<LoadDto>(Loads, Load(sterilizer, null, 0, biologicalIndicator: true));
        await cssd.PostAsync<LoadDto>($"{Loads}/{unread.Id}/start");
        await cssd.PostAsync<LoadDto>($"{Loads}/{unread.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
        var passed = await cssd.PostAsync<LoadDto>(Loads, Load(sterilizer, null, 0, biologicalIndicator: true));
        await cssd.PostAsync<LoadDto>($"{Loads}/{passed.Id}/start");
        await cssd.PostAsync<LoadDto>($"{Loads}/{passed.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
        await cssd.PostAsync<LoadDto>($"{Loads}/{passed.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Pass, "BI-P"));
        (await cssd.GetAsync<List<SterilizerStatusDto>>(Sterilizers)).Single(s => s.Name == sterilizer).OutOfUse.ShouldNotBeNull()
            .ShouldSatisfyAllConditions(o => o.FailedCycleNumber.ShouldBe(failed.CycleNumber), o => o.Passes.ShouldBe(0));
        (await RefusedAsync(cssd, Loads, Load(sterilizer, major.Id, 1, biologicalIndicator: true))).ShouldBe("cssd.sterilizer_out_of_use");
        (await LoadAsync(failed.Id)).RequalifiedAt.ShouldBeNull();

        // Aborted (nothing has gone out since it completed), it no longer holds the count: the pass after it brings the sterilizer
        // back, and the failed load keeps when, audited with the test cycle that passed.
        (await cssd.PostAsync<LoadDto>($"{Loads}/{unread.Id}/abort", new FailLoadRequest("Door seal found torn at unloading"))).Status.ShouldBe(LoadStatus.Failed);
        (await cssd.GetAsync<List<SterilizerStatusDto>>(Sterilizers)).Single(s => s.Name == sterilizer).OutOfUse.ShouldBeNull();
        (await LoadAsync(failed.Id)).RequalifiedAt.ShouldNotBeNull().ShouldBe((await LoadAsync(passed.Id)).StartedAt!.Value);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var requalified = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
                .Where(e => e.Action == "cssd.sterilizer_requalified" && e.EntityId == failed.Id.ToString()).ToListAsync(Ct);
            requalified.ShouldHaveSingleItem().Summary.ShouldNotBeNull().ShouldContain($"BI test cycle {passed.CycleNumber} passed");
        }

        (await cssd.PostAsync<LoadDto>(Loads, Load(sterilizer, major.Id, 1))).Status.ShouldBe(LoadStatus.Loaded);
    }

    [Fact]
    public async Task A_sterilizer_runs_one_cycle_at_a_time_so_bi_test_cycles_side_by_side_never_make_up_a_requalification()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        var other = $"Autoclave {Guid.NewGuid():N}";
        var now = DateTimeOffset.UtcNow;
        await CssdSterilizers.QualifyAsync(server, cssd, sterilizer, now.AddDays(-1));
        await CssdSterilizers.EnsureInUseAsync(cssd, other);

        // A BI fails, and the failure asks for two passes in a row before the sterilizer takes loads again.
        var failed = await RunAsync(cssd, Load(sterilizer, null, 0, biologicalIndicator: true), now.AddHours(-6));
        await cssd.PostAsync<LoadDto>($"{Loads}/{failed.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Fail, "BI-F"));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<SterilizationLoad>().IgnoreQueryFilters()
                .Where(l => l.Id == failed.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.RequalificationPasses, 2), Ct)).ShouldBe(1);
        }

        // Two empty BI test cycles are loaded. The first runs, and the second does not start beside it: run side by side, their
        // two passes would count as two cycles in a row. Another sterilizer starts a cycle of its own meanwhile.
        var first = await cssd.PostAsync<LoadDto>(Loads, CssdSterilizers.TestCycle(sterilizer));
        var second = await cssd.PostAsync<LoadDto>(Loads, CssdSterilizers.TestCycle(sterilizer));
        await cssd.PostAsync<LoadDto>($"{Loads}/{first.Id}/start");
        (await RefusedAsync(cssd, $"{Loads}/{second.Id}/start", null)).ShouldBe(SterilizationService.SterilizerRunning);
        (await cssd.GetAsync<LoadDto>($"{Loads}/{second.Id}")).Status.ShouldBe(LoadStatus.Loaded);
        var elsewhere = await cssd.PostAsync<LoadDto>(Loads, CssdSterilizers.TestCycle(other));
        (await cssd.PostAsync<LoadDto>($"{Loads}/{elsewhere.Id}/start")).Status.ShouldBe(LoadStatus.Running);

        // Run one after the other, each passes, and the two bring the sterilizer back.
        await cssd.PostAsync<LoadDto>($"{Loads}/{first.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
        (await cssd.PostAsync<LoadDto>($"{Loads}/{second.Id}/start")).Status.ShouldBe(LoadStatus.Running);
        await cssd.PostAsync<LoadDto>($"{Loads}/{second.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
        await cssd.PostAsync<LoadDto>($"{Loads}/{first.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Pass, "BI-1"));
        (await cssd.GetAsync<List<SterilizerStatusDto>>(Sterilizers)).Single(s => s.Name == sterilizer).OutOfUse.ShouldNotBeNull()
            .ShouldSatisfyAllConditions(o => o.Passes.ShouldBe(1), o => o.PassesNeeded.ShouldBe(2));
        await cssd.PostAsync<LoadDto>($"{Loads}/{second.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Pass, "BI-2"));
        (await cssd.GetAsync<List<SterilizerStatusDto>>(Sterilizers)).Single(s => s.Name == sterilizer).OutOfUse.ShouldBeNull();
        (await LoadAsync(failed.Id)).RequalifiedAt.ShouldNotBeNull().ShouldBe((await LoadAsync(second.Id)).StartedAt!.Value);
    }

    [Fact]
    public async Task A_test_cycle_whose_pass_brought_the_sterilizer_back_is_not_aborted_and_an_aborted_cycle_takes_no_bi_result()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        var now = DateTimeOffset.UtcNow;
        await CssdSterilizers.QualifyAsync(server, cssd, sterilizer, now.AddDays(-1));

        // A BI fails, and the next empty BI test cycle passes: the sterilizer is back in use, and the failed load keeps when.
        var failed = await RunAsync(cssd, Load(sterilizer, null, 0, biologicalIndicator: true), now.AddHours(-6));
        await cssd.PostAsync<LoadDto>($"{Loads}/{failed.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Fail, "BI-F"));
        var passed = await cssd.PostAsync<LoadDto>(Loads, Load(sterilizer, null, 0, biologicalIndicator: true));
        await cssd.PostAsync<LoadDto>($"{Loads}/{passed.Id}/start");
        await cssd.PostAsync<LoadDto>($"{Loads}/{passed.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
        await cssd.PostAsync<LoadDto>($"{Loads}/{passed.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Pass, "BI-P"));
        (await LoadAsync(failed.Id)).RequalifiedAt.ShouldNotBeNull().ShouldBe((await LoadAsync(passed.Id)).StartedAt!.Value);

        // Nothing has gone out since, but the requalification on record relies on that pass: the test cycle is not aborted.
        (await RefusedAsync(cssd, $"{Loads}/{passed.Id}/abort", new FailLoadRequest("Door seal found torn at unloading")))
            .ShouldBe(SterilizationService.TestCycleRequalified);
        (await cssd.GetAsync<LoadDto>($"{Loads}/{passed.Id}")).Status.ShouldBe(LoadStatus.Completed);

        // A test cycle aborted after it completed takes no BI result, failed or passed: it does not test the sterilizer, and it
        // starts no look-back. The sterilizer stays in use.
        var aborted = await cssd.PostAsync<LoadDto>(Loads, Load(sterilizer, null, 0, biologicalIndicator: true));
        await cssd.PostAsync<LoadDto>($"{Loads}/{aborted.Id}/start");
        await cssd.PostAsync<LoadDto>($"{Loads}/{aborted.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
        (await cssd.PostAsync<LoadDto>($"{Loads}/{aborted.Id}/abort", new FailLoadRequest("Chart recorder stopped mid-cycle"))).Status.ShouldBe(LoadStatus.Failed);
        (await RefusedAsync(cssd, $"{Loads}/{aborted.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Fail, "BI-X")))
            .ShouldBe(SterilizationLoad.BiResultOnFailedLoad);
        (await cssd.GetAsync<List<SterilizerStatusDto>>(Sterilizers)).Single(s => s.Name == sterilizer).OutOfUse.ShouldBeNull();
    }

    [Fact]
    public async Task An_abort_of_a_bi_test_cycle_and_a_release_on_it_take_turns_and_never_both_go()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        var major = await SetAsync(cssd, "MAJOR-TRAY");
        var now = SameIndiaDay(hoursBack: 2);
        await CssdSterilizers.QualifyAsync(server, cssd, sterilizer, now.AddDays(-1));
        var test = await RunAsync(cssd, Load(sterilizer, null, 0, biologicalIndicator: true), now.AddHours(-2));
        var load = await RunAsync(cssd, Load(sterilizer, major.Id, 2), now.AddHours(-1));
        load.Hold.ShouldBeNull("today's BI test cycle covers it");

        // Hold the sterilizer's lock, send the release and the abort of the test cycle it goes out on, and let them go only once
        // both wait for it.
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facilityId = await db.Set<SterilizationLoad>().IgnoreQueryFilters().Where(l => l.Id == load.Id).Select(l => l.FacilityId).SingleAsync(Ct);
        var key = SterilizationService.SterilizerLockKey(facilityId, SterilizerKeys.Of(sterilizer));
        HttpResponseMessage released, aborted;
        await using (var holding = await db.Database.BeginTransactionAsync(Ct))
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({key})", Ct);
            var release = cssd.SendRawAsync(HttpMethod.Post, $"{Loads}/{load.Id}/release");
            var abort = cssd.SendRawAsync(HttpMethod.Post, $"{Loads}/{test.Id}/abort", new FailLoadRequest("Printout shows a pressure dip"));
            await WaitersAsync(key, 2);
            await holding.RollbackAsync(Ct);
            (released, aborted) = (await release, await abort);
        }

        // Whichever went first, the other is refused: the load never stays out on an aborted BI test cycle.
        using (released)
        using (aborted)
        {
            new[] { released.StatusCode, aborted.StatusCode }.Count(s => s == HttpStatusCode.OK).ShouldBe(1,
                $"release: {await released.Content.ReadAsStringAsync(Ct)}; abort: {await aborted.Content.ReadAsStringAsync(Ct)}");
            if (released.IsSuccessStatusCode)
            {
                System.Text.Json.JsonDocument.Parse(await aborted.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString()
                    .ShouldBe(SterilizationService.TestCycleReliedOn);
            }
        }

        var (loadAfter, testAfter) = (await cssd.GetAsync<LoadDto>($"{Loads}/{load.Id}"), await cssd.GetAsync<LoadDto>($"{Loads}/{test.Id}"));
        (loadAfter.Status == LoadStatus.Released && testAfter.Status == LoadStatus.Failed).ShouldBeFalse();
    }

    /// <summary>
    /// Creates the load, starts it at <paramref name="startedAt"/> (dated back) and completes it within the validated parameters,
    /// its completion dated back too when <paramref name="completedAt"/> is given.
    /// </summary>
    [Fact]
    public async Task A_bi_failure_recorded_before_the_update_is_closed_as_of_the_next_pass_of_its_sterilizer_or_its_own_time()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var main = (await cssd.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var annexe = await AnnexeAsync();
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        var other = $"Autoclave {Guid.NewGuid():N}";
        var start = DateTimeOffset.UtcNow.AddDays(-3);

        // Before the update, at the annexe: a sterilizer's BI failed and a BI test cycle passed on it a day later; another
        // sterilizer's BI failed with nothing passed since. Neither failure has a requalification on record. At the main
        // facility, a sterilizer of the same name passed two hours after the first failure.
        var failed = OtherFacilitysLoad(annexe, sterilizer, start, LoadStatus.Failed, IndicatorResult.Fail, setId: null);
        var passed = OtherFacilitysLoad(annexe, sterilizer, start.AddDays(1), LoadStatus.Completed, IndicatorResult.Pass, setId: null);
        var lone = OtherFacilitysLoad(annexe, other, start, LoadStatus.Failed, IndicatorResult.Fail, setId: null);
        var elsewhere = OtherFacilitysLoad(main, sterilizer, start.AddHours(2), LoadStatus.Completed, IndicatorResult.Pass, setId: null);
        await SaveAsync(failed, passed, lone, elsewhere);
        (await LoadAsync(failed.Id)).RequalifiedAt.ShouldBeNull();

        // The update closes each failure: the first as of the pass after it at its own facility, the second as of its own BI
        // reading. Run again, it changes nothing.
        for (var run = 0; run < 2; run++)
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database.ExecuteSqlRawAsync(CssdBiologicalMonitoring.CloseEarlierFailuresSql, Ct);
        }

        (await LoadAsync(failed.Id)).RequalifiedAt.ShouldBe((await LoadAsync(passed.Id)).StartedAt);
        (await LoadAsync(lone.Id)).RequalifiedAt.ShouldBe((await LoadAsync(lone.Id)).BiologicalReadAt);
        (await LoadAsync(passed.Id)).RequalifiedAt.ShouldBeNull("a pass is no failure to close");
    }

    private async Task<LoadDto> RunAsync(ApiClient cssd, CreateLoadRequest request, DateTimeOffset startedAt, DateTimeOffset? completedAt = null)
    {
        var load = await cssd.PostAsync<LoadDto>(Loads, request);
        await cssd.PostAsync<LoadDto>($"{Loads}/{load.Id}/start");
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<SterilizationLoad>().IgnoreQueryFilters()
                .Where(l => l.Id == load.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.StartedAt, startedAt).SetProperty(l => l.LoadedAt, startedAt.AddMinutes(-15)), Ct)).ShouldBe(1);
        }

        var completed = await cssd.PostAsync<LoadDto>($"{Loads}/{load.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
        if (completedAt is not { } at)
        {
            return completed;
        }

        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<SterilizationLoad>().IgnoreQueryFilters()
                .Where(l => l.Id == load.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.CompletedAt, at), Ct)).ShouldBe(1);
        }

        return await cssd.GetAsync<LoadDto>($"{Loads}/{load.Id}");
    }

    /// <summary>Loads written straight to the database, as another facility's are found there.</summary>
    private async Task SaveAsync(params SterilizationLoad[] loads)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        db.AddRange(loads);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// The in-app alerts that match, once the outbox has delivered them (it looks every two seconds); empty if none came within a
    /// minute. The alerts of one delivery are saved together, so they are all there or none is.
    /// </summary>
    private async Task<List<UserNotification>> AlertsAsync(Expression<Func<UserNotification, bool>> which)
    {
        for (var waited = TimeSpan.Zero; ; waited += TimeSpan.FromSeconds(1))
        {
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var alerts = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserNotification>().AsNoTracking()
                    .Where(which).ToListAsync(Ct);
                if (alerts.Count > 0 || waited >= TimeSpan.FromMinutes(1))
                {
                    return alerts;
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        }
    }

    /// <summary>The CSSD alerts queued on the outbox that link to <paramref name="link"/>, delivered or not.</summary>
    private async Task<List<OutboxMessage>> QueuedAlertsAsync(string link)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var queued = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Type == SterilizationService.AlertType).ToListAsync(Ct);
        return [.. queued.Where(m => m.Read<CssdAlert>().Link == link)];
    }

    private async Task<SterilizationLoad> LoadAsync(Guid loadId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<SterilizationLoad>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(l => l.Id == loadId, Ct);
    }

    /// <summary>Waits until <paramref name="count"/> sessions wait for the advisory lock <paramref name="key"/>.</summary>
    private async Task WaitersAsync(long key, int count)
    {
        var (high, low) = ((long)(uint)(key >> 32), (long)(uint)key);
        var until = DateTimeOffset.UtcNow.AddSeconds(30);
        while (true)
        {
            await using var scope = server.Services.CreateAsyncScope();
            var waiting = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND classid::bigint = {high} AND objid::bigint = {low} AND objsubid = 1")
                .SingleAsync(Ct);
            if (waiting >= count)
            {
                return;
            }

            DateTimeOffset.UtcNow.ShouldBeLessThan(until, $"{count} requests should wait for the sterilizer's lock; {waiting} do");
            await Task.Delay(50, Ct);
        }
    }

    /// <summary>An annexe of the hospital, out of use, for loads written straight to the database.</summary>
    private async Task<Guid> AnnexeAsync()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var letters = new string([.. Guid.NewGuid().ToString("N").Where(char.IsLetter).Take(4)]).PadRight(4, 'x');
        var created = await admin.PostAsync<Created>("/api/v1/masters/facilities", new SaveFacilityRequest(
            ("CS" + letters).ToUpperInvariant(), "Nana Hospitals Annexe " + letters, null, new Address { City = "Chennai", PinCode = "600002" },
            null, null, null, null, null, null, null, null, null, null, IsActive: false, null));
        return created.Id;
    }

    /// <summary>A steam load of another facility's sterilizer, run within the validated parameters, as it is in its database.</summary>
    private static SterilizationLoad OtherFacilitysLoad(Guid facilityId, string sterilizer, DateTimeOffset startedAt, LoadStatus status, IndicatorResult bi, Guid? setId)
    {
        var cycle = $"AX{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var load = new SterilizationLoad
        {
            FacilityId = facilityId,
            CycleNumber = cycle,
            SterilizerName = sterilizer,
            Method = SterilizationMethod.Steam,
            CarriesBiologicalIndicator = true,
            LoadedAt = startedAt.AddMinutes(-15),
            StartedAt = startedAt,
            CompletedAt = startedAt.AddMinutes(45),
            TemperatureC = 134m,
            PressureKpa = 210m,
            ExposureMinutes = 4,
            ChemicalIndicator = IndicatorResult.Pass,
            BiologicalIndicator = bi,
            BiologicalReadAt = bi == IndicatorResult.Pending ? null : startedAt.AddMinutes(50),
            Status = status,
            ReleasedAt = status == LoadStatus.Released ? startedAt.AddHours(1) : null,
            FailureReason = status == LoadStatus.Failed ? "Biological indicator failed." : null,
        };
        if (setId is { } set)
        {
            load.Packs.Add(new SterilePack
            {
                FacilityId = facilityId,
                LoadId = load.Id,
                InstrumentSetId = set,
                PackNumber = $"{cycle}-001",
                ShelfLifeDays = 7,
                Status = status == LoadStatus.Released ? PackStatus.Available : PackStatus.InProcess,
                SterileUntil = status == LoadStatus.Released ? DateOnly.FromDateTime(startedAt.UtcDateTime).AddDays(7) : null,
            });
        }

        return load;
    }

    private static CreateLoadRequest Load(string sterilizer, Guid? setId, int packs, bool biologicalIndicator = false) =>
        new(sterilizer, SterilizationMethod.Steam, "134 °C instruments", false, null, null,
            setId is { } id && packs > 0 ? [new LoadPackInput(id, packs)] : [], biologicalIndicator);

    /// <summary>The code of a refusal (422), or the status of an answer that was not one.</summary>
    private static async Task<string?> RefusedAsync(ApiClient cssd, string path, object? body)
    {
        using var response = await cssd.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, text);
        return System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("code").GetString();
    }

    private async Task<List<PackStatus>> PackStatusesAsync(params Guid[] packIds)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<SterilePack>().IgnoreQueryFilters()
            .Where(p => packIds.Contains(p.Id)).Select(p => p.Status).ToListAsync(Ct);
    }

    private static async Task<InstrumentSetDto> SetAsync(ApiClient cssd, string code) =>
        (await cssd.GetAsync<List<InstrumentSetDto>>("/api/v1/cssd/sets")).Single(s => s.Code == code);

    private static async Task<Guid> DepartmentAsync(ApiClient api) =>
        (await api.GetAsync<List<LookupItem>>("/api/v1/masters/lookups/departments"))[0].Id;

    /// <summary>
    /// "Now" for a test whose loads must run on one India day, with the BI test cycle <paramref name="hoursBack"/> hours
    /// earlier: the real time, unless that many hours back is already yesterday in India (just after midnight), when the
    /// test's day is the evening before, ending at 23:50.
    /// </summary>
    private static DateTimeOffset SameIndiaDay(int hoursBack)
    {
        var now = DateTimeOffset.UtcNow;
        var midnight = IndiaClock.AtLocal(IndiaClock.LocalDate(now), TimeOnly.MinValue);
        return now.AddHours(-hoursBack) >= midnight ? now : midnight.AddMinutes(-10);
    }

    private sealed record LookupItem(Guid Id, string Code, string Name);

    private sealed record Created(Guid Id);
}
