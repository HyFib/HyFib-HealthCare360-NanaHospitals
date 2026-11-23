using HyFib.HealthCare360.Modules.VirtualCare.Services;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace HyFib.HealthCare360.Modules.VirtualCare.Tests;

/// <summary>
/// Failed guest joins of a video consultation (a link that does not work) are counted per consultation link and per
/// client address in the store every server shares, not per connection: opening a new connection for each try buys no
/// new tries. A link or address at its limit refuses every guest join, the right token included, for a while.
/// </summary>
public sealed class GuestJoinLimiterTests
{
    private const string Address = "203.0.113.25";
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 5, 0, 0, TimeSpan.Zero);

    private readonly Clock _clock = new(Now);
    private readonly FakeClusterStore _store;
    private readonly ListLogger _log = new();
    private readonly GuestJoinLimiter _limiter;

    public GuestJoinLimiterTests()
    {
        _store = new FakeClusterStore(_clock);
        var protector = Substitute.For<IFieldProtector>();
        protector.DeriveKey(Arg.Any<string>()).Returns(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        _limiter = new GuestJoinLimiter(_store, protector, _log);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Five_failed_joins_lock_the_link_however_many_connections_they_came_from()
    {
        var link = Link();

        // Each try came on a connection of its own; the count is the link's.
        for (var i = 0; i < GuestJoinLimiter.MaxFailuresPerLink - 1; i++)
        {
            await _limiter.RecordFailureAsync(link.Session, link.Hash, Address, Ct);
        }

        (await _limiter.IsLockedAsync(link.Session, link.Hash, null, Ct)).ShouldBeFalse();
        await _limiter.RecordFailureAsync(link.Session, link.Hash, Address, Ct);
        (await _limiter.IsLockedAsync(link.Session, link.Hash, null, Ct)).ShouldBeTrue("the link refuses joins from any address, the right token included");
        (await _limiter.IsLockedAsync(link.Session, link.Hash, "198.51.100.7", Ct)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_locked_link_opens_again_after_fifteen_minutes_without_a_failure()
    {
        var link = Link();
        await FailAsync(link, GuestJoinLimiter.MaxFailuresPerLink);

        _clock.Now = Now + GuestJoinLimiter.Lockout - TimeSpan.FromSeconds(1);
        (await _limiter.IsLockedAsync(link.Session, link.Hash, Address, Ct)).ShouldBeTrue();

        _clock.Now = Now + GuestJoinLimiter.Lockout;
        (await _limiter.IsLockedAsync(link.Session, link.Hash, Address, Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_new_link_for_the_consultation_starts_its_own_count()
    {
        var link = Link();
        await FailAsync(link, GuestJoinLimiter.MaxFailuresPerLink);

        // The front desk sends a new link (the old one stops working).
        var resent = link with { Hash = Hash() };

        (await _limiter.IsLockedAsync(link.Session, link.Hash, null, Ct)).ShouldBeTrue();
        (await _limiter.IsLockedAsync(resent.Session, resent.Hash, null, Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task Failures_on_one_consultations_link_leave_other_consultations_alone()
    {
        await FailAsync(Link(), GuestJoinLimiter.MaxFailuresPerLink);
        var other = Link();

        (await _limiter.IsLockedAsync(other.Session, other.Hash, null, Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task An_address_with_many_failures_is_refused_on_every_link()
    {
        // One failure on each of many consultations: no link reaches its limit, the address does.
        for (var i = 0; i < GuestJoinLimiter.MaxFailuresPerAddress; i++)
        {
            var tried = Link();
            await _limiter.RecordFailureAsync(tried.Session, tried.Hash, Address, Ct);
        }

        var next = Link();
        (await _limiter.IsLockedAsync(next.Session, next.Hash, Address, Ct)).ShouldBeTrue();
        (await _limiter.IsLockedAsync(next.Session, next.Hash, "198.51.100.7", Ct)).ShouldBeFalse("another address is not refused");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unknown")]
    public async Task Without_an_address_only_the_link_is_counted(string? address)
    {
        await FailAsync(Link(), 1, address);

        _store.Keys.ShouldHaveSingleItem().ShouldStartWith("tele:join:link:");
    }

    [Fact]
    public async Task A_consultation_that_does_not_exist_has_no_link_to_count_only_the_address()
    {
        await _limiter.RecordFailureAsync(null, null, Address, Ct);

        _store.Keys.ShouldHaveSingleItem().ShouldStartWith("tele:join:ip:");
    }

    [Fact]
    public async Task The_store_keeps_neither_the_address_nor_the_links_hash()
    {
        var link = Link();

        await FailAsync(link, 1);

        _store.Keys.Count.ShouldBe(2);
        _store.Keys.ShouldAllBe(key => !key.Contains(Address) && !key.Contains(link.Hash, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Reaching_a_limit_is_logged_once_with_the_consultation_only()
    {
        var link = Link();

        await FailAsync(link, GuestJoinLimiter.MaxFailuresPerLink + 2);

        var warning = _log.Warnings.ShouldHaveSingleItem();
        warning.ShouldContain(link.Session.ToString());
        warning.ShouldNotContain(Address);
        warning.ShouldNotContain(link.Hash, Case.Insensitive);
    }

    [Fact]
    public async Task An_address_reaching_its_limit_is_logged_without_the_address()
    {
        for (var i = 0; i < GuestJoinLimiter.MaxFailuresPerAddress; i++)
        {
            var tried = Link();
            await _limiter.RecordFailureAsync(tried.Session, tried.Hash, Address, Ct);
        }

        _log.Warnings.ShouldHaveSingleItem().ShouldNotContain(Address);
    }

    private async Task FailAsync((Guid Session, string Hash) link, int times, string? address = Address)
    {
        for (var i = 0; i < times; i++)
        {
            await _limiter.RecordFailureAsync(link.Session, link.Hash, address, Ct);
        }
    }

    private static (Guid Session, string Hash) Link() => (Guid.CreateVersion7(), Hash());

    private static string Hash() => SecretTokens.Hash(SecretTokens.NewOpaqueToken());

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>The cluster store's contract in memory: counts that last until a quiet spell passes.</summary>
    private sealed class FakeClusterStore(Clock clock) : IClusterStore
    {
        private readonly Dictionary<string, (long Count, DateTimeOffset ExpiresAt)> _entries = new(StringComparer.Ordinal);

        public IReadOnlyCollection<string> Keys => _entries.Keys;

        public Task<bool> TryAddAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ClusterCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ClusterCount> IncrementUntilQuietAsync(string key, TimeSpan quiet, CancellationToken cancellationToken = default)
        {
            var count = (Current(key)?.Count ?? 0) + 1;
            _entries[key] = (count, clock.Now + quiet);
            return Task.FromResult(new ClusterCount(count, clock.Now + quiet));
        }

        public Task<long> GetCountAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult(Current(key)?.Count ?? 0);

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            _entries.Remove(key);
            return Task.CompletedTask;
        }

        private (long Count, DateTimeOffset ExpiresAt)? Current(string key) =>
            _entries.TryGetValue(key, out var entry) && entry.ExpiresAt > clock.Now ? entry : null;
    }

    private sealed class ListLogger : ILogger<GuestJoinLimiter>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
