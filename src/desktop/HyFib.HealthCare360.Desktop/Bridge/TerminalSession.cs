using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Serilog;

namespace HyFib.HealthCare360.Desktop.Bridge;

/// <summary>
/// The terminal a person works at when HC360 Desktop runs in their session on a computer that serves several terminals
/// at once: a vCloudPoint host and its zero clients, a Remote Desktop host and its thin clients (Citrix and MultiPoint
/// alike), or a VMware Horizon desktop. Each terminal has printers of its own beside it, so HC360 keeps the printers per
/// terminal there (<see cref="PrinterSetupStore"/>).
/// </summary>
/// <param name="Name">
/// The name the terminal gives its session (its client name), or the Windows account signed in to the session when it
/// gives none, or when IT's policy says to tell the terminals apart by account.
/// </param>
/// <param name="IdentifiedBy"><see cref="ByClient"/> or <see cref="ByAccount"/>.</param>
/// <param name="NameShared">
/// Another session on this computer has the same name now, so HC360 cannot tell those terminals apart: they share one
/// setup of printers until each has a name of its own.
/// </param>
internal sealed record TerminalInfo(string Name, string IdentifiedBy, bool NameShared = false)
{
    public const string ByClient = "client";
    public const string ByAccount = "account";
}

/// <summary>Another session running on this computer now, as Windows describes it.</summary>
internal sealed record OtherSession(string? ClientName, string? Account);

/// <summary>
/// The <c>terminals</c> entry of the machine policy: how terminals are told apart, and the printers IT fixed for some of
/// them. <c>"identifyBy": "account"</c> keeps the printers per Windows account even where the terminals give their
/// sessions a name, for terminals that all give the same one.
/// </summary>
/// <param name="Printers">Each terminal's printers, by its name as Printers on this terminal shows it.</param>
internal sealed record TerminalPolicy(string? IdentifyBy = null, Dictionary<string, WorkstationPrinters>? Printers = null)
{
    public bool ByAccount => string.Equals(IdentifyBy, TerminalInfo.ByAccount, StringComparison.OrdinalIgnoreCase);

    /// <summary>The printers IT fixed for the terminal, or null when it fixed none for it.</summary>
    public WorkstationPrinters? PrintersOf(TerminalInfo terminal) =>
        Printers?.FirstOrDefault(entry => string.Equals(entry.Key.Trim(), terminal.Name, StringComparison.OrdinalIgnoreCase)).Value;
}

/// <summary>
/// Which terminal this session is on, read from Windows each time it is asked: a session can be disconnected at one
/// terminal and taken up again at another. The computer's own screen (its console) is no terminal: there HC360 keeps the
/// printers of the computer, as on any workstation.
/// </summary>
internal static partial class TerminalSession
{
    /// <summary>Terminal names longer than this are cut (Windows gives client names of at most 20 characters).</summary>
    public const int MaxNameLength = 64;

    /// <summary>The Windows session this HC360 Desktop runs in.</summary>
    public static int SessionId { get; } = Process.GetCurrentProcess().SessionId;

    /// <summary>
    /// The terminal this session is on now, or null on the computer's own screen. A session is a terminal's when it is a
    /// remote session (Remote Desktop, vCloudPoint, Citrix) or not the one on the computer's own screen, or when VMware
    /// Horizon names the client it was opened from. Whatever Windows will not say counts as unknown, never as an error.
    /// </summary>
    public static TerminalInfo? Current(TerminalPolicy? policy)
    {
        try
        {
            var horizon = HorizonClientName(SessionId);
            if (horizon is null && !IsRemoteSession(SessionId))
            {
                return null;
            }

            return Identify(policy?.ByAccount == true, horizon ?? ClientName(SessionId), Account(), OtherSessions(SessionId));
        }
        catch (Exception ex) when (ex is ExternalException or DllNotFoundException or EntryPointNotFoundException
                                       or SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.Warning(ex, "Windows did not say which terminal session {Session} is on; the computer's printers are used", SessionId);
            return null;
        }
    }

    /// <summary>
    /// The terminal of a remote session: by the name its client gives it, else (or when IT says so) by the Windows account,
    /// and whether another session on the computer now has the same name.
    /// </summary>
    /// <param name="others">The other sessions in use on the computer now (not those disconnected).</param>
    internal static TerminalInfo Identify(bool byAccount, string? clientName, string account, IReadOnlyCollection<OtherSession> others)
    {
        if (!byAccount && Clean(clientName) is { } client)
        {
            return new TerminalInfo(client, TerminalInfo.ByClient, others.Any(o => Same(Clean(o.ClientName), client)));
        }

        var name = Clean(account) ?? "Unknown account";
        return new TerminalInfo(name, TerminalInfo.ByAccount, others.Any(o => Same(Clean(o.Account), name)));
    }

