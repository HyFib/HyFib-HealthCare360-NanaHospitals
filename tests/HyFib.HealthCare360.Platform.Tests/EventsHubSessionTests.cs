using System.Security.Claims;
using HyFib.HealthCare360.Platform.Realtime;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// An events-hub connection lasts only while its session is open and unlocked (review ID-5): a WebSocket is not asked for
/// its token again, so a session signed out, ended or locked kept its connection, its events and new subscriptions until
/// the token expired.
/// </summary>
public sealed class EventsHubSessionTests
{
    private static readonly Guid UserId = Guid.Parse("0f3e2d1c-0000-4000-8000-000000000001");
    private static readonly Guid SessionId = Guid.Parse("0f3e2d1c-0000-4000-8000-0000000000c1");
    private static readonly Guid FacilityId = Guid.Parse("0f3e2d1c-0000-4000-8000-00000000000a");

    private readonly ISessionValidator _sessions = Substitute.For<ISessionValidator>();
    private readonly IPermissionService _permissions = Substitute.For<IPermissionService>();
    private readonly IGroupManager _groups = Substitute.For<IGroupManager>();
    private readonly Connection _connection = new(Staff());

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_connection_closes_once_its_session_is_signed_out()
    {
        _sessions.GetStateAsync(SessionId, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(SessionState.Active), ValueTask.FromResult(SessionState.Ended));

        await Hub().OnConnectedAsync();

        await ClosedAsync();
    }

    [Fact]
    public async Task A_connection_closes_once_its_screen_is_locked()
    {
        _sessions.GetStateAsync(SessionId, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(SessionState.Locked));

        await Hub().OnConnectedAsync();

        await ClosedAsync();
    }

    [Fact]
    public async Task A_connection_stays_open_while_its_session_does_and_is_left_alone_once_closed()
    {
        _sessions.GetStateAsync(SessionId, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(SessionState.Active));

        await Hub().OnConnectedAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(300), Ct);

        _connection.Aborted.ShouldBeFalse();
        await _sessions.Received().GetStateAsync(SessionId, Arg.Any<CancellationToken>());

        // The app closes the connection: nothing looks at the session any more.
        await _connection.CloseAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(100), Ct);
        _sessions.ClearReceivedCalls();
        await Task.Delay(TimeSpan.FromMilliseconds(300), Ct);
        await _sessions.DidNotReceive().GetStateAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_look_that_fails_leaves_the_connection_open_until_the_next()
    {
        _sessions.GetStateAsync(SessionId, Arg.Any<CancellationToken>())
            .Returns(_ => throw new InvalidOperationException("The database is away."), _ => ValueTask.FromResult(SessionState.Ended));

        await Hub().OnConnectedAsync();

        await ClosedAsync();
    }

    [Fact]
    public void Connections_look_first_at_moments_of_their_own_within_the_first_interval()
    {
        // Every screen reconnects at once after a restart: their looks at the session would otherwise come all together.
        var firstLooks = Enumerable.Range(0, 50).Select(_ => RealtimeSessionWatch.FirstLookIn(EventsHub.SessionCheckInterval)).ToList();

        firstLooks.ShouldAllBe(at => at >= TimeSpan.Zero && at < EventsHub.SessionCheckInterval);
        firstLooks.Distinct().Count().ShouldBeGreaterThan(1);
    }

    [Fact]
    public async Task A_session_that_has_ended_follows_nothing_more_and_its_connection_closes()
    {
        Grant("lab.orders.read");
        _sessions.GetStateAsync(SessionId, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(SessionState.Ended));

        var refused = await Should.ThrowAsync<HubException>(() => Hub().Subscribe($"lab:{FacilityId}"));

        refused.Message.ShouldBe(EventsHub.SessionOverMessage);
        _connection.Aborted.ShouldBeTrue();
        await _groups.DidNotReceive().AddToGroupAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_locked_session_follows_nothing_more()
    {
        Grant("lab.orders.read");
        _sessions.GetStateAsync(SessionId, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(SessionState.Locked));

        await Should.ThrowAsync<HubException>(() => Hub().Subscribe($"lab:{FacilityId}"));

        _connection.Aborted.ShouldBeTrue();
        await _groups.DidNotReceive().AddToGroupAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_open_session_still_follows_what_it_may()
    {
        Grant("lab.orders.read");
        _sessions.GetStateAsync(SessionId, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(SessionState.Active));

        await Hub().Subscribe($"lab:{FacilityId}");

        _connection.Aborted.ShouldBeFalse();
        await _groups.Received(1).AddToGroupAsync(_connection.ConnectionId, $"lab:{FacilityId}", Arg.Any<CancellationToken>());
    }

    private EventsHub Hub() => new(
        new RealtimeTopicAuthorizer([new RealtimeTopicPolicy("lab", RealtimeTopicScope.Facility, ["lab.orders.read"])], _permissions, Substitute.For<IServiceProvider>()),
        _sessions,
        Substitute.For<IServiceProvider>(),
        new FastTime(),
        NullLogger<EventsHub>.Instance)
    {
        Context = _connection,
        Groups = _groups,
    };

    private void Grant(params string[] permissions) =>
        _permissions.HasPermissionAsync(UserId, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => ValueTask.FromResult(permissions.Contains(call.ArgAt<string>(1))));

    private async Task ClosedAsync()
    {
        var waited = TimeSpan.Zero;
        while (!_connection.Aborted && waited < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), Ct);
            waited += TimeSpan.FromMilliseconds(20);
        }

        _connection.Aborted.ShouldBeTrue("The connection should have been closed.");
    }

    private static ClaimsPrincipal Staff() => new(new ClaimsIdentity(
        [
            new Claim(HcClaims.UserId, UserId.ToString()),
            new Claim(HcClaims.UserType, HcClaims.StaffType),
            new Claim(HcClaims.Session, SessionId.ToString()),
            new Claim(HcClaims.Facility, FacilityId.ToString()),
        ],
        "test"));

    /// <summary>A connection as SignalR hands it to the hub: open until the app closes it, or the hub aborts it.</summary>
    private sealed class Connection(ClaimsPrincipal user) : HubCallerContext
    {
        private readonly CancellationTokenSource _closed = new();

        public bool Aborted { get; private set; }

        public override string ConnectionId { get; } = Guid.NewGuid().ToString("N");

        public override string? UserIdentifier => null;

        public override ClaimsPrincipal? User => user;

        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();

        public override IFeatureCollection Features { get; } = new FeatureCollection();

        public override CancellationToken ConnectionAborted => _closed.Token;

        public override void Abort()
        {
            Aborted = true;
            _closed.Cancel();
        }

        public Task CloseAsync() => _closed.CancelAsync();
    }

    /// <summary>The real clock, with its timers a thousand times faster: the hub's 15 seconds between looks take 15 ms.</summary>
    private sealed class FastTime : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            TimeProvider.System.CreateTimer(callback, state, Faster(dueTime), Faster(period));

        private static TimeSpan Faster(TimeSpan span) =>
            span == Timeout.InfiniteTimeSpan || span <= TimeSpan.Zero ? span : TimeSpan.FromTicks(Math.Max(1, span.Ticks / 1000));
    }
}
