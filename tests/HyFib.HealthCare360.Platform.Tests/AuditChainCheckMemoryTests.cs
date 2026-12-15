using HyFib.HealthCare360.Platform.Auditing;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// After its daily check the audit job hands back the memory the check made garbage of (AuditChainCheckJob.HandBackMemory),
/// so the server's committed memory does not stay raised by it for hours.
/// </summary>
public sealed class AuditChainCheckMemoryTests
{
    [Fact]
    public void Runs_a_full_collection_and_gives_what_the_server_holds()
    {
        var fullCollections = GC.CollectionCount(GC.MaxGeneration);

        var committed = AuditChainCheckJob.HandBackMemory();

        GC.CollectionCount(GC.MaxGeneration).ShouldBeGreaterThan(fullCollections);
        committed.ShouldBeGreaterThan(0);
    }
}
