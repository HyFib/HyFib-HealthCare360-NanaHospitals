using System.Globalization;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Rpm;
using HyFib.HealthCare360.Modules.VirtualCare.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Remote monitoring alerts that reach nobody, or that nobody acknowledges (SRS RPM-03, gap review P1), over the real API
/// and the module's job:
/// <list type="bullet">
/// <item>a critical alert left unacknowledged climbs, once per level and once only, to the head of the primary clinician's
/// department and then to the facility's escalation contacts, each a different audience from the care team paged when it was
/// raised, each level recorded on the alert and audited; an acknowledged, resolved or paused one climbs nowhere, another
/// facility's alerts keep to its own time and its own people, and two servers climbing at the same moment climb it once;
/// a reading saved at the moment the job climbs an alert is kept. Before, the care team was paged once and nothing followed;</item>
/// <item>an alert that can page nobody by SMS records why, and the facility's alert handlers are told so at once; a member
/// with no mobile number is named on the alert and told in-app. Before, paging skipped them in silence.</item>
/// </list>
/// The escalation job runs every minute on the test server too: the test moves an alert's raising back and runs the job's
/// pass itself, and reads what the database holds, whichever of the two climbed a level.
/// </summary>
public sealed class RpmAlertEscalationTests(HospitalServer server)
{
    private const string AlertTemplate = "rpm.alert";
    private const string EscalationTemplate = "rpm.alert_escalation";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_unacknowledged_critical_alert_climbs_once_per_level_each_to_someone_new_and_an_acknowledged_one_climbs_nowhere()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var team = await ScenarioAsync(hospitalAdmin);

        // Two patients, each with a critical systolic reading; the second's alert is acknowledged at once.
        var left = await MonitoredAsync(doctor, frontOffice, [team.Primary, team.TeamNurse], team.Primary);
        var seen = await MonitoredAsync(doctor, frontOffice, [team.Primary, team.TeamNurse], team.Primary);
        var alert = await CriticalAlertAsync(nurse, doctor, left.EnrollmentId);
        var acknowledged = await CriticalAlertAsync(nurse, doctor, seen.EnrollmentId);
        await doctor.PostAsync($"/api/v1/rpm/alerts/{acknowledged.Id}/acknowledge", new AlertActionRequest("Called the patient; repeat reading advised."));
        (await PagesAsync(left.Uhid)).Count.ShouldBe(4, "the care team paged when it was raised: two people, SMS and WhatsApp");

        // Raised 16 minutes ago and nobody acknowledged it: the job sends it to the head of the primary clinician's department,
        // who is not of the care team, by SMS and WhatsApp (the care team's template: the hospital has set up no other) and in HC360.
        await RaisedAgoAsync(alert.Id, TimeSpan.FromMinutes(16));
        await RaisedAgoAsync(acknowledged.Id, TimeSpan.FromMinutes(16));
        await RunJobAsync();
        var first = await AlertAsync(doctor, alert);
        (first.EscalationLevel, first.Status).ShouldBe((RpmEscalation.DepartmentHead, RpmAlertStatus.Open));
        first.Escalations.ShouldNotBeNull().ShouldContain($"level 1, the head of department {team.HeadName} paged by SMS and WhatsApp and told in HC360.");
        var headPages = (await PagesAsync(left.Uhid)).Where(p => p.To == team.HeadPhone).ToList();
        headPages.Select(p => (p.Channel, p.Template)).ShouldBe(
            [(NotificationChannel.Sms, AlertTemplate), (NotificationChannel.WhatsApp, AlertTemplate)], ignoreOrder: true);
        headPages.ShouldAllBe(p => p.Reading == "Critical: Systolic BP 192 mmHg", "the reading alone, in the care team's template");
        (await EscalationAuditAsync(alert.Id)).Select(e => (e.Level, e.Severity)).ShouldBe([(1, AuditSeverity.Critical)]);
        var headNotice = (await EscalationNoticesAsync(alert, team.HeadAccount)).ShouldHaveSingleItem();
        headNotice.Body.ShouldNotBeNull().ShouldEndWith("escalated to the head of the primary clinician's department.");
        (await EscalationNoticesAsync(alert, team.ContactAccount)).ShouldBeEmpty("the facility's escalation contacts wait for the last level");

        // The job again, at once: the level is climbed once.
        await RunJobAsync();
        (await AlertAsync(doctor, alert)).EscalationLevel.ShouldBe(RpmEscalation.DepartmentHead);
        (await PagesAsync(left.Uhid)).Count(p => p.To == team.HeadPhone).ShouldBe(2);
        (await EscalationAuditAsync(alert.Id)).Count.ShouldBe(1);

