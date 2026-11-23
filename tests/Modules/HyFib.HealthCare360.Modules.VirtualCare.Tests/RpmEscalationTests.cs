using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Services;
using HyFib.HealthCare360.Platform.Security;

namespace HyFib.HealthCare360.Modules.VirtualCare.Tests;

/// <summary>
/// The escalation of a critical alert nobody acknowledges (RPM-03): its clock (a level for each escalation time since the
/// alert was raised), its levels (the head of the primary clinician's department, then the facility's escalation contacts,
/// the last, each a different audience from the one before), what stops it
/// (acknowledging, resolving, a day gone by), and what the alert records of each level climbed.
/// </summary>
public sealed class RpmEscalationTests
{
    private static readonly DateTimeOffset Raised = new(2026, 11, 21, 4, 30, 0, TimeSpan.Zero);
    private static readonly TimeSpan Fifteen = RpmEscalation.Interval(RpmEscalation.DefaultMinutes);

    private static readonly RpmEnrollment Enrollment = new()
    {
        FacilityId = Guid.CreateVersion7(),
        PatientId = Guid.CreateVersion7(),
        Status = RpmEnrollmentStatus.Active,
        StartDate = new DateOnly(2026, 11, 1),
    };

    private static RpmReading Reading(ReadingSeverity severity, decimal value, int minutesAfter = 0) => new()
    {
        EnrollmentId = Enrollment.Id,
        PatientId = Enrollment.PatientId,
        Type = RpmReadingType.SystolicBp,
        Value = value,
        Unit = "mmHg",
        MeasuredAt = Raised.AddMinutes(minutesAfter),
        Severity = severity,
        IsOutOfRange = severity != ReadingSeverity.Normal,
    };

    private static RpmAlert Critical() => RpmAlert.ForReading(Enrollment, Reading(ReadingSeverity.Critical, 192m), Raised);

    [Fact]
    public void The_hospital_sets_the_escalation_time_within_five_minutes_and_four_hours()
    {
        RpmEscalation.Interval(15).ShouldBe(TimeSpan.FromMinutes(15));
        RpmEscalation.Interval(30).ShouldBe(TimeSpan.FromMinutes(30));
        RpmEscalation.Interval(1).ShouldBe(TimeSpan.FromMinutes(5));
        RpmEscalation.Interval(1000).ShouldBe(TimeSpan.FromHours(4));
        RpmEscalation.DefaultMinutes.ShouldBe(15);
    }

    [Fact]
    public void A_critical_alert_waits_the_escalation_time_before_it_climbs() =>
        RpmEscalation.Due(Critical(), Fifteen, Raised.AddMinutes(15).AddSeconds(-1)).ShouldBeNull();

    [Fact]
    public void Left_unacknowledged_for_the_escalation_time_it_goes_to_the_primary_clinician() =>
        RpmEscalation.Due(Critical(), Fifteen, Raised.AddMinutes(15)).ShouldBe(RpmEscalation.DepartmentHead);

    [Fact]
    public void Another_escalation_time_later_it_goes_to_the_facilitys_alert_handlers_and_climbs_no_further()
    {
        var alert = Critical();
        alert.Escalate(RpmEscalation.DepartmentHead, ["told the primary clinician"], Raised.AddMinutes(15)).IsSuccess.ShouldBeTrue();

        RpmEscalation.Due(alert, Fifteen, Raised.AddMinutes(29)).ShouldBeNull("the first level was climbed; the next falls due at 30 minutes");
        RpmEscalation.Due(alert, Fifteen, Raised.AddMinutes(30)).ShouldBe(RpmEscalation.Oversight);

        alert.Escalate(RpmEscalation.Oversight, ["told the alert handlers"], Raised.AddMinutes(30)).IsSuccess.ShouldBeTrue();
        RpmEscalation.Due(alert, Fifteen, Raised.AddHours(3)).ShouldBeNull("the facility's alert handlers are the last level");
        RpmEscalation.FinalLevel.ShouldBe(RpmEscalation.Oversight);
    }

