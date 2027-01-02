namespace HyFib.HealthCare360.Desktop.Services;

/// <summary>What "Enrol this computer" does, from what the account holds and what the server says of it.</summary>
internal enum EnrolmentStep
{
    /// <summary>Ask for a code: no enrolment, one that cannot be used, or one the server no longer accepts.</summary>
    AskForCode,

    /// <summary>The server accepts this enrolment: another leaves it behind in Administration › Devices, so ask first.</summary>
    AlreadyEnrolled,

    /// <summary>The server did not answer, so neither can be told, and no code could be used.</summary>
    ServerUnreachable,
}

/// <summary>
/// Enrolling this computer with a one-time code (SRS DED-05), at setup or later on. Everything that guards it is the server's:
/// who makes a code and who approves it, how long it lasts, and that it works once. HC360 Desktop only passes on what is typed.
/// </summary>
internal static class DeviceEnrolment
{
    public const int MaxNameLength = 100;

    private const int CodeLength = 8;

    /// <summary>What to correct in what was typed before the server is asked, or null.</summary>
    public static string? Problem(string code, string name)
    {
        if (code.Replace("-", string.Empty, StringComparison.Ordinal).Length != CodeLength)
        {
            return "Enter the 8-character enrolment code, for example ABCD-1234.";
        }

        return name.Length is 0 or > MaxNameLength
            ? "Enter a name for this computer (up to 100 characters), for example OPD Reception 2."
            : null;
    }

    /// <summary>
    /// The name offered: the computer's with the Windows account's, since each account is a device of its own, and a computer
    /// that serves several terminals would otherwise list as many devices of one name, none of which IT could tell to revoke.
    /// </summary>
    public static string SuggestedName(string computer, string account)
    {
        var name = $"{computer} ({account})";
        return name.Length <= MaxNameLength ? name : name[..MaxNameLength];
    }

    /// <param name="isEnrolled">The account holds an enrolment it can use (<see cref="DesktopSettings.IsEnrolled"/>).</param>
    /// <param name="server">What the server said of that enrolment; not asked when there is none.</param>
    public static EnrolmentStep Next(bool isEnrolled, HeartbeatOutcome? server) => (isEnrolled, server) switch
    {
        (false, _) or (true, HeartbeatOutcome.Revoked) => EnrolmentStep.AskForCode,
        (true, HeartbeatOutcome.Ok) => EnrolmentStep.AlreadyEnrolled,
        _ => EnrolmentStep.ServerUnreachable,
    };
}