        // 31 minutes: the facility's escalation contacts (the hospital administrator holds rpm.alerts.escalation) are told in-app, as
        // critical. Nobody is paged again, and the doctor who handles alerts, told when it was raised, is not told once more.
        await RaisedAgoAsync(alert.Id, TimeSpan.FromMinutes(31));
        await RunJobAsync();
        var last = await AlertAsync(doctor, alert);
        last.EscalationLevel.ShouldBe(RpmEscalation.Oversight);
        var record = last.Escalations.ShouldNotBeNull();
        record.ShouldContain($"level 1, the head of department {team.HeadName} paged by SMS and WhatsApp and told in HC360.");
        record.ShouldContain("level 2, the facility's escalation contacts (");
        (await PagesAsync(left.Uhid)).Count.ShouldBe(6, "the care team's four, the head's two: the last level pages nobody");
        (await EscalationAuditAsync(alert.Id)).Select(e => e.Level).ShouldBe([1, 2], ignoreOrder: true);
        var label = $"{left.FirstName} ({left.Uhid})";
        // The notices are stored in the climb's own transaction: they are there whenever the level is.
        var contactNotice = (await EscalationNoticesAsync(alert, team.ContactAccount)).ShouldHaveSingleItem();
        (contactNotice.Title, contactNotice.Severity).ShouldBe(($"Critical alert not acknowledged: {label}", "critical"));
        contactNotice.Body.ShouldNotBeNull().ShouldEndWith("escalated to the facility's escalation contacts.");
        (await EscalationNoticesAsync(alert, await UserIdAsync(HospitalServer.Users.Doctor)))
            .ShouldBeEmpty("an alert handler is not an escalation contact: it was told when the alert was raised");

        // Past the last level, nothing more: the alert stays first in the queue.
        await RaisedAgoAsync(alert.Id, TimeSpan.FromMinutes(90));
        await RunJobAsync();
        (await PagesAsync(left.Uhid)).Count.ShouldBe(6);
        (await EscalationAuditAsync(alert.Id)).Count.ShouldBe(2);

        // The acknowledged alert climbed nowhere, and paged nobody again.
        var stillSeen = await AlertAsync(doctor, acknowledged);
        (stillSeen.Status, stillSeen.EscalationLevel, stillSeen.Escalations).ShouldBe((RpmAlertStatus.Acknowledged, RpmEscalation.None, (string?)null));
        (await PagesAsync(seen.Uhid)).Count.ShouldBe(4);
        (await EscalationAuditAsync(acknowledged.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task With_no_primary_clinician_to_go_through_the_alert_goes_straight_to_the_escalation_contacts()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var team = await ScenarioAsync(hospitalAdmin);

        // A care team but no primary clinician (straight in the database: the screens choose one).
        var lone = await MonitoredAsync(doctor, frontOffice, [team.Primary, team.TeamNurse], team.Primary);
        await NoPrimaryAsync(lone.EnrollmentId);
        var alert = await CriticalAlertAsync(nurse, doctor, lone.EnrollmentId);

        await RaisedAgoAsync(alert.Id, TimeSpan.FromMinutes(16));
        await RunJobAsync();

        var climbed = await AlertAsync(doctor, alert);
        climbed.EscalationLevel.ShouldBe(RpmEscalation.Oversight, "the first level reached nobody, so the last was climbed at once");
        var record = climbed.Escalations.ShouldNotBeNull();
        record.ShouldContain("level 1, the head of department: nobody told (no primary clinician on file).");
        record.ShouldContain("level 2, the facility's escalation contacts (");
        (await EscalationAuditAsync(alert.Id)).Select(e => e.Level).ShouldBe([1, 2], ignoreOrder: true);
        (await PagesAsync(lone.Uhid)).Count(p => p.To == team.HeadPhone).ShouldBe(0);
        (await EscalationNoticesAsync(alert, team.ContactAccount)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Two_servers_climbing_the_same_alert_at_the_same_moment_climb_it_once()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var team = await ScenarioAsync(hospitalAdmin);
        var monitored = await MonitoredAsync(doctor, frontOffice, [team.Primary, team.TeamNurse], team.Primary);
        var alert = await CriticalAlertAsync(nurse, doctor, monitored.EnrollmentId);
        await RaisedAgoAsync(alert.Id, TimeSpan.FromMinutes(16));

        // Two passes, each in a scope of its own as two servers' jobs are, started together.
        using var gate = new ManualResetEventSlim(false);
        var passes = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            gate.Wait(Ct);
            await RunJobAsync();
        }, Ct)).ToList();
        gate.Set();
        await Task.WhenAll(passes);

