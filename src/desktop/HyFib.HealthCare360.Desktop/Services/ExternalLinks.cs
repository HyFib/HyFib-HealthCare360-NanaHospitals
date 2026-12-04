using HyFib.HealthCare360.Desktop.Bridge;

namespace HyFib.HealthCare360.Desktop.Services;

/// <summary>
/// Web, mail and phone links outside the hospital server, which open in the user's default apps: only once the person at
/// the screen says yes, as a page can try to open anything, and never on a kiosk or display board, which nobody may leave
/// for a browser.
/// </summary>
internal static class ExternalLinks
{
    /// <summary>
    /// Opens <paramref name="url"/> with <paramref name="start"/> once <paramref name="confirm"/> says yes to the question it
    /// is given, and says whether it did. Refused (<see cref="BridgeException"/> <c>not_allowed</c>) when it is not a web,
    /// mail or phone link, or on a kiosk.
    /// </summary>
    public static bool Open(string? url, bool kiosk, Func<string, bool> confirm, Action<Uri> start)
    {
        var uri = Openable(url, kiosk);
        if (!confirm(Question(uri)))
        {
            return false;
        }

        start(uri);
        return true;
    }

    /// <summary>
    /// <paramref name="url"/> as a link that may be opened once the person says yes; refused (<see cref="BridgeException"/>
    /// <c>not_allowed</c>) when it is not a web, mail or phone link, or on a kiosk.
    /// </summary>
    public static Uri Openable(string? url, bool kiosk)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http" or "mailto" or "tel"))
        {
            throw new BridgeException("not_allowed", "Only web, email and phone links can be opened.");
        }

        if (kiosk)
        {
            throw new BridgeException("not_allowed", "Links to other sites do not open on this computer: it is set up as a kiosk.");
        }

        return uri;
    }

    /// <summary>What the person at the screen is asked, naming where the link goes.</summary>
    public static string Question(Uri uri) => uri.Scheme switch
    {
        "mailto" => $"Write an email to {Target(uri)} in your email app?",
        "tel" => $"Call {Target(uri)}?",
        _ => $"Open this page, which is not part of HealthCare360, in your web browser?\n\n{Plain(uri.AbsoluteUri)}",
    };

    // The address or number after "mailto:" or "tel:", without what follows it (a subject, say), and without control or
    // direction characters, which could make the question show another address than the one opened.
    private static string Target(Uri uri) => Plain(Uri.UnescapeDataString(uri.OriginalString[(uri.Scheme.Length + 1)..].Split('?')[0])).Trim();

    private static string Plain(string text) =>
        new([.. text.Where(c => char.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format))]);
}
