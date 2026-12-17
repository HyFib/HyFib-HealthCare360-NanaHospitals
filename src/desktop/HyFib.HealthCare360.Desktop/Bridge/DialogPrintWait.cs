using System.Net;

namespace HyFib.HealthCare360.Desktop.Bridge;

/// <summary>A job a printer took while the print dialog was open: whose queue, its state, and whether it is still spooling.</summary>
internal sealed record DialogJob(string Printer, PrinterCondition Condition, bool Spooling);

/// <summary>
/// How long a document shown in the Windows print dialog is kept. WebView2 does not say when its system dialog closes or
/// whether the person pressed Print, and closing the document while the dialog is open makes Print do nothing. So the
/// document stays until a job of this person's reaches a printer and has finished spooling, or until <see cref="Limit"/>
/// passes (the dialog was cancelled, or the job printed and left the queue before it was seen).
/// <para>
/// Before this, the document was closed 30 seconds after the dialog opened. A bill printed by someone who took longer
/// than that, at a busy counter or on a slow host serving several terminals, never reached the printer.
/// </para>
/// </summary>
internal static class DialogPrintWait
{
    /// <summary>The longest a document is kept for the dialog. Nobody waits in a print dialog this long.</summary>
    internal static readonly TimeSpan Limit = TimeSpan.FromMinutes(5);

    /// <summary>How often the printers are asked for a new job while the dialog may be open.</summary>
    internal static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);

    /// <summary>How long a job is given after it is seen and no longer spooling, for the last of it to reach the queue.</summary>
    internal static readonly TimeSpan SpoolGrace = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Whether the document can be closed now. <paramref name="elapsed"/> is the time since the dialog opened;
    /// <paramref name="sinceJobSeen"/> the time since this person's job was first seen in a queue (null: not yet);
    /// <paramref name="spooling"/> whether that job is still being spooled.
    /// </summary>
    internal static bool IsDone(TimeSpan elapsed, TimeSpan? sinceJobSeen, bool spooling) =>
        elapsed >= Limit || (sinceJobSeen is { } seen && !spooling && seen >= SpoolGrace);

    /// <summary>
    /// Whether a job in a queue is this print's: sent since the dialog opened, by this Windows account, and named after
    /// the document when the document has a title. Several terminals share a host's printers, so a job another terminal
    /// sent meanwhile must not end the wait. A submitter or name the spooler does not give is not held against the job.
    /// </summary>
    internal static bool IsThisPrint(DateTime submittedUtc, string? submitter, string? jobName, DateTime openedUtc, string user, string? title)
    {
        if (submittedUtc < openedUtc)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(submitter) && !SameAccount(submitter, user))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(jobName))
        {
            return true;
        }

        // The spooler may cut a long name short, so the start of the title is enough.
        var start = title.Length > 40 ? title[..40] : title;
        return jobName.Contains(start, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The spooler gives the account without its domain; Windows may give it with one (<c>DOMAIN\name</c>).</summary>
    private static bool SameAccount(string submitter, string user)
    {
        static string Bare(string account) => account[(account.LastIndexOf('\\') + 1)..];
        return string.Equals(Bare(submitter.Trim()), Bare(user.Trim()), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The document's title as the spooler would name the job, or null when it has none.</summary>
    internal static string? Title(string html)
    {
        var open = html.IndexOf("<title", StringComparison.OrdinalIgnoreCase);
        if (open < 0)
        {
            return null;
        }

        var start = html.IndexOf('>', open);
        var end = start < 0 ? -1 : html.IndexOf("</title>", start, StringComparison.OrdinalIgnoreCase);
        if (end < 0)
        {
            return null;
        }

        var title = WebUtility.HtmlDecode(html[(start + 1)..end]).Trim();
        return title.Length == 0 ? null : title;
    }
}