        (await AlertAsync(doctor, alert)).EscalationLevel.ShouldBe(RpmEscalation.DepartmentHead);
        (await PagesAsync(monitored.Uhid)).Count(p => p.To == team.HeadPhone).ShouldBe(2, "one SMS and one WhatsApp, not two of each");
        (await EscalationAuditAsync(alert.Id)).ShouldHaveSingleItem().Level.ShouldBe(1);
        (await EscalationNoticesAsync(alert, team.HeadAccount)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_resolved_alert_and_a_paused_enrolment_climb_nowhere()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var team = await ScenarioAsync(hospitalAdmin);
        var resolved = await MonitoredAsync(doctor, frontOffice, [team.Primary, team.TeamNurse], team.Primary);
        var paused = await MonitoredAsync(doctor, frontOffice, [team.Primary, team.TeamNurse], team.Primary);
        var resolvedAlert = await CriticalAlertAsync(nurse, doctor, resolved.EnrollmentId);
        var pausedAlert = await CriticalAlertAsync(nurse, doctor, paused.EnrollmentId);

        await doctor.PostAsync($"/api/v1/rpm/alerts/{resolvedAlert.Id}/resolve", new AlertActionRequest("Repeat reading normal."));
        var detail = await doctor.GetAsync<RpmEnrollmentDetail>($"/api/v1/rpm/enrollments/{paused.EnrollmentId}");
        await doctor.PutAsync($"/api/v1/rpm/enrollments/{paused.EnrollmentId}", new UpdateEnrollmentRequest(
            [team.Primary, team.TeamNurse], team.Primary, RpmEnrollmentStatus.Paused, "Admitted to another hospital", detail.Goals, detail.Notes, detail.Version));
        await RaisedAgoAsync(resolvedAlert.Id, TimeSpan.FromMinutes(31));
        await RaisedAgoAsync(pausedAlert.Id, TimeSpan.FromMinutes(31));

        await RunJobAsync();

        foreach (var (alert, uhid) in new[] { (resolvedAlert, resolved.Uhid), (pausedAlert, paused.Uhid) })
        {
            (await AlertAsync(doctor, alert)).EscalationLevel.ShouldBe(RpmEscalation.None);
            (await EscalationAuditAsync(alert.Id)).ShouldBeEmpty();
            (await PagesAsync(uhid)).Count(p => p.To == team.HeadPhone).ShouldBe(0);
            (await EscalationNoticesAsync(alert, team.ContactAccount)).ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Another_facility_climbs_on_its_own_time_and_tells_its_own_people()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var team = await ScenarioAsync(hospitalAdmin);
        var annexe = await AnnexeInUseAsync(hospitalAdmin);
        try
        {
            // The annexe lets an alert wait an hour; its own doctor and administrator work there only, the main hospital's there never.
            await using (var scope = server.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(VirtualCareSettings.AlertEscalationMinutesKey, 60, annexe, cancellationToken: Ct);
            }

            var mainDoctor = await AccountAsync(SystemRoles.Doctor, team.FacilityId);
            var annexeDoctor = await AccountAsync(SystemRoles.Doctor, annexe);
            var annexeAdmin = await AccountAsync(SystemRoles.HospitalAdmin, annexe);
            var main = await MonitoredAsync(doctor, frontOffice, [team.Primary, team.TeamNurse], team.Primary);
            var mainAlert = await CriticalAlertAsync(nurse, doctor, main.EnrollmentId);
            var (annexeEnrollment, annexeAlert) = await AnnexeAlertAsync(frontOffice, doctor, annexe, team.Primary);

            // 16 minutes: past the main hospital's 15, short of the annexe's 60.
            await RaisedAgoAsync(mainAlert.Id, TimeSpan.FromMinutes(16));
            await RaisedAgoAsync(annexeAlert, TimeSpan.FromMinutes(16));
            await RunJobAsync();
            (await AlertAsync(doctor, mainAlert)).EscalationLevel.ShouldBe(RpmEscalation.DepartmentHead);
            (await StoredAlertAsync(annexeAlert)).EscalationLevel.ShouldBe(RpmEscalation.None, "the annexe's escalation time is an hour");

            // Two hours: the annexe climbs both levels in one pass, and tells its own administrator, not the main hospital's staff.
            await RaisedAgoAsync(annexeAlert, TimeSpan.FromMinutes(121));
            await RunJobAsync();
            (await StoredAlertAsync(annexeAlert)).EscalationLevel.ShouldBe(RpmEscalation.Oversight);
            var link = $"/rpm/enrollments/{annexeEnrollment}?alert={annexeAlert}";
            (await NoticesAsync(link, annexeAdmin)).ShouldHaveSingleItem().Title.ShouldStartWith("Critical alert not acknowledged");
            (await NoticesAsync(link, team.ContactAccount)).ShouldBeEmpty("the main hospital's escalation contact does not work at the annexe");
            (await NoticesAsync(link, mainDoctor)).ShouldBeEmpty("nor does its alert handler");
            (await NoticesAsync(link, annexeDoctor)).ShouldBeEmpty("the annexe's own handler is not an escalation contact");
        }
        finally
        {
            await TakeOutOfUseAsync(hospitalAdmin, annexe);
        }
    }

    [Fact]
    public async Task Alerts_not_yet_due_at_a_facility_that_waits_longer_never_fill_the_batch_ahead_of_one_due_elsewhere()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var team = await ScenarioAsync(hospitalAdmin);
        var annexe = await AnnexeInUseAsync(hospitalAdmin);
        try
        {
            await using (var scope = server.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(VirtualCareSettings.AlertEscalationMinutesKey, 60, annexe, cancellationToken: Ct);
            }

            // The annexe's alert is older, but waits an hour there; the main hospital's, newer, is due after its 15 minutes.
            var main = await MonitoredAsync(doctor, frontOffice, [team.Primary, team.TeamNurse], team.Primary);
            var mainAlert = await CriticalAlertAsync(nurse, doctor, main.EnrollmentId);
            var (_, annexeAlert) = await AnnexeAlertAsync(frontOffice, doctor, annexe, team.Primary);
            await RaisedAgoAsync(annexeAlert, TimeSpan.FromMinutes(30));
            await RaisedAgoAsync(mainAlert.Id, TimeSpan.FromMinutes(16));

            // A batch of one: the alert not yet due does not take the place of the one that is.
            await using (var scope = server.Services.CreateAsyncScope())
            {
                scope.ServiceProvider.GetRequiredService<RpmEscalationService>().BatchSize = 1;
                await scope.ServiceProvider.GetRequiredService<VirtualCareMonitor>().EscalateUnacknowledgedAsync(Ct);
            }

            (await AlertAsync(doctor, mainAlert)).EscalationLevel.ShouldBe(RpmEscalation.DepartmentHead);
            (await StoredAlertAsync(annexeAlert)).EscalationLevel.ShouldBe(RpmEscalation.None);
        }
        finally
        {
            await TakeOutOfUseAsync(hospitalAdmin, annexe);
        }
    }

