using System.Security.Cryptography;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Platform.Realtime;

/// <summary>
/// Keeps an events-hub connection to the session it opened with. The session was checked when the connection opened
/// (<c>OnTokenValidated</c>), but a WebSocket is not asked for its token again: a session signed out, ended by an
/// administrator or by the server, or locked, kept its open connections until their token expired (up to 10 minutes),
/// getting its user's and facility's events and subscribing to more. Now a connection subscribes only while its session
/// is open and unlocked (<see cref="IsActiveAsync"/>), and closes within <see cref="EventsHub.SessionCheckInterval"/> of
/// the session ending or being locked (<see cref="WatchAsync"/>). The app connects again once it may, with a fresh token.
/// </summary>
internal static class RealtimeSessionWatch
{
    /// <summary>The session behind the connection's token (<see cref="HcClaims.Session"/>), if it names one.</summary>
    public static Guid? SessionOf(HubCallerContext connection) =>
        Guid.TryParse(connection.User?.FindFirst(HcClaims.Session)?.Value, out var sessionId) ? sessionId : null;

    /// <summary>
    /// Whether the connection's session is open and unlocked now. The answer is cached on the server and forgotten on every
    /// server the moment the session changes (<see cref="ISessionValidator"/>), so asking is cheap.
    /// </summary>
    public static async Task<bool> IsActiveAsync(HubCallerContext connection, ISessionValidator sessions, CancellationToken cancellationToken) =>
        SessionOf(connection) is { } sessionId && await sessions.GetStateAsync(sessionId, cancellationToken) == SessionState.Active;

    /// <summary>
    /// Looks at the connection's session every <paramref name="interval"/> until the connection closes, and closes it
    /// (<see cref="HubCallerContext.Abort"/>) once the session is no longer open and unlocked. The first look comes at a
    /// moment of the connection's own within the first interval (<see cref="FirstLookIn"/>), so the connections that open
    /// together (every screen reconnecting after a restart) do not all look at once, every interval after. A look that
    /// fails (the database is away for a moment) leaves the connection as it is until the next: its token still expires.
    /// </summary>
    public static async Task WatchAsync(
        HubCallerContext connection, ISessionValidator sessions, TimeSpan interval, TimeProvider time, ILogger logger)
    {
        var closed = connection.ConnectionAborted;
        try
        {
            await Task.Delay(FirstLookIn(interval), time, closed);
            using var timer = new PeriodicTimer(interval, time);
            do
            {
                bool active;
                try
                {
                    active = await IsActiveAsync(connection, sessions, closed);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not look at the session of a real-time connection; it stays open until the next look");
                    continue;
                }

                if (!active)
                {
                    connection.Abort();
                    return;
                }
            }
            while (await timer.WaitForNextTickAsync(closed));
        }
        catch (OperationCanceledException) when (closed.IsCancellationRequested)
        {
            // The connection closed: nothing more to watch.
        }
    }

    /// <summary>When a connection first looks at its session: a moment drawn at random within the first <paramref name="interval"/>.</summary>
    internal static TimeSpan FirstLookIn(TimeSpan interval) =>
        TimeSpan.FromMilliseconds(RandomNumberGenerator.GetInt32(Math.Max(1, (int)Math.Min(int.MaxValue, interval.TotalMilliseconds))));
}
