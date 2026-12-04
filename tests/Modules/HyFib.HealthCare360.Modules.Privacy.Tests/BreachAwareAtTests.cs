using HyFib.HealthCare360.Modules.Privacy.Domain;

namespace HyFib.HealthCare360.Modules.Privacy.Tests;

/// <summary>
/// When the hospital became aware of a breach starts the Board's 72 hours and CERT-In's 6: once either has been told, it
/// stays as it was (review IV-8), so the register's deadlines and its overdue flags cannot be moved after the fact.
/// </summary>
public sealed class BreachAwareAtTests
{
    private static readonly DateTimeOffset Aware = new(2026, 9, 28, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = Aware.AddHours(30);

    private static Breach Recorded(CertInIncidentType? certIn = null) => new()
    {
        BreachNumber = "DPB260007",
        Title = "Reports e-mailed to the wrong patients",
        Description = "Forty lab reports were e-mailed to the wrong addresses.",
        AwareAt = Aware,
        CertInType = certIn,
    };

    [Fact]
    public void It_can_be_corrected_until_the_Board_or_CERT_In_is_told()
    {
        var breach = Recorded();

        breach.ChangeAwareAt(Aware.AddHours(-3), Now).IsSuccess.ShouldBeTrue();

        breach.AwareAt.ShouldBe(Aware.AddHours(-3));
        breach.ReportDueAt.ShouldBe(Aware.AddHours(69));
        breach.IsAwareAtFixed.ShouldBeFalse();
    }

    [Fact]
    public void Once_the_Board_is_told_it_stays_and_so_does_the_deadline()
    {
        var breach = Recorded();
        breach.RecordBoardInformed(Aware.AddHours(4), "DPB/INT/9", Now).IsSuccess.ShouldBeTrue();

        var moved = breach.ChangeAwareAt(Aware.AddHours(20), Now);

        moved.Error!.Fields!.ShouldContainKey("awareAt");
        moved.Error.Message.ShouldContain("Board");
        (breach.AwareAt, breach.ReportDueAt, breach.IsReportOverdue(Aware.AddHours(80))).ShouldBe((Aware, Aware.AddHours(72), true),
            "moving it later would have made an overdue report look on time");
        breach.IsAwareAtFixed.ShouldBeTrue();
    }

    [Fact]
    public void Once_CERT_In_is_told_it_stays()
    {
        var breach = Recorded(CertInIncidentType.DataBreach);
        breach.RecordCertInReported(Aware.AddHours(5), "CERTIN-2026-1", Now).IsSuccess.ShouldBeTrue();

        breach.ChangeAwareAt(Aware.AddHours(2), Now).Error!.Message.ShouldContain("CERT-In");

        breach.CertInReportDueAt.ShouldBe(Aware.AddHours(6));
    }

    [Fact]
    public void The_same_minute_is_no_change_once_fixed_and_a_time_in_the_future_never_is()
    {
        var breach = Recorded();
        breach.ChangeAwareAt(Now.AddMinutes(10), Now).Error!.Fields!.ShouldContainKey("awareAt");

        breach.RecordBoardInformed(Aware.AddHours(4), null, Now).IsSuccess.ShouldBeTrue();

        // The form gives the time to the minute: sending it back unchanged is not a change.
        breach.ChangeAwareAt(Aware.AddSeconds(40), Now).IsSuccess.ShouldBeTrue();
        breach.AwareAt.ShouldBe(Aware);
    }
}
