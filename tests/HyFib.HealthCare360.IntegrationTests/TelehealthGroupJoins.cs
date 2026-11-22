using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using HyFib.HealthCare360.Modules.VirtualCare.Hubs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Holds a connection's join of a group of the telehealth hub until the test lets it go, for a test that needs something
/// to happen at that very moment (<see cref="TelehealthGuestRejoinTests"/>): the doctor removing a guest whose browser is
/// coming back into the call, after the hub saved the guest's seat and before it checked the seat is still in the call.
/// The test holds the next join of one connection to one group, waits until the hub reaches it, does what it needs, and
/// lets the join go on. Every other join goes straight through, and a held one goes on by itself after a while, so a test
/// that fails before letting it go does not leave the hub call waiting.
/// </summary>
public sealed class TelehealthGroupJoins
{
    private static readonly TimeSpan MostAHoldWaits = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<(string ConnectionId, string Group), Hold> _holds = new();

    /// <summary>Puts these holds in front of the telehealth hub's group joins, on a server built with <paramref name="services"/>.</summary>
    internal void AddTo(IServiceCollection services) =>
        services.AddSingleton<HubLifetimeManager<TelehealthHub>>(provider => new HeldTelehealthHubLifetimeManager(
            ActivatorUtilities.CreateInstance<DefaultHubLifetimeManager<TelehealthHub>>(provider), this));

    /// <summary>Holds the next join of <paramref name="connectionId"/> to <paramref name="group"/>.</summary>
    public Hold HoldNext(string connectionId, string group)
    {
        var hold = new Hold();
        _holds[(connectionId, group)] = hold;
        return hold;
    }

    /// <summary>Waits while the join of <paramref name="connectionId"/> to <paramref name="group"/> is held.</summary>
    internal async Task PassAsync(string connectionId, string group)
    {
        if (!_holds.TryRemove((connectionId, group), out var hold))
        {
            return;
        }

        hold.Reach();
        try
        {
            await hold.Released.WaitAsync(MostAHoldWaits);
        }
        catch (TimeoutException)
        {
            // The test did not let it go: the join goes on, as if it had.
        }
    }

    /// <summary>One held join: <see cref="Reached"/> when the hub is at it, and going on once <see cref="Release"/>d.</summary>
    public sealed class Hold
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes when the hub has come to the held join, which waits.</summary>
        public Task Reached => _reached.Task;

        internal Task Released => _released.Task;

        /// <summary>Lets the held join go on.</summary>
        public void Release() => _released.TrySetResult();

        internal void Reach() => _reached.TrySetResult();
    }
}

/// <summary>
/// The telehealth hub's SignalR lifetime manager on the test server: the default one (the server has no Redis there),
/// with <see cref="TelehealthGroupJoins"/> in front of its group joins. Everything else is passed on as it is.
/// </summary>
internal sealed class HeldTelehealthHubLifetimeManager(HubLifetimeManager<TelehealthHub> inner, TelehealthGroupJoins joins)
    : HubLifetimeManager<TelehealthHub>
{
    public override async Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
    {
        await joins.PassAsync(connectionId, groupName);
        await inner.AddToGroupAsync(connectionId, groupName, cancellationToken);
    }

    public override Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
        inner.RemoveFromGroupAsync(connectionId, groupName, cancellationToken);

    public override Task OnConnectedAsync(HubConnectionContext connection) => inner.OnConnectedAsync(connection);

    public override Task OnDisconnectedAsync(HubConnectionContext connection) => inner.OnDisconnectedAsync(connection);

    public override Task SendAllAsync(string methodName, object?[] args, CancellationToken cancellationToken = default) =>
        inner.SendAllAsync(methodName, args, cancellationToken);

    public override Task SendAllExceptAsync(string methodName, object?[] args, IReadOnlyList<string> excludedConnectionIds, CancellationToken cancellationToken = default) =>
        inner.SendAllExceptAsync(methodName, args, excludedConnectionIds, cancellationToken);

    public override Task SendConnectionAsync(string connectionId, string methodName, object?[] args, CancellationToken cancellationToken = default) =>
        inner.SendConnectionAsync(connectionId, methodName, args, cancellationToken);

    public override Task SendConnectionsAsync(IReadOnlyList<string> connectionIds, string methodName, object?[] args, CancellationToken cancellationToken = default) =>
        inner.SendConnectionsAsync(connectionIds, methodName, args, cancellationToken);

    public override Task SendGroupAsync(string groupName, string methodName, object?[] args, CancellationToken cancellationToken = default) =>
        inner.SendGroupAsync(groupName, methodName, args, cancellationToken);

    public override Task SendGroupsAsync(IReadOnlyList<string> groupNames, string methodName, object?[] args, CancellationToken cancellationToken = default) =>
        inner.SendGroupsAsync(groupNames, methodName, args, cancellationToken);

    public override Task SendGroupExceptAsync(string groupName, string methodName, object?[] args, IReadOnlyList<string> excludedConnectionIds, CancellationToken cancellationToken = default) =>
        inner.SendGroupExceptAsync(groupName, methodName, args, excludedConnectionIds, cancellationToken);

    public override Task SendUserAsync(string userId, string methodName, object?[] args, CancellationToken cancellationToken = default) =>
        inner.SendUserAsync(userId, methodName, args, cancellationToken);

    public override Task SendUsersAsync(IReadOnlyList<string> userIds, string methodName, object?[] args, CancellationToken cancellationToken = default) =>
        inner.SendUsersAsync(userIds, methodName, args, cancellationToken);

    public override Task<T> InvokeConnectionAsync<T>(string connectionId, string methodName, object?[] args, CancellationToken cancellationToken) =>
        inner.InvokeConnectionAsync<T>(connectionId, methodName, args, cancellationToken);

    public override Task SetConnectionResultAsync(string connectionId, CompletionMessage result) =>
        inner.SetConnectionResultAsync(connectionId, result);

    public override bool TryGetReturnType(string invocationId, [NotNullWhen(true)] out Type? type) =>
        inner.TryGetReturnType(invocationId, out type);
}