    [Fact]
    public void A_job_that_was_stopped_goes_straight_to_the_level_due() =>
        RpmEscalation.Due(Critical(), Fifteen, Raised.AddMinutes(47)).ShouldBe(RpmEscalation.Oversight);

    [Fact]
    public void The_hospitals_escalation_time_runs_the_clock()
    {
        var ten = RpmEscalation.Interval(10);

        RpmEscalation.Due(Critical(), ten, Raised.AddMinutes(9)).ShouldBeNull();
        RpmEscalation.Due(Critical(), ten, Raised.AddMinutes(10)).ShouldBe(RpmEscalation.DepartmentHead);
        RpmEscalation.Due(Critical(), ten, Raised.AddMinutes(20)).ShouldBe(RpmEscalation.Oversight);
    }

    [Fact]
    public void Acknowledging_the_alert_stops_its_escalation()
    {
        var alert = Critical();
        alert.Acknowledge(Guid.CreateVersion7(), "Called the patient", Raised.AddMinutes(10)).IsSuccess.ShouldBeTrue();

        RpmEscalation.Due(alert, Fifteen, Raised.AddMinutes(45)).ShouldBeNull();
        alert.Escalate(RpmEscalation.DepartmentHead, ["too late"], Raised.AddMinutes(45)).Error!.Code.ShouldBe("rpm.alert_not_escalating");
        alert.EscalationLevel.ShouldBe(RpmEscalation.None);
    }

    [Fact]
    public void Acknowledged_after_the_first_level_it_climbs_no_further()
    {
        var alert = Critical();
        alert.Escalate(RpmEscalation.DepartmentHead, ["told the primary clinician"], Raised.AddMinutes(15));
        alert.Acknowledge(Guid.CreateVersion7(), null, Raised.AddMinutes(20));

        RpmEscalation.Due(alert, Fifteen, Raised.AddMinutes(45)).ShouldBeNull();
        alert.EscalationLevel.ShouldBe(RpmEscalation.DepartmentHead);
    }

    [Fact]
    public void A_resolved_alert_and_a_warning_never_climb()
    {
        var resolved = Critical();
        resolved.Resolve(Guid.CreateVersion7(), "Repeat reading normal", Raised.AddMinutes(5));
        var warning = RpmAlert.ForReading(Enrollment, Reading(ReadingSeverity.Warning, 152m), Raised);

        RpmEscalation.Due(resolved, Fifteen, Raised.AddMinutes(45)).ShouldBeNull();
        RpmEscalation.Due(warning, Fifteen, Raised.AddMinutes(45)).ShouldBeNull();
        warning.Escalate(RpmEscalation.DepartmentHead, ["x"], Raised.AddMinutes(45)).Error!.Code.ShouldBe("rpm.alert_not_escalating");
    }

    [Fact]
    public void An_alert_raised_more_than_a_day_ago_is_not_paged_again()
    {
        RpmEscalation.Due(Critical(), Fifteen, Raised.AddDays(1)).ShouldBe(RpmEscalation.Oversight);
        RpmEscalation.Due(Critical(), Fifteen, Raised.AddDays(1).AddMinutes(1)).ShouldBeNull();
    }

    [Fact]
    public void A_warning_that_turns_critical_starts_its_clock_when_it_turns()
    {
        var alert = RpmAlert.ForReading(Enrollment, Reading(ReadingSeverity.Warning, 152m), Raised);

        alert.Recur(Reading(ReadingSeverity.Critical, 190m, minutesAfter: 60), Raised.AddMinutes(61)).ShouldBeTrue();

        RpmEscalation.Due(alert, Fifteen, Raised.AddMinutes(75)).ShouldBeNull();
        RpmEscalation.Due(alert, Fifteen, Raised.AddMinutes(76)).ShouldBe(RpmEscalation.DepartmentHead);
    }

