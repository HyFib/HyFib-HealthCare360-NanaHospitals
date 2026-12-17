using HyFib.HealthCare360.Desktop.Bridge;

namespace HyFib.HealthCare360.Desktop.Tests;

/// <summary>
/// A document shown in the Windows print dialog must outlive the dialog: closed while the dialog is open, Print does
/// nothing. These are the rules for how long it is kept and which spooler job is this print's (<see cref="DialogPrintWait"/>),
/// which need no printer or spooler.
/// </summary>
public sealed class DialogPrintWaitTests
{
    private static readonly DateTime Opened = new(2026, 12, 17, 5, 12, 0, DateTimeKind.Utc);

    [Fact]
    public void The_document_is_kept_while_no_job_is_seen()
    {
        // The old code closed it here, 30 seconds in: a person still choosing in the dialog lost the bill.
        DialogPrintWait.IsDone(TimeSpan.FromSeconds(30), null, false).ShouldBeFalse();
        DialogPrintWait.IsDone(TimeSpan.FromMinutes(4), null, false).ShouldBeFalse();
    }

    [Fact]
    public void The_document_is_closed_at_the_limit()
    {
        DialogPrintWait.IsDone(DialogPrintWait.Limit, null, false).ShouldBeTrue();
        DialogPrintWait.IsDone(DialogPrintWait.Limit, TimeSpan.FromSeconds(1), true).ShouldBeTrue();
    }

    [Fact]
    public void The_document_is_kept_while_the_job_spools()
    {
        DialogPrintWait.IsDone(TimeSpan.FromSeconds(50), TimeSpan.FromSeconds(20), true).ShouldBeFalse();
    }

    [Fact]
    public void The_document_is_closed_a_little_after_the_job_has_spooled()
    {
        DialogPrintWait.IsDone(TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(2), false).ShouldBeFalse();
        DialogPrintWait.IsDone(TimeSpan.FromSeconds(45), DialogPrintWait.SpoolGrace, false).ShouldBeTrue();
    }

    [Fact]
    public void A_job_sent_before_the_dialog_opened_is_not_this_print()
    {
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(-1), "reception", "Bill NH-104", Opened, "reception", "Bill NH-104").ShouldBeFalse();
    }

    [Fact]
    public void A_job_another_terminal_sent_is_not_this_print()
    {
        // vCloudPoint terminals share the host's printers, each signed in as its own Windows account.
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(5), "pharmacy", "Bill NH-104", Opened, "reception", "Bill NH-104").ShouldBeFalse();
    }

    [Fact]
    public void The_account_is_matched_with_or_without_its_domain()
    {
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(5), "reception", "Bill", Opened, @"NANA\Reception", "Bill").ShouldBeTrue();
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(5), @"NANA\reception", "Bill", Opened, "Reception", "Bill").ShouldBeTrue();
    }

    [Fact]
    public void A_job_named_after_another_document_is_not_this_print()
    {
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(5), "reception", "Token 12", Opened, "reception", "Bill NH-104").ShouldBeFalse();
    }

    [Fact]
    public void What_the_spooler_does_not_give_is_not_held_against_a_job()
    {
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(5), null, null, Opened, "reception", "Bill NH-104").ShouldBeTrue();
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(5), "reception", "Bill NH-104", Opened, "reception", null).ShouldBeTrue();
    }

    [Fact]
    public void A_long_title_matches_a_job_name_the_spooler_cut_short()
    {
        var title = "Final bill for Lakshmi Narayanan, inpatient stay 12 to 17 December";
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(5), "reception", title[..45], Opened, "reception", title).ShouldBeTrue();
    }

    [Fact]
    public void The_title_is_read_from_the_document_and_decoded()
    {
        DialogPrintWait.Title("<!doctype html><html><head><meta charset=\"utf-8\"><title>Bill &lt;NH-104&gt;</title></head></html>")
            .ShouldBe("Bill <NH-104>");
    }

    [Fact]
    public void A_document_without_a_title_has_none()
    {
        DialogPrintWait.Title("<html><body>Rx</body></html>").ShouldBeNull();
        DialogPrintWait.Title("<html><head><title>  </title></head></html>").ShouldBeNull();
        DialogPrintWait.Title("<html><head><title>never closed").ShouldBeNull();
    }
}
