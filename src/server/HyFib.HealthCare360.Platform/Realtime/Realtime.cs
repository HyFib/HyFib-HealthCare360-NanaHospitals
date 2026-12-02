using System.Security.Claims;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Platform.Realtime;

/// <summary>Topic naming for SignalR groups. Payloads carry ids/status only; clients refetch details with their own authorisation.</summary>
public static class Topics
{
    public static string User(Guid id) => $"user:{id}";
    public static string Facility(Guid id) => $"facility:{id}";
    public static string Queue(Guid departmentId) => $"queue:{departmentId}";
    public static string Beds(Guid facilityId) => $"beds:{facilityId}";
    public static string Patient(Guid id) => $"patient:{id}";
    public static string Ward(Guid id) => $"ward:{id}";
    public static string Lab(Guid facilityId) => $"lab:{facilityId}";
    public static string Pharmacy(Guid facilityId) => $"pharmacy:{facilityId}";
    public static string Telehealth(Guid sessionId) => $"tele:{sessionId}";
}

public sealed record RealtimeEnvelope(string Topic, string Name, object? Payload, DateTimeOffset At);

public interface IRealtimePublisher
{
    Task PublishAsync(string topic, string eventName, object? payload = null, CancellationToken cancellationToken = default);

    Task ToUserAsync(Guid userId, string eventName, object? payload = null, CancellationToken cancellationToken = default);

    Task ToFacilityAsync(Guid facilityId, string eventName, object? payload = null, CancellationToken cancellationToken = default);
}

/// <remarks>
/// A real-time event tells screens to refetch; the change it reports is saved already. One that cannot be sent (with
/// several servers, the Redis backplane is unreachable for a moment, SCAL-02) is logged and dropped, never failing the
/// request that made the change (REL-03). A screen that stayed connected meanwhile does not reconnect, so once the
/// backplane is back every server tells its screens to refetch (<c>resync</c>, the server's <c>RealtimeResync</c>), as
/// screens do when they reconnect.
/// </remarks>
internal sealed class SignalRRealtimePublisher(IHubContext<EventsHub> hub, TimeProvider time, ILogger<SignalRRealtimePublisher> logger) : IRealtimePublisher
{
    public async Task PublishAsync(string topic, string eventName, object? payload = null, CancellationToken cancellationToken = default)
    {
        try
        {
            await hub.Clients.Group(topic).SendAsync("event", new RealtimeEnvelope(topic, eventName, payload, time.GetUtcNow()), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The kind of topic only: its id may be a patient's.
            logger.LogWarning(ex, "Real-time event {Event} for a {TopicKind} topic could not be sent", eventName, topic.Split(':')[0]);
        }
    }

    public Task ToUserAsync(Guid userId, string eventName, object? payload = null, CancellationToken cancellationToken = default) =>
        PublishAsync(Topics.User(userId), eventName, payload, cancellationToken);

    public Task ToFacilityAsync(Guid facilityId, string eventName, object? payload = null, CancellationToken cancellationToken = default) =>
        PublishAsync(Topics.Facility(facilityId), eventName, payload, cancellationToken);
}

/// <summary>
/// Joining a SignalR group so that a join that failed can be made again (SCAL-02). With several servers, the first of a
/// server's connections to join a group subscribes that server to the group's channel in Redis, and while Redis is away
/// that fails. SignalR has counted the connection in the group by then, on this server, and takes every later join as
/// done: the screen would get none of the group's events for as long as it stayed connected, though it looked live, and
/// subscribing again once Redis was back, as the apps do when told to catch up (<c>resync</c>), changed nothing.
/// </summary>
public static class RealtimeGroups
{
    /// <summary>
    /// Adds <paramref name="connectionId"/> to <paramref name="groupName"/>, and when that fails, takes it out again before
    /// passing the failure on, so that joining again joins. Taking it out needs no Redis: the group's channel was never
    /// subscribed to. A join that timed out waiting for another server to acknowledge it is left as it is.
    /// </summary>
    public static async Task JoinAsync(this IGroupManager groups, string connectionId, string groupName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(groups);
        try
        {
            await groups.AddToGroupAsync(connectionId, groupName, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            try
            {
                await groups.RemoveFromGroupAsync(connectionId, groupName, CancellationToken.None);
            }
            catch (Exception undo) when (undo is not OutOfMemoryException)
            {
                // Only a connection on another server, reached through Redis, is not taken out: the join did not reach it.
            }

            throw;
        }
    }
}

/// <summary>
/// Single real-time hub (<c>/hubs/events</c>). Every connection joins its user's group, and a staff session with full
/// access also its facility's (<see cref="RealtimeTopicAuthorizer.FacilityToJoin"/>). Screens subscribe to extra topics
/// (queue, bed board, ward…), each checked by <see cref="RealtimeTopicAuthorizer"/>.
/// SignalR reconnects automatically after WiFi drops and clients subscribe again and refetch on reconnect, and when the
/// server sends <c>resync</c>: with several servers, events were lost while the Redis backplane was away, though the
/// connection stayed, and a topic subscribed to meanwhile was not joined (<see cref="RealtimeGroups"/>).
/// A connection lasts only while its session is open and unlocked (<see cref="RealtimeSessionWatch"/>).
/// </summary>
[Authorize]
public sealed class EventsHub(
    RealtimeTopicAuthorizer topics,
    ISessionValidator sessions,
    IServiceProvider services,
    TimeProvider time,
    ILogger<EventsHub> logger) : Hub
{
    /// <summary>How soon an open connection closes once its session has ended or been locked.</summary>
    internal static readonly TimeSpan SessionCheckInterval = TimeSpan.FromSeconds(15);

    /// <summary>The refusal of a subscription from a connection whose session has ended or is locked.</summary>
    internal const string SessionOverMessage = "Your session has ended or its screen is locked: sign in or unlock to get updates again.";

    public override async Task OnConnectedAsync()
    {
        var user = Context.User;
        if (Guid.TryParse(user?.FindFirst(HcClaims.UserId)?.Value, out var userId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, Topics.User(userId));
        }

        if (RealtimeTopicAuthorizer.FacilityToJoin(user) is { } facilityId)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, Topics.Facility(facilityId));
        }