    /// <summary>
    /// Whether the terminal the screen showed (<paramref name="shown"/>, null for the computer's own screen) is still the
    /// one this session is on: a session taken up at another terminal since must not save its printers for that one.
    /// </summary>
    /// <exception cref="BridgeException">The session is on another terminal now.</exception>
    internal static void CheckStillOn(string? shown, TerminalInfo? now)
    {
        if (Same(Clean(shown), now?.Name))
        {
            return;
        }

        throw new BridgeException(
            "terminal_changed",
            now is null
                ? "This session moved to the computer's own screen since the printers were shown. Check the computer's printers and save again."
                : $"This session moved to terminal '{now.Name}' since the printers were shown. Check that terminal's printers and save again.");
    }

    /// <summary>
    /// The file a terminal's printers are kept in: its name in letters, digits, '-' and '_', and a hash of the whole name
    /// (as Windows compares names, without case), so that no name can reach outside the folder and two names that differ
    /// only in the characters left out keep files of their own.
    /// </summary>
    internal static string FileName(TerminalInfo terminal)
    {
        var kind = terminal.IdentifiedBy == TerminalInfo.ByAccount ? TerminalInfo.ByAccount : TerminalInfo.ByClient;
        var readable = new string(terminal.Name
            .Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? char.ToLowerInvariant(c) : '_')
            .Take(40)
            .ToArray());
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{kind}:{terminal.Name.ToUpperInvariant()}")))[..12];
        return $"{kind}-{readable}-{hash}.json";
    }

    /// <summary>The name without control characters or the spaces around it, cut to <see cref="MaxNameLength"/>; null when empty.</summary>
    internal static string? Clean(string? name)
    {
        var text = name is null ? null : new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length > MaxNameLength ? text[..MaxNameLength].TrimEnd() : text;
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsRemoteSession(int session)
    {
        if (NativeMethods.GetSystemMetrics(NativeMethods.SmRemoteSession) != 0)
        {
            return true;
        }

        // A station a multi-user host serves itself (as zero clients on USB are) need not count as remote, but it is not
        // the session on the computer's own screen either. None is on it for a moment while sessions switch.
        var console = NativeMethods.WTSGetActiveConsoleSessionId();
        return console != uint.MaxValue && console != (uint)session;
    }

    /// <summary>
    /// The client VMware Horizon opened this session from (<c>ViewClient_Machine_Name</c>, which the Horizon agent keeps
    /// in the session's volatile environment). Horizon runs a desktop on its virtual machine's own screen, so it is the
    /// one sign of a terminal there.
    /// </summary>
    private static string? HorizonClientName(int session)
    {
        const string volatileEnvironment = "Volatile Environment";
        const string value = "ViewClient_Machine_Name";
        using var root = Registry.CurrentUser.OpenSubKey(volatileEnvironment);
        if (root is null)
        {
            return null;
        }

        using var perSession = root.OpenSubKey(session.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Clean(perSession?.GetValue(value) as string) ?? Clean(root.GetValue(value) as string);
    }

    private static string Account()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.Name;
    }

    /// <summary>The name the session's client gave it (Remote Desktop, vCloudPoint, Citrix), or null when it gave none.</summary>
    private static string? ClientName(int session) => Query(session, NativeMethods.WtsClientName);

    /// <summary>
    /// The other sessions in use on the computer now, with the client and account of each that Windows lets this user read.
    /// </summary>
    private static List<OtherSession> OtherSessions(int session)
    {
        var found = new List<OtherSession>();
        if (!NativeMethods.WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var sessions, out var count))
        {
            return found;
        }

        try
        {
            var size = Marshal.SizeOf<NativeMethods.SessionInfo>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<NativeMethods.SessionInfo>(sessions + (i * size));
                if (info.SessionId == session || info.State != NativeMethods.WtsActive)
                {
                    continue;
                }

                var user = Query(info.SessionId, NativeMethods.WtsUserName);
                var domain = Query(info.SessionId, NativeMethods.WtsDomainName);
                found.Add(new OtherSession(
                    Query(info.SessionId, NativeMethods.WtsClientName),
                    user is null ? null : domain is null ? user : $@"{domain}\{user}"));
            }
        }
        finally
        {
            NativeMethods.WTSFreeMemory(sessions);
        }

        return found;
    }

    private static string? Query(int session, int what)
    {
        if (!NativeMethods.WTSQuerySessionInformation(IntPtr.Zero, session, what, out var buffer, out _))
        {
            return null;
        }

        try
        {
            return Clean(Marshal.PtrToStringUni(buffer));
        }
        finally
        {
            NativeMethods.WTSFreeMemory(buffer);
        }
    }

    private static class NativeMethods
    {
        public const int SmRemoteSession = 0x1000;
        public const int WtsUserName = 5;
        public const int WtsDomainName = 7;
        public const int WtsClientName = 10;
        public const int WtsActive = 0;

        [StructLayout(LayoutKind.Sequential)]
        public struct SessionInfo
        {
            public int SessionId;
            public IntPtr WinStationName;
            public int State;
        }

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int index);

        [DllImport("kernel32.dll")]
        public static extern uint WTSGetActiveConsoleSessionId();

        [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

        [DllImport("wtsapi32.dll", EntryPoint = "WTSEnumerateSessionsW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);

        [DllImport("wtsapi32.dll")]
        public static extern void WTSFreeMemory(IntPtr memory);
    }
}