    [Fact]
    public void Each_level_climbed_is_recorded_on_the_alert_once()
    {
        var alert = Critical();
        var at = Raised.AddMinutes(47);

        alert.Escalate(RpmEscalation.Oversight, ["Level 1: Dr. Arun Kumar paged", "Level 2: 3 alert handlers told"], at).IsSuccess.ShouldBeTrue();

        (alert.EscalationLevel, alert.EscalatedAt, alert.Escalations).ShouldBe(
            (RpmEscalation.Oversight, (DateTimeOffset?)at, "Level 1: Dr. Arun Kumar paged\nLevel 2: 3 alert handlers told"));
        alert.Escalate(RpmEscalation.Oversight, ["again"], at.AddMinutes(1)).Error!.Code.ShouldBe("rpm.escalation_taken");
        alert.Escalate(RpmEscalation.DepartmentHead, ["lower"], at.AddMinutes(1)).Error!.Code.ShouldBe("rpm.escalation_taken");
        alert.Escalations!.ShouldNotContain("again");
    }

    [Fact]
    public void The_record_keeps_to_its_column()
    {
        var alert = Critical();

        alert.Escalate(RpmEscalation.Oversight, [new string('a', 700), new string('b', 700)], Raised.AddMinutes(30));

        alert.Escalations!.Length.ShouldBe(RpmAlert.MaxEscalationsLength);
    }

    [Fact]
    public void The_escalation_notice_says_how_long_nobody_acknowledged_it_and_who_it_went_to()
    {
        var alert = Critical();

        RpmAlertNotices.Escalated(alert, "Kamala (NH-UH-2600123)", RpmEscalation.DepartmentHead, 15).ShouldBe((
            "Critical alert not acknowledged: Kamala (NH-UH-2600123)",
            "Critical: Systolic BP 192 mmHg. Nobody has acknowledged it for 15 min; escalated to the head of the primary clinician's department."));
        RpmAlertNotices.Escalated(alert, "Kamala (NH-UH-2600123)", RpmEscalation.Oversight, 30).Body
            .ShouldEndWith("escalated to the facility's escalation contacts.");
    }

    [Fact]
    public void The_escalation_page_keeps_each_value_under_thirty_characters()
    {
        var alert = Critical();
        RpmAlertNotices.ShortReading(alert).ShouldBe("Systolic BP 192 mmHg");

        alert.Message = "Critical: Blood glucose 412.5 mg/dL after meal, repeated";
        RpmAlertNotices.ShortReading(alert).Length.ShouldBeLessThan(30);
        RpmAlertNotices.ShortReading(alert).ShouldStartWith("Blood glucose 412.5");
        alert.Message = "Out of range: Pulse 130 bpm";
        RpmAlertNotices.ShortReading(alert).ShouldBe("Pulse 130 bpm");
    }

    private static CareTeamContact Contact(string name, bool active = true, string? phone = "+919800000001") =>
        new(Guid.CreateVersion7(), name, active, phone);

    [Fact]
    public void The_first_level_pages_the_head_of_the_primary_clinicians_department_who_was_not_paged_already()
    {
        var head = Contact("Dr. Head");
        var careTeam = Contact("Dr. Primary");

        var audience = RpmEscalationAudience.DepartmentHead(true, "Dr. Primary", Guid.CreateVersion7(), head.PractitionerId, head, [careTeam.PractitionerId]);

        audience.Contact.ShouldBe(head);
        audience.NotReached.ShouldBeNull();
    }

    [Fact]
    public void A_head_of_department_already_paged_with_the_care_team_is_not_paged_again()
    {
        var head = Contact("Dr. Head");

        var audience = RpmEscalationAudience.DepartmentHead(true, "Dr. Head", Guid.CreateVersion7(), head.PractitionerId, head, [head.PractitionerId]);

        audience.Contact.ShouldBeNull();
        audience.NotReached.ShouldBe("Dr. Head, head of the department, was paged with the care team");
    }