        // Watched for as long as it stays open: the hub itself is gone once this call returns.
        _ = RealtimeSessionWatch.WatchAsync(Context, sessions, SessionCheckInterval, time, logger);
        await base.OnConnectedAsync();
    }

    /// <summary>
    /// Follows <paramref name="topic"/>, if the caller may. A subscription that fails (with several servers, Redis is away)
    /// is undone, so the apps' subscribing again once told to catch up (<c>resync</c>) follows the topic from then on. A
    /// connection whose session has ended or is locked since it opened follows nothing more, and is closed.
    /// </summary>
    public async Task Subscribe(string topic)
    {
        if (!await RealtimeSessionWatch.IsActiveAsync(Context, sessions, Context.ConnectionAborted))
        {
            Context.Abort();
            throw new HubException(SessionOverMessage);
        }

        var allowed = await topics.AuthorizeAsync(await SubscriberAsync(Context.User, Context.ConnectionAborted), topic, Context.ConnectionAborted)
            ?? throw new HubException("Subscription not allowed.");
        await Groups.JoinAsync(Context.ConnectionId, allowed);
    }

    public Task Unsubscribe(string topic) => Groups.RemoveFromGroupAsync(Context.ConnectionId, topic);

    /// <summary>
    /// The caller as the topic check sees them. A portal account's patient is the account's as it stands now, not the one
    /// its token names: the patient it has while that record is still one it is shown on its own number
    /// (<see cref="PortalAccountPatient.StillShownAsync"/>), else the one its number finds (<see cref="IPortalAccountResolver"/>,
    /// as signing in does). A patient whose record has moved to another number since the token was issued is no longer the
    /// account's to follow, and an older record on a shared number verified since does not take its place (review ID-6).
    /// </summary>
    private async Task<ClaimsPrincipal?> SubscriberAsync(ClaimsPrincipal? user, CancellationToken ct)
    {
        if (user?.Identity is not ClaimsIdentity identity
            || !string.Equals(user.FindFirst(HcClaims.UserType)?.Value, HcClaims.PatientType, StringComparison.Ordinal)
            || !Guid.TryParse(user.FindFirst(HcClaims.UserId)?.Value, out var userId))
        {
            return user;
        }

        var db = services.GetRequiredService<HospitalDbContext>();
        var account = await db.Set<User>().AsNoTracking()
            .Where(u => u.Id == userId && u.IsActive)
            .Select(u => new { u.Phone, u.PatientId })
            .FirstOrDefaultAsync(ct);
        Guid? patientId = null;
        if (account is { Phone: { Length: > 0 } phone })
        {
            patientId = account.PatientId is { } kept && await PortalAccountPatient.StillShownAsync(db, phone, kept, ct)
                ? kept
                : (await services.GetRequiredService<IPortalAccountResolver>().ResolveAsync(phone, ct))?.PatientId;
        }

        List<Claim> claims = [.. user.Claims.Where(c => c.Type != HcClaims.Patient)];
        if (patientId is { } current)
        {
            claims.Add(new Claim(HcClaims.Patient, current.ToString()));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, identity.AuthenticationType, identity.NameClaimType, identity.RoleClaimType));
    }
}
