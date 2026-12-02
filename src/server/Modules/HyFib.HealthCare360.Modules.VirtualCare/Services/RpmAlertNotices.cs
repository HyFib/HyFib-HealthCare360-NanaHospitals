using HyFib.HealthCare360.Modules.VirtualCare.Domain;

namespace HyFib.HealthCare360.Modules.VirtualCare.Services;

/// <summary>
/// The words of the in-app notices about an alert, and of the page an escalation sends (RPM-03). The patient is named by
/// first name and UHID only (<c>patient</c>), as in the care team's SMS. Every alert handler of the facility reads the
/// notices, so a restricted (VIP) patient is named only <see cref="RestrictedPatient"/> with the UHID, and the notice
/// carries no reading (<c>restricted</c>): the alert itself shows it to whoever may open the record.
/// </summary>
public static class RpmAlertNotices
{
    /// <summary>How a notice names a restricted patient, with the UHID: <c>Restricted patient (NH-UH-2600123)</c>.</summary>
    public static string RestrictedPatient(string uhid) => $"{WorkListPrivacy.RestrictedName} ({uhid})";

    /// <summary>
    /// The notice of a new or escalated alert to the facility's alert handlers and to care-team members who could not be
    /// paged. When nobody was paged by SMS, it says so and why, so the gap is seen at once.
    /// </summary>
    public static (string Title, string Body, string Severity) Raised(RpmAlert alert, string patient, bool restricted = false)
    {
        var critical = alert.Severity == RpmAlertSeverity.Critical;
        var kind = critical ? "Critical alert" : "Remote monitoring alert";
        var severity = critical ? "critical" : "warning";
        var what = What(alert, restricted);
        return alert.NobodyPaged && alert.PagingGap is { } gap
            ? ($"{kind}, nobody paged: {patient}", $"{what}. {gap}", severity)
            : ($"{kind}: {patient}", what, severity);
    }

    /// <summary>The notice of an escalation, to everyone the levels climbed tell in-app.</summary>
    public static (string Title, string Body) Escalated(RpmAlert alert, string patient, int level, int minutes, bool restricted = false) =>
        ($"Critical alert not acknowledged: {patient}",
            $"{What(alert, restricted)}. Nobody has acknowledged it for {minutes} min; escalated to {RpmEscalation.Describe(level)}.");

    /// <summary>What the alert is about: its reading, or for a restricted patient only that the record is restricted.</summary>
    private static string What(RpmAlert alert, bool restricted) => restricted ? WorkListPrivacy.RestrictedText : alert.Message;

    /// <summary>
    /// The longest a value of the escalation page may be. Indian DLT templates commonly cap each variable at 30 characters,
    /// so each is kept under it.
    /// </summary>
    public const int PageValueLength = 29;

    /// <summary>The reading an escalation page carries, without "Critical: ", kept to <see cref="PageValueLength"/> characters.</summary>
    public static string ShortReading(RpmAlert alert)
    {
        var message = alert.Message;
        foreach (var prefix in new[] { "Critical: ", "Out of range: " })
        {
            if (message.StartsWith(prefix, StringComparison.Ordinal))
            {
                message = message[prefix.Length..];
                break;
            }
        }

        return message.Length <= PageValueLength ? message : message[..PageValueLength].TrimEnd();
    }
}
