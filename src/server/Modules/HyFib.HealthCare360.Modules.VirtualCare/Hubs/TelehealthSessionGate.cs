using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;

namespace HyFib.HealthCare360.Modules.VirtualCare.Hubs;

/// <summary>
/// Checks the sign-in session behind a staff or portal connection to <see cref="TelehealthHub"/> on every call, as each
/// request to the API is checked (<see cref="ISessionValidator"/>). A token is checked when the connection opens, and a
/// WebSocket stays open after the session behind it ends or locks; this hub is not closed when the token expires, which
/// would cut a consultation every few minutes. So:
/// <list type="bullet">
/// <item>a session that ended (signed out, revoked, expired) may call nothing but <see cref="TelehealthHub.Leave"/>;</item>
/// <item>a locked screen may take no new action (join, admit, decline, chat, read the call again), but the call it is in
/// keeps running: the media goes between the browsers, and the signalling that keeps it up (offers, answers, ICE
/// candidates, audio-only, quality) still passes, so a doctor's screen locking mid-consultation does not cut the patient
/// off. Leaving is allowed.</item>
/// </list>
/// A guest has no session (a join link instead), and is not checked here.
/// </summary>
internal sealed class TelehealthSessionGate(ISessionValidator sessions) : IHubFilter
{
    public const string Ended = "Your session has ended. Sign in again.";
    public const string Locked = "Your screen is locked. Unlock it to go on.";

    /// <summary>What a locked screen may still call: what keeps the call it is in running, and leaving it.</summary>
    internal static readonly IReadOnlySet<string> WhileLocked = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(TelehealthHub.SendOffer),
        nameof(TelehealthHub.SendAnswer),
        nameof(TelehealthHub.SendIceCandidate),
        nameof(TelehealthHub.ChangeMediaMode),
        nameof(TelehealthHub.ReportQuality),
        nameof(TelehealthHub.Leave),
    };

    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        ArgumentNullException.ThrowIfNull(invocationContext);
        ArgumentNullException.ThrowIfNull(next);
        var refusal = await RefusalAsync(invocationContext.Context.User, invocationContext.HubMethodName, invocationContext.Context.ConnectionAborted);
        if (refusal is not null)
        {
            throw new HubException(refusal);
        }

        return await next(invocationContext);
    }

    /// <summary>Why the call is refused, or null when it may go ahead.</summary>
    internal async ValueTask<string?> RefusalAsync(ClaimsPrincipal? user, string method, CancellationToken ct)
    {
        if (method == nameof(TelehealthHub.Leave) || user?.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        if (!Guid.TryParse(user.FindFirst(HcClaims.Session)?.Value, out var sessionId))
        {
            return Ended;
        }

        return (await sessions.GetStateAsync(sessionId, ct)) switch
        {
            SessionState.Active => null,
            SessionState.Locked => WhileLocked.Contains(method) ? null : Locked,
            _ => Ended,
        };
    }
}