    [Fact]
    public void A_head_of_department_in_the_care_team_without_a_mobile_number_was_not_paged_and_is_told()
    {
        var head = Contact("Dr. Head", phone: null);

        // The care team's paged members leave out those with no mobile number: the head is not among them.
        var audience = RpmEscalationAudience.DepartmentHead(true, "Dr. Head", Guid.CreateVersion7(), head.PractitionerId, head, []);

        audience.Contact.ShouldBe(head);
    }

    [Fact]
    public void The_first_level_says_why_it_reached_nobody()
    {
        var head = Contact("Dr. Head");
        var departmentId = Guid.CreateVersion7();

        RpmEscalationAudience.DepartmentHead(false, null, null, null, null, []).NotReached.ShouldBe("no primary clinician on file");
        RpmEscalationAudience.DepartmentHead(true, "Dr. Primary", null, null, null, []).NotReached.ShouldBe("Dr. Primary has no department on file");
        RpmEscalationAudience.DepartmentHead(true, "Dr. Primary", departmentId, null, null, []).NotReached.ShouldBe("the department has no head on file");
        RpmEscalationAudience.DepartmentHead(true, "Dr. Primary", departmentId, head.PractitionerId, null, []).NotReached
            .ShouldBe("the department head is no longer in the practitioner master");
        RpmEscalationAudience.DepartmentHead(true, "Dr. Primary", departmentId, head.PractitionerId, head with { IsActive = false }, []).NotReached
            .ShouldBe("Dr. Head, head of the department, is no longer active");
    }

    [Fact]
    public void The_last_level_goes_to_the_escalation_contacts_and_falls_back_to_the_alert_handlers_only_when_there_are_none()
    {
        var contact = Guid.CreateVersion7();
        var handler = Guid.CreateVersion7();

        var contacts = RpmEscalationAudience.Final(new HashSet<Guid> { contact }, new HashSet<Guid> { handler });
        contacts.Users.ShouldBe([contact]);
        contacts.FellBack.ShouldBeFalse();

        var fallback = RpmEscalationAudience.Final(new HashSet<Guid>(), new HashSet<Guid> { handler });
        fallback.Users.ShouldBe([handler]);
        fallback.FellBack.ShouldBeTrue();
    }

    [Fact]
    public void The_escalation_permission_is_given_to_the_hospital_administrator_and_not_to_the_clinicians_who_handle_alerts()
    {
        var all = VirtualCarePermissions.All.ToDictionary(d => d.Name);

        all[VirtualCarePermissions.RpmAlertsEscalation].DefaultRoles.ShouldBe([SystemRoles.HospitalAdmin]);
        all[VirtualCarePermissions.RpmAlerts].DefaultRoles.ShouldNotBeNull().ShouldNotContain(SystemRoles.HospitalAdmin);
    }

    [Fact]
    public async Task One_alert_that_fails_does_not_stop_the_pass_and_the_failure_is_reported()
    {
        var failures = new List<string>();
        var done = new List<int>();

        foreach (var id in new[] { 1, 2, 3 })
        {
            var ok = await EscalationPass.TryAsync(
                () => id == 2 ? throw new InvalidOperationException("boom 2") : Task.FromResult(done.AddAndReturn(id)),
                ex => failures.Add(ex.Message));
            ok.ShouldBe(id != 2);
        }

        done.ShouldBe([1, 3]);
        failures.ShouldBe(["boom 2"]);
    }

    [Fact]
    public async Task A_cancelled_pass_is_not_swallowed()
    {
        await Should.ThrowAsync<OperationCanceledException>(() =>
            EscalationPass.TryAsync(() => throw new OperationCanceledException(), _ => { }));
    }

    [Fact]
    public void The_audit_summary_is_clipped_to_its_column()
    {
        RpmEscalationService.Clip(new string('x', 1500), RpmEscalationService.MaxSummaryLength).Length.ShouldBe(1000);
        RpmEscalationService.Clip("short", RpmEscalationService.MaxSummaryLength).ShouldBe("short");
    }
}

internal static class ListExtensions
{
    public static bool AddAndReturn(this List<int> list, int item)
    {
        list.Add(item);
        return true;
    }
}
