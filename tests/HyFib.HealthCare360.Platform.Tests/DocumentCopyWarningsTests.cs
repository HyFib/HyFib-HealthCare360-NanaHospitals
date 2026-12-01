using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// DED-20, gap review D2: System health says when documents are on this server alone because their copy to OneDrive
/// fails, critically once that has lasted ten minutes with a document waiting (the hospital's decision: saving goes on,
/// with a critical alert), and at once for a reason that needs IT even with none waiting; and names documents that
/// cannot be copied for their own reason, those saved before the copy was set up, the certificate before it expires, and
/// a live server whose documents are not copied at all.
/// </summary>
public sealed class DocumentCopyWarningsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly (DateTimeOffset, string) Certificate = (Start.AddYears(2), "ABCDEF0123456789ABCDEF0123456789ABCDEF01");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Nothing_is_said_while_documents_are_copied()
    {
        DocumentCopyWarnings.Warnings(DocumentCopyCounts.None, null, Certificate, null, Start).ShouldBeEmpty();
        DocumentCopyWarnings.Warnings(new DocumentCopyCounts(2, 0, 0, null), null, Certificate, null, Start)
            .ShouldBeEmpty("two copies tried a moment ago, not failing: the background copy is at them");
    }

    [Fact]
    public void Copies_failing_ten_minutes_with_documents_waiting_page_it_on_call_with_what_to_do()
    {
        var failing = new DocumentCopyHealth.Failing(Start, OneDriveFailure.Unreachable, "Microsoft Graph (graph.microsoft.com) could not be reached: No such host is known.");
        var waiting = new DocumentCopyCounts(3, 0, 0, null);

        DocumentCopyWarnings.Warnings(waiting, failing, Certificate, null, Start.AddMinutes(9)).ShouldBeEmpty("an outage of a few minutes passes, and the copy follows");

        var warning = DocumentCopyWarnings.Warnings(waiting, failing, Certificate, null, Start.AddMinutes(10)).ShouldHaveSingleItem();
        (warning.Code, warning.Severity).ShouldBe((DocumentCopyWarnings.FailingCode, "critical"));
        warning.Message.ShouldStartWith("3 document(s) are on this server alone: copying them to OneDrive has failed since");
        warning.Message.ShouldContain("No such host is known.");
        warning.Message.ShouldContain("check the server's internet connection. Saving goes on meanwhile.");
    }

    [Fact]
    public void The_internet_down_with_nothing_waiting_is_no_alert_but_a_sign_in_that_fails_is()
    {
        var offline = new DocumentCopyHealth.Failing(Start, OneDriveFailure.Unreachable, "could not be reached");
        DocumentCopyWarnings.Warnings(DocumentCopyCounts.None, offline, Certificate, null, Start.AddHours(2)).ShouldBeEmpty("no document is at risk");

        var signIn = new DocumentCopyHealth.Failing(Start, OneDriveFailure.Credentials, "Microsoft Entra ID refused HC360's sign-in (401): invalid_client: AADSTS700027");
        var warning = DocumentCopyWarnings.Warnings(DocumentCopyCounts.None, signIn, Certificate, null, Start.AddMinutes(10)).ShouldHaveSingleItem();
        (warning.Code, warning.Severity).ShouldBe((DocumentCopyWarnings.FailingCode, "critical"));
        warning.Message.ShouldStartWith("Copying documents to OneDrive has failed since");
        warning.Message.ShouldContain("so the next document saved would be on this server alone");
        warning.Message.ShouldContain("run Enable-HC360DocumentCopy.ps1 again on this server");

        foreach (var (failure, advice) in new[]
        {
            (OneDriveFailure.Refused, "give it the OneDrive again"),
            (OneDriveFailure.Full, "The OneDrive is full"),
            (OneDriveFailure.NotFound, "HealthCare360:DocumentCopy:DriveId"),
        })
        {
            DocumentCopyWarnings.Warnings(DocumentCopyCounts.None, signIn with { Failure = failure }, Certificate, null, Start.AddMinutes(10))
                .ShouldHaveSingleItem().Message.ShouldContain(advice);
        }
    }

    [Fact]
    public void Documents_that_cannot_be_copied_for_their_own_reason_are_named()
    {
        var stuck = new DocumentCopyCounts(4, 0, 2, "The document's file is not in HC360's documents folder, so there is nothing to copy: restore it from a backup.");

        var warning = DocumentCopyWarnings.Warnings(stuck, null, Certificate, null, Start).ShouldHaveSingleItem();

        (warning.Code, warning.Severity).ShouldBe((DocumentCopyWarnings.StuckCode, "warning"));
        warning.Message.ShouldStartWith("2 document(s) are on this server alone: each could not be copied to OneDrive in 3 tries or more");
        warning.Message.ShouldContain("restore it from a backup.");
    }

    [Fact]
    public void Documents_saved_before_the_copy_was_set_up_are_said_to_be_copying_while_copies_go()
    {
        var backlog = new DocumentCopyCounts(1200, 1180, 0, null);

        var warning = DocumentCopyWarnings.Warnings(backlog, null, Certificate, null, Start).ShouldHaveSingleItem();
        (warning.Code, warning.Severity).ShouldBe((DocumentCopyWarnings.BacklogCode, "warning"));
        warning.Message.ShouldStartWith("1180 document(s) saved before the copy to OneDrive was set up are not copied yet");

        var failing = new DocumentCopyHealth.Failing(Start, OneDriveFailure.Unreachable, "could not be reached");
        DocumentCopyWarnings.Warnings(backlog, failing, Certificate, null, Start.AddMinutes(10)).Select(w => w.Code)
            .ShouldBe([DocumentCopyWarnings.FailingCode], "the failure says it all");
    }

    [Fact]
    public void The_certificate_is_named_a_month_before_it_expires_and_critically_once_expired_or_missing()
    {
        DocumentCopyWarnings.Warnings(DocumentCopyCounts.None, null, (Start.AddDays(31), "AB"), null, Start).ShouldBeEmpty();

        var soon = DocumentCopyWarnings.Warnings(DocumentCopyCounts.None, null, (Start.AddDays(20), "AB"), null, Start).ShouldHaveSingleItem();
        (soon.Code, soon.Severity).ShouldBe((DocumentCopyWarnings.CertificateCode, "warning"));
        soon.Message.ShouldContain("(AB) expires on 21 Dec 2026");
        soon.Message.ShouldContain("Enable-HC360DocumentCopy.ps1 -NewCertificate");

        var expired = DocumentCopyWarnings.Warnings(DocumentCopyCounts.None, null, (Start.AddDays(-1), "AB"), null, Start).ShouldHaveSingleItem();
        (expired.Severity, expired.Message.Contains("documents are no longer copied", StringComparison.Ordinal)).ShouldBe(("critical", true));

        var missing = DocumentCopyWarnings.Warnings(DocumentCopyCounts.None, null, null, "certificate AB is not in the Local Computer's Personal store", Start).ShouldHaveSingleItem();
        (missing.Code, missing.Severity).ShouldBe((DocumentCopyWarnings.CertificateCode, "critical"));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task A_live_server_whose_documents_are_not_copied_says_so(bool demonstration, bool warns)
    {
        var options = Options.Create(new PlatformOptions { SeedDemoData = demonstration });
        var copier = new DocumentCopier(new OneDriveFolder(options, null!, null!), new DocumentCopySignal(), new DocumentCopyHealth(TimeProvider.System), options,
            NullLogger<DocumentCopier>.Instance);

        var warnings = await new DocumentCopyWarnings(null!, copier, new DocumentCopyHealth(TimeProvider.System), null!, options, new StandbyMode(TimeProvider.System), TimeProvider.System)
            .WarningsAsync(Ct);

        warnings.Select(w => w.Code).ShouldBe(warns ? [DocumentCopyWarnings.OffCode] : []);
    }

    [Fact]
    public void Copies_fail_from_the_first_failure_until_one_goes_and_onedrive_is_checked_hourly_and_while_they_fail()
    {
        var clock = new Clock(Start);
        var health = new DocumentCopyHealth(clock);
        health.DueForProbe().ShouldBeTrue("never reached yet");

        health.Reached();
        health.DueForProbe().ShouldBeFalse();
        clock.Now = Start.AddMinutes(59);
        health.DueForProbe().ShouldBeFalse();
        clock.Now = Start.AddHours(1);
        health.DueForProbe().ShouldBeTrue("hourly");

        health.Failed(OneDriveFailure.Unreachable, "first");
        clock.Now = Start.AddHours(2);
        health.Failed(OneDriveFailure.Credentials, "second");
        health.Current.ShouldBe(new DocumentCopyHealth.Failing(Start.AddHours(1), OneDriveFailure.Credentials, "second"), "since the first, for the latest reason");
        health.DueForProbe().ShouldBeTrue("while failing");

        health.Reached();
        health.Current.ShouldBeNull();
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
