using Microsoft.Extensions.Caching.Memory;

namespace HyFib.HealthCare360.Integrations.Icd;

/// <summary>
/// Online ICD-API answers, kept for the configured hours but never more than <see cref="MaxSearches"/> of them. Each
/// search a coder types is its own entry and is kept for a day by default (up to 30), so in the shared memory cache
/// they would pile up over the days a busy server runs. Here, once the limit is reached the oldest quarter is dropped
/// and an answer that does not fit is simply fetched again next time.
/// </summary>
internal sealed class IcdSearchCache : IDisposable
{
    /// <summary>At most this many answers, each up to 50 short results: a few megabytes at most.</summary>
    public const int MaxSearches = 1000;

    private readonly MemoryCache _cache;

    public IcdSearchCache()
        : this(MaxSearches)
    {
    }

    internal IcdSearchCache(int maxSearches) =>
        _cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = maxSearches, CompactionPercentage = 0.25 });

    /// <summary>How many answers are held now.</summary>
    public int Count => _cache.Count;

    public bool TryGet(string key, out IReadOnlyList<IcdSearchResult>? results) =>
        _cache.TryGetValue(key, out results) && results is not null;

    public void Set(string key, IReadOnlyList<IcdSearchResult> results, TimeSpan lifetime) =>
        _cache.Set(key, results, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = lifetime, Size = 1 });

    public void Dispose() => _cache.Dispose();
}
