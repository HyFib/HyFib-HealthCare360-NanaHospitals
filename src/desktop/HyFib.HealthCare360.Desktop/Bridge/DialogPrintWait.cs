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
    /// Whether a job in a queue is this print's: sent since the dialog opened, by this Windows account, and named with this
    /// print's <paramref name="marker"/> (<see cref="Mark"/>). Several terminals share a host's printers, and one account
    /// can print the same document twice ("Medicine labels"), so neither another terminal's job nor a second print of the
    /// same page may end the wait. A submitter or name the spooler does not give is not held against the job.
    /// </summary>
    internal static bool IsThisPrint(DateTime submittedUtc, string? submitter, string? jobName, DateTime openedUtc, string user, string marker)
    {
        if (submittedUtc < openedUtc)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(submitter) && !SameAccount(submitter, user))
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(jobName) || jobName.Contains(marker, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The spooler gives the account without its domain; Windows may give it with one (<c>DOMAIN\name</c>).</summary>
    private static bool SameAccount(string submitter, string user)
    {
        static string Bare(string account) => account[(account.LastIndexOf('\\') + 1)..];
        return string.Equals(Bare(submitter.Trim()), Bare(user.Trim()), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A marker for one print, short enough to sit in a job name: eight hex digits.</summary>
    internal static string NewMarker() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>
    /// The document with <paramref name="marker"/> at the start of its title, which the spooler uses as the job name. At the
    /// start, so a spooler that cuts a long name short keeps it. A document without a title gets one that is the marker.
    /// </summary>
    internal static string Mark(string html, string marker)
    {
        var open = html.IndexOf("<title", StringComparison.OrdinalIgnoreCase);
        var start = open < 0 ? -1 : html.IndexOf('>', open);
        if (start >= 0 && html.IndexOf("</title>", start, StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return html.Insert(start + 1, $"[{marker}] ");
        }

        var head = html.IndexOf("<head", StringComparison.OrdinalIgnoreCase);
        var headEnd = head < 0 ? -1 : html.IndexOf('>', head);
        return headEnd >= 0
            ? html.Insert(headEnd + 1, $"<title>[{marker}]</title>")
            : $"<title>[{marker}]</title>" + html;
    }
}
