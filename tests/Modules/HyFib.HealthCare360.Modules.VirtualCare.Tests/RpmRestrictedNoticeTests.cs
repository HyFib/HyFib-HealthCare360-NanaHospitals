using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Services;

namespace HyFib.HealthCare360.Modules.VirtualCare.Tests;

/// <summary>
/// Every alert handler of the facility reads the in-app notices about an alert, whoever may open the record: a restricted
/// (VIP) patient is named there only as a restricted patient with the UHID, and the notice carries no reading. Before,
/// they read "Critical alert: Kamala (NH-UH-2600123)" and "Critical: Systolic BP 192 mmHg" like any other.
/// </summary>
public sealed class RpmRestrictedNoticeTests
{
    private const string Uhid = "NH-UH-2600123";

    private static readonly RpmEnrollment Enrollment = new()
    {
        FacilityId = Guid.CreateVersion7(),
        PatientId = Guid.CreateVersion7(),
        Status = RpmEnrollmentStatus.Active,
        StartDate = new DateOnly(2026, 11, 1),
    };

    [Fact]
    public void A_restricted_patient_is_named_by_uhid_only()
    {
        RpmAlertNotices.RestrictedPatient(Uhid).ShouldBe("Restricted patient (NH-UH-2600123)");
    }

    [Fact]
    public void The_notice_of_a_restricted_patients_alert_carries_no_reading()
    {
        var alert = CriticalAlert();
        alert.RecordPaging(CareTeamPaging.For([], []));

        var (title, body, severity) = RpmAlertNotices.Raised(alert, RpmAlertNotices.RestrictedPatient(Uhid), restricted: true);

        title.ShouldBe("Critical alert, nobody paged: Restricted patient (NH-UH-2600123)");
        body.ShouldBe("Restricted record. Nobody was paged by SMS: no care team on file.");
        body.ShouldNotContain("192");
        severity.ShouldBe("critical", "what needs attention stays");
    }

    [Fact]
    public void The_notice_of_an_escalation_carries_no_reading_either()
    {
        var (title, body) = RpmAlertNotices.Escalated(CriticalAlert(), RpmAlertNotices.RestrictedPatient(Uhid), level: 1, minutes: 20, restricted: true);

        title.ShouldBe("Critical alert not acknowledged: Restricted patient (NH-UH-2600123)");
        body.ShouldStartWith("Restricted record. Nobody has acknowledged it for 20 min");
        body.ShouldNotContain("Systolic");
    }

    [Fact]
    public void Anyone_else_is_named_and_their_reading_shown_as_before()
    {
        RpmAlertNotices.Escalated(CriticalAlert(), "Kamala (NH-UH-2600123)", level: 1, minutes: 20).Body
            .ShouldStartWith("Critical: Systolic BP 192 mmHg. Nobody has acknowledged it for 20 min");
    }

    private static RpmAlert CriticalAlert() => RpmAlert.ForReading(Enrollment, new RpmReading
    {
        EnrollmentId = Enrollment.Id,
        PatientId = Enrollment.PatientId,
        Type = RpmReadingType.SystolicBp,
        Value = 192m,
        Unit = "mmHg",
        MeasuredAt = DateTimeOffset.UnixEpoch,
        Severity = ReadingSeverity.Critical,
        IsOutOfRange = true,
    }, DateTimeOffset.UnixEpoch);
}
