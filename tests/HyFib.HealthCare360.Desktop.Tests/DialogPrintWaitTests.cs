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
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(-1), "reception", "[1a2b3c4d] Bill", Opened, "reception", "1a2b3c4d").ShouldBeFalse();
    }

    [Fact]
    public void A_job_another_terminal_sent_is_not_this_print()
    {
        // vCloudPoint terminals share the host's printers, each signed in as its own Windows account.
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(5), "pharmacy", "[1a2b3c4d] Bill", Opened, "reception", "1a2b3c4d").ShouldBeFalse();
    }

    [Fact]
    public void The_account_is_matched_with_or_without_its_domain()
    {
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(5), "reception", "[1a2b3c4d] Bill", Opened, @"NANA\Reception", "1a2b3c4d").ShouldBeTrue();
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(5), @"NANA\reception", "[1a2b3c4d] Bill", Opened, "Reception", "1a2b3c4d").ShouldBeTrue();
    }

    [Fact]
    public void A_second_print_of_the_same_page_is_not_this_print()
    {
        // The same account can print "Medicine labels" twice while the first dialog is still open.
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(5), "reception", "[9f8e7d6c] Medicine labels", Opened, "reception", "1a2b3c4d").ShouldBeFalse();
    }

    [Fact]
    public void What_the_spooler_does_not_give_is_not_held_against_a_job()
    {
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(5), null, null, Opened, "reception", "1a2b3c4d").ShouldBeTrue();
    }

    [Fact]
    public void The_marker_starts_the_title_so_a_shortened_job_name_keeps_it()
    {
        var html = DialogPrintWait.Mark("<!doctype html><html><head><meta charset=\"utf-8\"><title>Final bill for a long inpatient stay</title></head></html>", "1a2b3c4d");
        html.ShouldContain("<title>[1a2b3c4d] Final bill for a long inpatient stay</title>");
        DialogPrintWait.IsThisPrint(Opened.AddSeconds(5), "reception", "[1a2b3c4d] Final bill for", Opened, "reception", "1a2b3c4d").ShouldBeTrue();
    }

    [Fact]
    public void A_document_without_a_title_gets_the_marker_as_its_title()
    {
        DialogPrintWait.Mark("<html><head><meta charset=\"utf-8\"></head><body>Rx</body></html>", "1a2b3c4d")
            .ShouldBe("<html><head><title>[1a2b3c4d]</title><meta charset=\"utf-8\"></head><body>Rx</body></html>");
        DialogPrintWait.Mark("<p>Rx</p>", "1a2b3c4d").ShouldBe("<title>[1a2b3c4d]</title><p>Rx</p>");
    }

    [Fact]
    public void Each_print_gets_its_own_marker()
    {
        var marker = DialogPrintWait.NewMarker();
        marker.Length.ShouldBe(8);
        DialogPrintWait.NewMarker().ShouldNotBe(marker);
    }
}
