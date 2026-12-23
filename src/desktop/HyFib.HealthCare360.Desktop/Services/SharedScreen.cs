using Microsoft.Win32;

namespace HyFib.HealthCare360.Desktop.Services;

/// <summary>
/// Staff take turns at a hospital's computers, sometimes under one Windows account, so whoever opens HC360 Desktop or
/// takes up its Windows session need not be the person last signed in to HC360. HC360 then asks who is there: it comes
/// back with its lock screen, which that person unlocks and anyone else signs out of ("Not Asha? Sign out"). A kiosk or
/// TV board has nobody to unlock it and is left as it is.
/// </summary>
internal static class SharedScreen
{
    /// <summary>The event the staff app locks its screen on (apps/staff/src/shell/lockSync.ts).</summary>
    public const string LeftEvent = "session.left";

    /// <summary>
    /// Forgets the last use the staff app kept (<c>KEPT_USE</c> in packages/core/src/auth/session.ts) before its first
    /// page restores the session, so the page reports no use of its own and the server gives the session back locked. A
    /// reload of the window still comes back as it was.
    /// </summary>
    public const string ForgetLastUse =
        "try { if (window.top === window) localStorage.removeItem('hc360:last-use'); } catch { }";

    /// <summary>
    /// Whether the person left the Windows session: it was locked, or its terminal was switched off or taken away
    /// (disconnected), after which anyone who knows the Windows account's password can take it up.
    /// </summary>
    public static bool IsLeft(SessionSwitchReason reason) =>
        reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect;
}
