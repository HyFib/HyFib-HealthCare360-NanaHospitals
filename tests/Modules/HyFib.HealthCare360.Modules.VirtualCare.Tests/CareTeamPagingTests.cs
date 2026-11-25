using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Services;

namespace HyFib.HealthCare360.Modules.VirtualCare.Tests;

/// <summary>
/// Who of the care team an alert pages by SMS and WhatsApp (RPM-03), and what it records when it cannot page someone, or
/// anyone: no care team, nobody in it still active, or no mobile number, by name. Paging used to skip them in silence.
/// </summary>
public sealed class CareTeamPagingTests
{
    private static readonly CareTeamContact Meena = new(Guid.CreateVersion7(), "Sr. Meena Raj", IsActive: true, "+919876543210");
    private static readonly CareTeamContact Arun = new(Guid.CreateVersion7(), "Dr. Arun Kumar", IsActive: true, Phone: null);
    private static readonly CareTeamContact Selvi = new(Guid.CreateVersion7(), "Sr. Selvi P", IsActive: true, Phone: " ");
    private static readonly CareTeamContact Kala = new(Guid.CreateVersion7(), "Sr. Kala M", IsActive: false, "+919800000000");

    private static readonly RpmEnrollment Enrollment = new()
    {
        FacilityId = Guid.CreateVersion7(),
        PatientId = Guid.CreateVersion7(),
        Status = RpmEnrollmentStatus.Active,
        StartDate = new DateOnly(2026, 11, 1),
    };

    [Fact]
    public void An_enrolment_with_no_care_team_pages_nobody_and_says_so()
    {
        var paging = CareTeamPaging.For([], []);

        paging.NobodyPaged.ShouldBeTrue();
        paging.Paged.ShouldBeEmpty();
        paging.Gap.ShouldBe("Nobody was paged by SMS: no care team on file.");
    }

    [Fact]
    public void A_care_team_nobody_in_which_is_still_active_pages_nobody()
    {
        var removed = Guid.CreateVersion7();

        var paging = CareTeamPaging.For([Kala.PractitionerId, removed], [Kala]);

        paging.NobodyPaged.ShouldBeTrue();
        paging.Gap.ShouldBe("Nobody was paged by SMS: nobody in the care team is still active.");
    }

    [Fact]
    public void Members_with_no_mobile_number_are_named_and_the_others_paged()
    {
        var paging = CareTeamPaging.For([Meena.PractitionerId, Arun.PractitionerId, Kala.PractitionerId], [Kala, Arun, Meena]);

        paging.Paged.ShouldBe([Meena]);
        paging.WithoutMobile.ShouldBe([Arun]);
        paging.NobodyPaged.ShouldBeFalse();
        paging.Gap.ShouldBe("No mobile number for Dr. Arun Kumar: not paged by SMS.");
    }

    [Fact]
    public void A_care_team_with_no_mobile_number_pages_nobody_and_names_every_member()
    {
        var paging = CareTeamPaging.For([Arun.PractitionerId, Selvi.PractitionerId], [Selvi, Arun]);

        paging.NobodyPaged.ShouldBeTrue();
        paging.WithoutMobile.ShouldBe([Arun, Selvi], "in the care team's order");
        paging.Gap.ShouldBe("Nobody was paged by SMS: no mobile number for Dr. Arun Kumar, Sr. Selvi P.");
    }

    [Fact]
    public void A_care_team_every_member_of_which_has_a_mobile_number_is_paged_without_a_gap()
    {
        var paging = CareTeamPaging.For([Meena.PractitionerId, Meena.PractitionerId], [Meena]);

        paging.Paged.ShouldBe([Meena], "a member named twice is paged once");
        paging.Gap.ShouldBeNull();
        paging.NobodyPaged.ShouldBeFalse();
    }

    [Fact]
    public void The_alert_records_why_it_paged_nobody_and_the_notice_to_the_alert_handlers_says_so()
    {
        var alert = CriticalAlert();

        alert.RecordPaging(CareTeamPaging.For([], []));

        (alert.PagingGap, alert.NobodyPaged).ShouldBe(("Nobody was paged by SMS: no care team on file.", true));
        RpmAlertNotices.Raised(alert, "Kamala (NH-UH-2600123)").ShouldBe((
            "Critical alert, nobody paged: Kamala (NH-UH-2600123)",
            "Critical: Systolic BP 192 mmHg. Nobody was paged by SMS: no care team on file.",
            "critical"));
    }

    [Fact]
    public void An_alert_that_paged_part_of_the_team_records_who_was_left_out_and_notifies_as_before()
    {
        var alert = CriticalAlert();

        alert.RecordPaging(CareTeamPaging.For([Meena.PractitionerId, Arun.PractitionerId], [Meena, Arun]));

        (alert.PagingGap, alert.NobodyPaged).ShouldBe(("No mobile number for Dr. Arun Kumar: not paged by SMS.", false));
        RpmAlertNotices.Raised(alert, "Kamala (NH-UH-2600123)").ShouldBe((
            "Critical alert: Kamala (NH-UH-2600123)", "Critical: Systolic BP 192 mmHg", "critical"));
    }

    [Fact]
    public void A_warning_is_notified_as_a_remote_monitoring_alert()
    {
        var warning = RpmAlert.ForReading(Enrollment, Reading(ReadingSeverity.Warning, 152m), DateTimeOffset.UnixEpoch);

        warning.RecordPaging(CareTeamPaging.For([Meena.PractitionerId], [Meena]));

        RpmAlertNotices.Raised(warning, "Kamala (NH-UH-2600123)").ShouldBe((
            "Remote monitoring alert: Kamala (NH-UH-2600123)", "Out of range: Systolic BP 152 mmHg", "warning"));
    }

    [Fact]
    public void The_record_keeps_to_its_column()
    {
        var alert = CriticalAlert();
        var many = Enumerable.Range(0, 40).Select(i => new CareTeamContact(Guid.CreateVersion7(), $"Sr. Nurse Number {i:00}", true, null)).ToList();

        alert.RecordPaging(CareTeamPaging.For([.. many.Select(m => m.PractitionerId)], many));

        alert.PagingGap!.Length.ShouldBe(RpmAlert.MaxPagingGapLength);
        alert.NobodyPaged.ShouldBeTrue();
    }

    private static RpmAlert CriticalAlert() => RpmAlert.ForReading(Enrollment, Reading(ReadingSeverity.Critical, 192m), DateTimeOffset.UnixEpoch);

    private static RpmReading Reading(ReadingSeverity severity, decimal value) => new()
    {
        EnrollmentId = Enrollment.Id,
        PatientId = Enrollment.PatientId,
        Type = RpmReadingType.SystolicBp,
        Value = value,
        Unit = "mmHg",
        MeasuredAt = DateTimeOffset.UnixEpoch,
        Severity = severity,
        IsOutOfRange = true,
    };
}
