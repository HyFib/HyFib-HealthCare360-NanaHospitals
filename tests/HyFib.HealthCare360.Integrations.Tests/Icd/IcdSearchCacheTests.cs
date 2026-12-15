using HyFib.HealthCare360.Integrations.Icd;
using HyFib.HealthCare360.Platform.Integrations;

namespace HyFib.HealthCare360.Integrations.Tests.Icd;

/// <summary>The online ICD answers are kept, but never more than the limit, however many searches the coders type.</summary>
public sealed class IcdSearchCacheTests
{
    private static readonly IReadOnlyList<IcdSearchResult> Cholera = [new("1A00", "Cholera", "2024-01")];

    [Fact]
    public void Gives_back_what_it_keeps()
    {
        using var cache = new IcdSearchCache();

        cache.Set("icd:11:2024-01:en:20:CHOLERA", Cholera, TimeSpan.FromHours(1));

        cache.TryGet("icd:11:2024-01:en:20:CHOLERA", out var kept).ShouldBeTrue();
        kept.ShouldBe(Cholera);
        cache.TryGet("icd:11:2024-01:en:20:TYPHOID", out _).ShouldBeFalse();
    }

    [Fact]
    public void Never_holds_more_than_its_limit()
    {
        using var cache = new IcdSearchCache(maxSearches: 10);

        for (var i = 0; i < 50; i++)
        {
            cache.Set($"icd:11:2024-01:en:20:SEARCH{i}", Cholera, TimeSpan.FromHours(24));
        }

        cache.Count.ShouldBeInRange(1, 10);
    }
}
