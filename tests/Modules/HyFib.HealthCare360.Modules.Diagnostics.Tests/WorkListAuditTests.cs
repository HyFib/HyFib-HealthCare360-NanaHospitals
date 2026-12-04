using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace HyFib.HealthCare360.Modules.Diagnostics.Tests;

/// <summary>
/// The work lists' access entries (review of the masked work lists, item 3): the screens fetch their lists again every
/// minute and on every live event, so one user's same view of a list is recorded once in a while
/// (<see cref="WorkListPrivacy.RepeatWindow"/>). A view is the same when the user, the list, the search, the filters, the
/// page and the patients shown are; any of them changed is another view, recorded again. A view is remembered only once
/// its entry is written, so no view goes unrecorded because an earlier one failed or was cancelled.
/// </summary>
public sealed class WorkListAuditTests
{
    private static readonly Guid User = Guid.CreateVersion7();
    private static readonly Guid Ravi = Guid.CreateVersion7();
    private static readonly Guid Meera = Guid.CreateVersion7();
    private static readonly Guid[] Shown = [Ravi, Meera];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Key(
        Guid? user = null, string action = "lab.worklist.searched", string? term = "1000012342", object? filters = null, int? page = 1, Guid[]? patients = null) =>
        WorkListPrivacy.RepeatKey(user ?? User, action, term, filters ?? new { section = (string?)null, status = (string?)null }, page, patients ?? [Ravi, Meera]);

    [Fact]
    public void The_same_view_has_the_same_key_whatever_order_the_patients_came_in()
    {
        Key().ShouldBe(Key());
        Key(patients: [Meera, Ravi]).ShouldBe(Key(patients: [Ravi, Meera]));
        Key(patients: [Ravi, Meera, Ravi]).ShouldBe(Key(patients: [Ravi, Meera]));
    }

    [Fact]
    public void Another_user_list_search_filter_page_or_patient_is_another_view()
    {
        string[] keys =
        [
            Key(),
            Key(user: Guid.CreateVersion7()),
            Key(action: "lab.orders.searched"),
            Key(term: "1000012359"),
            Key(term: null),
            Key(filters: new { section = "Biochemistry", status = (string?)null }),
            Key(page: 2),
            Key(patients: [Ravi]),
        ];

        keys.Distinct(StringComparer.Ordinal).Count().ShouldBe(keys.Length);
    }

    [Fact]
    public void The_key_keeps_nothing_of_the_search_or_the_patients_and_fits_the_store()
    {
        var key = Key(term: "Ravi Kumar Sharma");

        key.ShouldStartWith("worklist-audit:");
        key.ShouldNotContain("Ravi");
        key.ShouldNotContain(Ravi.ToString());
        key.Length.ShouldBeLessThanOrEqualTo(200, "the cluster store's longest key");
        WorkListPrivacy.RepeatWindow.ShouldBe(TimeSpan.FromMinutes(15));
    }

    [Fact]
    public async Task The_same_view_is_recorded_once_in_the_window_and_again_on_another_page_or_after_the_window()
    {
        var clock = new Clock();
        var trail = new Trail();
        var privacy = Privacy(new Store(clock), trail, clock);

        await ListAsync(privacy);
        await ListAsync(privacy);
        trail.Written.Count.ShouldBe(1, "a refresh of the same view records nothing new");

        await ListAsync(privacy, page: 2);
        trail.Written.Count.ShouldBe(2, "another page is another view");

        clock.Now += WorkListPrivacy.RepeatWindow;
        await ListAsync(privacy);
        trail.Written.Count.ShouldBe(3, "the window is over");
    }

    /// <summary>
    /// A screen's refetch cancels the request still running. One cancelled, or failed, before its entry was written must not
    /// count as recorded: the next view, which the user does see, is recorded, and only then are refreshes skipped.
    /// </summary>
    [Fact]
    public async Task A_view_whose_entry_was_not_written_leaves_the_next_one_to_be_recorded()
    {
        var clock = new Clock();
        var trail = new Trail { FailNext = new OperationCanceledException() };
        var privacy = Privacy(new Store(clock), trail, clock);

        await Should.ThrowAsync<OperationCanceledException>(() => ListAsync(privacy));
        trail.Written.ShouldBeEmpty();

        await ListAsync(privacy);
        await ListAsync(privacy);
        trail.Written.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_view_one_server_recorded_is_not_recorded_by_another_and_one_the_store_cannot_answer_for_is()
    {
        var clock = new Clock();
        var store = new Store(clock);
        var trail = new Trail();
        var first = Privacy(store, trail, clock);
        var second = Privacy(store, trail, clock);

        await ListAsync(first);
        await ListAsync(second);
        trail.Written.Count.ShouldBe(1, "the other server learns of the view from the store");

        store.Fails = true;
        await ListAsync(second, page: 3);
        trail.Written.Count.ShouldBe(2, "a duplicate in the trail is better than a view missing from it");
        await ListAsync(second, page: 3);
        trail.Written.Count.ShouldBe(2, "the server that wrote the entry remembers it itself");
    }

    private static WorkListPrivacy Privacy(Store store, Trail trail, Clock clock)
    {
        var user = Substitute.For<ICurrentUser>();
        user.UserId.Returns(User);
        return new WorkListPrivacy(null!, trail, store, new MemoryCache(new MemoryCacheOptions()), user, clock, NullLogger<WorkListPrivacy>.Instance);
    }

    private static Task ListAsync(WorkListPrivacy privacy, int page = 1) =>
        privacy.ListedAsync("lab.worklist.searched", "the lab worklist", "1000012342", new { section = (string?)null }, page, 2, Shown, Ct);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>The audit trail: the entries written, and a failure for the next write when one is set.</summary>
    private sealed class Trail : IAuditLogger
    {
        public List<AuditEntry> Written { get; } = [];

        public Exception? FailNext { get; set; }

        public void Add(AuditEntry entry) => throw new NotSupportedException();

        public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default)
        {
            if (FailNext is { } failure)
            {
                FailNext = null;
                return Task.FromException(failure);
            }

            Written.Add(entry);
            return Task.CompletedTask;
        }

        public Task PatientRecordAccessedAsync(Guid patientId, string what, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>The cluster store's counts in their windows, as the database keeps them, shared by the servers; it can fail.</summary>
    private sealed class Store(TimeProvider time) : IClusterStore
    {
        private readonly Dictionary<string, ClusterCount> entries = new(StringComparer.Ordinal);

        public bool Fails { get; set; }

        public Task<ClusterCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken = default)
        {
            Answer();
            var now = time.GetUtcNow();
            var entry = entries.TryGetValue(key, out var held) && held.WindowEndsAt > now
                ? held with { Count = held.Count + 1 }
                : new ClusterCount(1, now + window);
            entries[key] = entry;
            return Task.FromResult(entry);
        }

        public Task<long> GetCountAsync(string key, CancellationToken cancellationToken = default)
        {
            Answer();
            return Task.FromResult(entries.TryGetValue(key, out var held) && held.WindowEndsAt > time.GetUtcNow() ? held.Count : 0);
        }

        public Task<bool> TryAddAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ClusterCount> IncrementUntilQuietAsync(string key, TimeSpan quiet, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        private void Answer()
        {
            if (Fails)
            {
                throw new InvalidOperationException("The database does not answer.");
            }
        }
    }
}
