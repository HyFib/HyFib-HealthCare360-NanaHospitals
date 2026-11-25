using HyFib.HealthCare360.Modules.Quality.Services;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Modules.Quality.Tests;

/// <summary>
/// Closing an incident and raising an action for it are taken one at a time, under the incident's advisory lock: taken only
/// inside the transaction that does either, so that it lasts to the commit, with a key of its own, the same on every server node.
/// </summary>
public sealed class IncidentLocksTests
{
    private static readonly Guid Incident = Guid.Parse("0192a000-0000-7000-8000-00000000c001");

    [Fact]
    public void The_key_is_the_same_on_every_node_and_differs_by_incident()
    {
        IncidentLocks.Key(Incident).ShouldBe(IncidentLocks.Key(Guid.Parse("0192a000-0000-7000-8000-00000000c001")));
        IncidentLocks.Key(Incident).ShouldNotBe(IncidentLocks.Key(Guid.Parse("0192a000-0000-7000-8000-00000000c002")));
    }

    [Fact]
    public async Task The_lock_is_taken_only_inside_the_transaction_that_closes_or_raises()
    {
        var options = new DbContextOptionsBuilder<HospitalDbContext>()
            .UseNpgsql("Host=localhost;Database=hc360_lock_check")
            .UseSnakeCaseNamingConvention()
            .Options;
        await using var db = new HospitalDbContext(options, new ModuleCatalog([new QualityModule()]));

        var refused = await Should.ThrowAsync<InvalidOperationException>(() => IncidentLocks.LockAsync(db, Incident, TestContext.Current.CancellationToken));

        refused.Message.ShouldContain("inside the transaction that closes it");
    }
}