    [Fact]
    public async Task A_head_added_to_the_care_team_after_the_alert_was_raised_is_still_paged_at_the_first_level()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var team = await ScenarioAsync(hospitalAdmin);
        var monitored = await MonitoredAsync(doctor, frontOffice, [team.Primary, team.TeamNurse], team.Primary);
        var alert = await CriticalAlertAsync(nurse, doctor, monitored.EnrollmentId);

        // The department head joins the care team after the alert went out to the two who were on it: the head never had it.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var enrollment = await db.Set<RpmEnrollment>().IgnoreQueryFilters().SingleAsync(e => e.Id == monitored.EnrollmentId, Ct);
            enrollment.CareTeamPractitionerIds = [team.Primary, team.TeamNurse, team.Head];
            await db.SaveChangesAsync(Ct);
        }

        await RaisedAgoAsync(alert.Id, TimeSpan.FromMinutes(16));
        await RunJobAsync();
        var climbed = await AlertAsync(doctor, alert);
        climbed.EscalationLevel.ShouldBe(RpmEscalation.DepartmentHead, "the head is paged at the first level, not taken as already paged");
        climbed.Escalations.ShouldNotBeNull().ShouldContain($"level 1, the head of department {team.HeadName} paged by SMS and WhatsApp");
        (await PagesAsync(monitored.Uhid)).Count(p => p.To == team.HeadPhone).ShouldBe(2);
    }

    [Fact]
    public async Task A_reading_saved_at_the_moment_the_job_climbs_its_alert_is_kept_and_not_refused()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var team = await ScenarioAsync(hospitalAdmin);
        var monitored = await MonitoredAsync(doctor, frontOffice, [team.Primary, team.TeamNurse], team.Primary);
        var alert = await CriticalAlertAsync(nurse, doctor, monitored.EnrollmentId);
        await RaisedAgoAsync(alert.Id, TimeSpan.FromMinutes(16));

        // The batch is saved with the alert it recurs on read at its stored version; just before it is, the job climbs the alert,
        // as it may on its own at any minute. Before, the save failed and the whole batch with it.
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var enrollment = await db.Set<RpmEnrollment>().IgnoreQueryFilters().FirstAsync(e => e.Id == monitored.EnrollmentId, Ct);
        var saves = 0;
        db.SavingChanges += (_, _) =>
        {
            if (++saves == 1)
            {
                RunJobAsync().GetAwaiter().GetResult();
            }
        };

        var result = await scope.ServiceProvider.GetRequiredService<RpmIngestionService>().IngestAsync(
            enrollment, null, [new ReadingInput(RpmReadingType.SystolicBp, 195, "mmHg", DateTimeOffset.UtcNow.AddMinutes(-1))],
            ReadingSource.Manual, await UserIdAsync(HospitalServer.Users.Nurse), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
        result.Value.Accepted.ShouldBe(1);
        saves.ShouldBe(2, "the first save met the climb, and the batch was evaluated again against what is stored");
        var after = await AlertAsync(doctor, alert);
        (after.EscalationLevel, after.Occurrences).ShouldBe((RpmEscalation.DepartmentHead, 2));
    }

    [Fact]
    public async Task The_escalation_page_has_its_own_template_where_the_hospital_set_one_up_and_the_reading_alone_where_it_did_not()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var team = await ScenarioAsync(hospitalAdmin);
        var monitored = await MonitoredAsync(doctor, frontOffice, [team.Primary, team.TeamNurse], team.Primary);
        var alert = await CriticalAlertAsync(nurse, doctor, monitored.EnrollmentId);

        // The hospital registered the escalation page on SMS only (its DLT template; WhatsApp waits for Meta's approval).
        await SetUpEscalationTemplateAsync(NotificationChannel.Sms);
        try
        {
            await RaisedAgoAsync(alert.Id, TimeSpan.FromMinutes(16));
            await RunJobAsync();
        }
        finally
        {
            await RemoveEscalationTemplateAsync();
        }

        var pages = (await PagesAsync(monitored.Uhid)).Where(p => p.To == team.HeadPhone).ToList();
        var sms = pages.Where(p => p.Channel == NotificationChannel.Sms).ShouldHaveSingleItem();
        sms.Template.ShouldBe(EscalationTemplate);
        sms.Reading.ShouldBe("Systolic BP 192 mmHg");
        int.Parse(sms.Minutes ?? "x", CultureInfo.InvariantCulture).ShouldBeGreaterThanOrEqualTo(16);
        sms.Reading.Length.ShouldBeLessThan(30, "the reading and the minutes keep under the DLT variable limit");
        sms.Minutes!.Length.ShouldBeLessThan(30);
        var whatsApp = pages.Where(p => p.Channel == NotificationChannel.WhatsApp).ShouldHaveSingleItem();
        (whatsApp.Template, whatsApp.Reading).ShouldBe((AlertTemplate, "Critical: Systolic BP 192 mmHg"));
    }

    [Fact]
    public async Task An_alert_that_can_page_nobody_says_why_and_the_alert_handlers_are_told_at_once()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);

        // A care team with a nurse who has a mobile and one who has none; the second also works at the front desk in HC360,
        // whose role gets no remote monitoring alerts.
        var nursePhone = "+919" + Digits(9);
        var withMobile = await PractitionerAsync(hospitalAdmin, PractitionerKind.Nurse, "Sr.", nursePhone);
        var noMobile = await PractitionerAsync(hospitalAdmin, PractitionerKind.Nurse, "Sr.", phone: null);
        var noMobileName = (await hospitalAdmin.GetAsync<PractitionerDto>($"/api/v1/masters/practitioners/{noMobile}")).DisplayName;
        var deskAccount = "it-rpm-desk-" + Guid.NewGuid().ToString("N")[..8];
        await server.CreateStaffAccountAsync(deskAccount, SystemRoles.FrontOffice);
        var deskUser = await UserIdAsync(deskAccount);
        await LinkPractitionerAsync(deskUser, noMobile);

        // The enrolment screen shows who of the team alerts can page.
        var partial = await MonitoredAsync(doctor, frontOffice, [withMobile, noMobile], withMobile);
        var team = (await doctor.GetAsync<RpmEnrollmentDetail>($"/api/v1/rpm/enrollments/{partial.EnrollmentId}")).CareTeam;
        team.Select(m => (m.PractitionerId, m.IsActive, m.HasMobile)).ShouldBe([(withMobile, true, true), (noMobile, true, false)], ignoreOrder: true);

        // A critical reading: the nurse with a mobile is paged; the one without is named on the alert, and told in HC360.
        var named = await CriticalAlertAsync(nurse, doctor, partial.EnrollmentId);
        (named.PagingGap, named.NobodyPaged).ShouldBe(($"No mobile number for {noMobileName}: not paged by SMS.", false));
        (await PagesAsync(partial.Uhid)).Select(p => p.To).Distinct().ShouldBe([nursePhone]);
        (await NoticesAsync(Link(named), deskUser)).ShouldHaveSingleItem()
            .Title.ShouldBe($"Critical alert: {partial.FirstName} ({partial.Uhid})");

        // A mobile number added to the nurse between the alert being saved and its in-app notices going out: they still go to
        // whoever the alert could not page when it was raised, as the alert recorded them, not to whoever has no number by then.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<Practitioner>().Where(p => p.Id == noMobile).ExecuteUpdateAsync(s => s.SetProperty(p => p.Phone, "+919" + Digits(9)), Ct)).ShouldBe(1);
            var stored = await db.Set<RpmAlert>().IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == named.Id, Ct);
            stored.UnpagedPractitionerIds.ShouldBe([noMobile]);
            await scope.ServiceProvider.GetRequiredService<RpmAlertService>().NotifyInAppAsync([stored], Ct);
        }

        (await NoticesAsync(Link(named), deskUser)).Count.ShouldBe(2);

        // An enrolment left with no care team (straight in the database: the screens ask for one, an older record may have none).
        var lone = await MonitoredAsync(doctor, frontOffice, [withMobile], withMobile);
        await NoCareTeamAsync(lone.EnrollmentId);
        (await doctor.GetAsync<RpmEnrollmentDetail>($"/api/v1/rpm/enrollments/{lone.EnrollmentId}")).CareTeam.ShouldBeEmpty();

        // A critical reading pages nobody: the alert says why, and the alert handlers, the doctor among them, are told so at once.
        var unpaged = await CriticalAlertAsync(nurse, doctor, lone.EnrollmentId);
        (unpaged.PagingGap, unpaged.NobodyPaged).ShouldBe(("Nobody was paged by SMS: no care team on file.", true));
        (await PagesAsync(lone.Uhid)).ShouldBeEmpty();
        var bell = (await NoticesAsync(Link(unpaged), await UserIdAsync(HospitalServer.Users.Doctor))).ShouldHaveSingleItem();
        (bell.Title, bell.Body, bell.Severity).ShouldBe((
            $"Critical alert, nobody paged: {lone.FirstName} ({lone.Uhid})",
            "Critical: Systolic BP 192 mmHg. Nobody was paged by SMS: no care team on file.",
            "critical"));
    }

    /// <summary>
    /// The people of a ladder: the primary clinician, in a department whose head is a doctor of no care team, with a mobile number and an
    /// HC360 account (a front-office login linked to them); a nurse; and an administrator account at the facility, who holds
    /// rpm.alerts.escalation.
    /// </summary>
    private async Task<Team> ScenarioAsync(ApiClient hospitalAdmin)
    {
        var headPhone = "+919" + Digits(9);
        var head = await PractitionerAsync(hospitalAdmin, PractitionerKind.Consultant, "Dr.", headPhone);
        var headName = (await hospitalAdmin.GetAsync<PractitionerDto>($"/api/v1/masters/practitioners/{head}")).DisplayName;
        var department = await hospitalAdmin.PostAsync<Created>("/api/v1/masters/departments", new SaveDepartmentRequest(
            "RPM" + Digits(6), "Remote monitoring clinic", DepartmentKind.Clinical, null, head, null, null, null, 900, true, null));
        var primary = await PractitionerAsync(hospitalAdmin, PractitionerKind.Consultant, "Dr.", "+919" + Digits(9), department.Id);
        var teamNurse = await PractitionerAsync(hospitalAdmin, PractitionerKind.Nurse, "Sr.", "+919" + Digits(9));
        await using var scope = server.Services.CreateAsyncScope();
        var facilityId = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Department>().IgnoreQueryFilters()
            .Where(d => d.Id == department.Id).Select(d => d.FacilityId).SingleAsync(Ct);
        var headAccount = await AccountAsync(SystemRoles.FrontOffice, facilityId, head);
        var contactAccount = await AccountAsync(SystemRoles.HospitalAdmin, facilityId);
        return new Team(primary, teamNurse, facilityId, headName, headPhone, headAccount, contactAccount, head);
    }

    /// <summary>A new staff account with the role, working at the facility only, linked to the practitioner when one is given.</summary>
    private async Task<Guid> AccountAsync(string role, Guid facilityId, Guid? practitionerId = null)
    {
        var userName = "it-rpm-" + Guid.NewGuid().ToString("N")[..10];
        await server.CreateStaffAccountAsync(userName, role);
        var userId = await UserIdAsync(userName);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await db.Set<UserFacility>().Where(f => f.UserId == userId).ExecuteDeleteAsync(Ct);
        await db.Set<User>().Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.AllFacilities, false).SetProperty(u => u.PractitionerId, practitionerId), Ct);
        db.Add(new UserFacility { UserId = userId, FacilityId = facilityId });
        await db.SaveChangesAsync(Ct);
        return userId;
    }

    /// <summary>The enrolment's primary clinician cleared straight in the database.</summary>
    private async Task NoPrimaryAsync(Guid enrollmentId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<RpmEnrollment>().IgnoreQueryFilters()
            .Where(e => e.Id == enrollmentId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.PrimaryPractitionerId, (Guid?)null), Ct)).ShouldBe(1);
    }

    /// <summary>The escalation notices an alert sent the user (an escalation's title starts "Critical alert not acknowledged").</summary>
    private async Task<List<UserNotification>> EscalationNoticesAsync(RpmAlertDto alert, Guid userId) =>
        [.. (await NoticesAsync(Link(alert), userId)).Where(n => n.Title.StartsWith("Critical alert not acknowledged", StringComparison.Ordinal))];

    /// <summary>An enrolment and its open critical alert at the annexe, straight in the database (the annexe has no staff signed in here).</summary>
    private async Task<(Guid EnrollmentId, Guid AlertId)> AnnexeAlertAsync(ApiClient frontOffice, ApiClient doctor, Guid annexe, Guid practitioner)
    {
        var patient = await RegisterPatientAsync(frontOffice, TestPatients.FirstName("Annexe"));
        var program = (await doctor.GetAsync<List<RpmProgramDto>>("/api/v1/rpm/programs")).Single(p => p.Code == "HTN");
        await using var scope = server.Services.CreateAsyncScope();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        var enrollment = new RpmEnrollment
        {
            FacilityId = annexe,
            PatientId = patient.Id,
            ProgramId = program.Id,
            CareTeamPractitionerIds = [practitioner],
            PrimaryPractitionerId = practitioner,
            Status = RpmEnrollmentStatus.Active,
            StartDate = DateOnly.FromDateTime(now.UtcDateTime),
        };
        var reading = new RpmReading
        {
            FacilityId = annexe,
            EnrollmentId = enrollment.Id,
            PatientId = patient.Id,
            Type = RpmReadingType.SystolicBp,
            Value = 192,
            Unit = "mmHg",
            MeasuredAt = now,
            ReceivedAt = now,
            Severity = ReadingSeverity.Critical,
            IsOutOfRange = true,
        };
        var alert = RpmAlert.ForReading(enrollment, reading, now);
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        db.AddRange(enrollment, alert);
        await db.SaveChangesAsync(Ct);
        return (enrollment.Id, alert.Id);
    }

    private async Task<RpmAlert> StoredAlertAsync(Guid alertId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<RpmAlert>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(a => a.Id == alertId, Ct);
    }

    /// <summary>The hospital's own escalation page template, registered on one channel.</summary>
    private async Task SetUpEscalationTemplateAsync(NotificationChannel channel)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        db.Add(new NotificationTemplate
        {
            Key = EscalationTemplate,
            Channel = channel,
            Body = "HC360 RPM: {{patient}} {{reading}}, unacknowledged {{minutes}} min, last at {{time}}.",
            DltTemplateId = "1107170000000000001",
            Description = "Remote monitoring alert escalation to the head of department",
            IsActive = true,
        });
        await db.SaveChangesAsync(Ct);
    }

    private async Task RemoveEscalationTemplateAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<NotificationTemplate>()
            .Where(t => t.Key == EscalationTemplate).ExecuteDeleteAsync(Ct);
    }

    /// <summary>A new facility of the hospital, in use. The test takes it out of use when it ends.</summary>
    private static async Task<Guid> AnnexeInUseAsync(ApiClient admin)
    {
        var code = string.Concat(Enumerable.Range(0, 6).Select(_ => (char)('A' + Random.Shared.Next(26))));
        return (await admin.PostAsync<Created>("/api/v1/masters/facilities", new SaveFacilityRequest(
            code, "Nana Hospitals Annexe " + code, null, new Address { City = "Theni", PinCode = "625531" },
            null, null, null, null, null, null, null, null, null, null, IsActive: true, null))).Id;
    }

    private static async Task TakeOutOfUseAsync(ApiClient admin, Guid facilityId)
    {
        var f = await admin.GetAsync<FacilityDto>($"/api/v1/masters/facilities/{facilityId}");
        if (f.IsActive)
        {
            await admin.PutAsync($"/api/v1/masters/facilities/{facilityId}", new SaveFacilityRequest(
                f.Code, f.Name, f.LegalName, f.Address, f.Phone, f.Email, f.Website, f.Gstin, f.Pan, f.RegistrationNumber, f.NabhNumber, f.HfrId,
                f.LetterheadNote, f.LogoFileId, IsActive: false, f.Version));
        }
    }

    private sealed record Monitored(Guid EnrollmentId, string Uhid, string FirstName, Guid PatientId);

    /// <summary>A department whose head, a doctor who is not of any care team, has a mobile number and an HC360 account; and an administrator account.</summary>
    private sealed record Team(
        Guid Primary, Guid TeamNurse, Guid FacilityId, string HeadName, string HeadPhone, Guid HeadAccount, Guid ContactAccount, Guid Head);

    private sealed record Page(NotificationChannel Channel, string To, string Reading, string Template, string? Minutes);

    private sealed record Escalation(int Level, AuditSeverity Severity);

    /// <summary>A new patient enrolled in hypertension monitoring by the doctor, with a critical systolic limit of 180.</summary>
    private async Task<Monitored> MonitoredAsync(ApiClient doctor, ApiClient frontOffice, IReadOnlyList<Guid> team, Guid primary)
    {
        var firstName = TestPatients.FirstName("Valli");
        var patient = await RegisterPatientAsync(frontOffice, firstName);
        var program = (await doctor.GetAsync<List<RpmProgramDto>>("/api/v1/rpm/programs")).Single(p => p.Code == "HTN");
        var enrollmentId = (await doctor.PostAsync<Created>("/api/v1/rpm/enrollments", new EnrollPatientRequest(
            patient.Id, program.Id, team, primary, StartDate: null, Goals: "Systolic below 140", Notes: null))).Id;
        var enrollment = await doctor.GetAsync<RpmEnrollmentDetail>($"/api/v1/rpm/enrollments/{enrollmentId}");
        await doctor.PutAsync($"/api/v1/rpm/enrollments/{enrollmentId}/thresholds", new SetThresholdsRequest(
            [new ThresholdInput(RpmReadingType.SystolicBp, Min: 90, Max: 140, CriticalMin: 80, CriticalMax: 180)], enrollment.Version));
        return new Monitored(enrollmentId, patient.Uhid, firstName, patient.Id);
    }

    /// <summary>A nurse records a systolic reading of 192 the patient read out; the critical alert it raised.</summary>
    private static async Task<RpmAlertDto> CriticalAlertAsync(ApiClient nurse, ApiClient doctor, Guid enrollmentId)
    {
        var ingested = await nurse.PostAsync<IngestResult>($"/api/v1/rpm/enrollments/{enrollmentId}/readings",
            new RecordReadingsRequest([new ManualReading(RpmReadingType.SystolicBp, 192, "mmHg", DateTimeOffset.UtcNow.AddMinutes(-2), TextValue: null)]));
        ingested.AlertsRaised.ShouldBe(1);
        var alert = (await doctor.GetAsync<PagedResult<RpmAlertDto>>($"/api/v1/rpm/alerts?enrollmentId={enrollmentId}")).Items.ShouldHaveSingleItem();
        (alert.Severity, alert.Status, alert.Message).ShouldBe((RpmAlertSeverity.Critical, RpmAlertStatus.Open, "Critical: Systolic BP 192 mmHg"));
        return alert;
    }

    /// <summary>The alert as it is now: the list shows active alerts unless asked for another status, so a resolved one is asked for.</summary>
    private static async Task<RpmAlertDto> AlertAsync(ApiClient doctor, RpmAlertDto alert)
    {
        var active = await doctor.GetAsync<PagedResult<RpmAlertDto>>($"/api/v1/rpm/alerts?enrollmentId={alert.EnrollmentId}");
        return active.Items.SingleOrDefault(a => a.Id == alert.Id)
               ?? (await doctor.GetAsync<PagedResult<RpmAlertDto>>($"/api/v1/rpm/alerts?enrollmentId={alert.EnrollmentId}&status={RpmAlertStatus.Resolved}"))
                   .Items.Single(a => a.Id == alert.Id);
    }

    /// <summary>Where the alert's in-app notices open: its enrolment, with the alert picked out.</summary>
    private static string Link(RpmAlertDto alert) => $"/rpm/enrollments/{alert.EnrollmentId}?alert={alert.Id}";

    /// <summary>Runs the escalation pass the job runs every minute.</summary>
    private async Task RunJobAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<VirtualCareMonitor>().EscalateUnacknowledgedAsync(Ct);
    }

    /// <summary>Moves the alert's raising back to <paramref name="ago"/> before now, as if that long had gone by unacknowledged.</summary>
    private async Task RaisedAgoAsync(Guid alertId, TimeSpan ago)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var raisedAt = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow() - ago;
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<RpmAlert>().IgnoreQueryFilters()
            .Where(a => a.Id == alertId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.RaisedAt, raisedAt), Ct)).ShouldBe(1);
    }

    /// <summary>The enrolment's care team emptied straight in the database.</summary>
    private async Task NoCareTeamAsync(Guid enrollmentId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<RpmEnrollment>().IgnoreQueryFilters()
            .Where(e => e.Id == enrollmentId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.CareTeamPractitionerIds, new List<Guid>()).SetProperty(e => e.PrimaryPractitionerId, (Guid?)null), Ct)).ShouldBe(1);
    }

    /// <summary>The staff account linked to the practitioner straight in the database (Administration links it with a second administrator).</summary>
    private async Task LinkPractitionerAsync(Guid userId, Guid practitionerId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<User>()
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.PractitionerId, (Guid?)practitionerId), Ct)).ShouldBe(1);
    }

    private async Task<Guid> UserIdAsync(string userName)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<User>().IgnoreQueryFilters()
            .Where(u => u.UserName == userName).Select(u => u.Id).SingleAsync(Ct);
    }

    /// <summary>
    /// The SMS and WhatsApp pages about the patient, who is named by UHID: the care team's template, and the escalation's own
    /// where the hospital set it up.
    /// </summary>
    private async Task<List<Page>> PagesAsync(string uhid)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var messages = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Type == NotificationService.SmsType || m.Type == NotificationService.WhatsAppType)
            .ToListAsync(Ct);

        // The payload is jsonb: it is read here, not matched as text in the query.
        return [.. messages.Where(m => m.Payload.Contains(uhid, StringComparison.Ordinal)).Select(m => m.Read<NotificationDelivery>())
            .Where(d => (d.TemplateKey == AlertTemplate || d.TemplateKey == EscalationTemplate)
                        && d.Values.GetValueOrDefault("patient")?.Contains(uhid, StringComparison.Ordinal) == true)
            .Select(d => new Page(d.Channel, d.To, d.Values["reading"], d.TemplateKey, d.Values.GetValueOrDefault("minutes")))];
    }

    /// <summary>The levels the alert climbed, as the audit trail has them.</summary>
    private async Task<List<Escalation>> EscalationAuditAsync(Guid alertId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var id = alertId.ToString();
        var rows = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.Action == RpmEscalationService.AuditAction && e.EntityId == id)
            .Select(e => new { e.Severity, e.Details })
            .ToListAsync(Ct);
        return [.. rows.Select(r => new Escalation(JsonDocument.Parse(r.Details ?? "{}").RootElement.GetProperty("level").GetInt32(), r.Severity))];
    }

    private async Task<List<UserNotification>> NoticesAsync(string link, Guid userId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserNotification>().AsNoTracking()
            .Where(n => n.Link == link && n.UserId == userId)
            .ToListAsync(Ct);
    }

    /// <summary>A doctor or nurse in the practitioner master, as the hospital administrator adds one; their id.</summary>
    private static async Task<Guid> PractitionerAsync(ApiClient hospitalAdmin, PractitionerKind kind, string title, string? phone, Guid? departmentId = null) =>
        (await hospitalAdmin.PostAsync<Created>("/api/v1/masters/practitioners", new SavePractitionerRequest(
            "RPME" + Digits(8), title, kind == PractitionerKind.Consultant ? "Arun" : "Meena", "Rpm" + Letters(8), kind == PractitionerKind.Consultant ? Gender.Male : Gender.Female,
            Qualification: kind == PractitionerKind.Consultant ? "MBBS, MD" : "B.Sc. Nursing",
            RegistrationCouncil: kind == PractitionerKind.Consultant ? "Tamil Nadu Medical Council" : null,
            RegistrationNumber: kind == PractitionerKind.Consultant ? "TNMC" + Digits(6) : null, HprId: null,
            SpecialtyId: null, DepartmentId: departmentId, kind, phone, Email: null, ConsultationFeeNew: 0, ConsultationFeeFollowUp: 0, FollowUpValidityDays: 0,
            Languages: null, Bio: null, PhotoFileId: null, SignatureFileId: null, AvailableForOnlineBooking: false, AvailableForTelehealth: false,
            FacilityIds: null, IsActive: true, Version: null))).Id;

    private static Task<PatientCreated> RegisterPatientAsync(ApiClient frontOffice, string firstName) =>
        frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mrs.", FirstName: firstName, MiddleName: null, LastName: "Escalate" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1958, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));

    /// <summary>Polls until <paramref name="read"/> finds what it waits for, for up to 30 seconds.</summary>
    private static async Task<T> EventuallyAsync<T>(Func<Task<T?>> read, string failure)
        where T : class
    {
        for (var waited = TimeSpan.Zero; waited < TimeSpan.FromSeconds(30); waited += TimeSpan.FromMilliseconds(500))
        {
            if (await read() is { } value)
            {
                return value;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        }

        throw new ShouldAssertException(failure);
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private sealed record Created(Guid Id);
}
