using System.Globalization;
using System.Text.RegularExpressions;

namespace HyFib.HealthCare360.Desktop.Bridge;

/// <summary>
/// The printers a terminal brings into its session. Remote Desktop names each one "<c>name (redirected 3)</c>", and
/// Citrix (as older Remote Desktop did) "<c>name (from CLIENT) in session 3</c>", where 3 is the session's number, so the
/// name changes each time the terminal signs in again. HC360 finds such a printer again by its name without that part,
/// among the printers of this session only: never a printer another session brought, nor one of the computer's own by
/// the same name. A printer of the computer's own (the only kind a vCloudPoint host has) keeps its name.
/// </summary>
internal static partial class PrinterNames
{
    /// <summary>The printer's name without the session part, and the session it belongs to (null: not a session's printer).</summary>
    internal static (string Name, int? Session) Split(string printer)
    {
        var match = RemoteDesktop().Match(printer);
        if (!match.Success)
        {
            match = Citrix().Match(printer);
        }

        return match.Success && int.TryParse(match.Groups["session"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var session)
            ? (match.Groups["name"].Value, session)
            : (printer, null);
    }

    /// <summary>
    /// The installed printer a saved name stands for, as Windows spells it now, or null when there is none: a printer of
    /// the computer's own by its name, and one a terminal brought by its name apart from the session part, among the
    /// printers of <paramref name="session"/> only (none when it is null).
    /// </summary>
    internal static string? Resolve(string saved, IEnumerable<string> installed, int? session)
    {
        var (name, of) = Split(saved);
        return of is null
            ? installed.FirstOrDefault(p => string.Equals(p, saved, StringComparison.OrdinalIgnoreCase))
            : installed.FirstOrDefault(p => Split(p) is (var own, { } its)
                                            && its == session
                                            && string.Equals(own, name, StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"^(?<name>.+?) \(redirected (?<session>[0-9]{1,9})\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex RemoteDesktop();

    [GeneratedRegex(@"^(?<name>.+?) \(from [^()]+\) in session (?<session>[0-9]{1,9})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Citrix();
}
