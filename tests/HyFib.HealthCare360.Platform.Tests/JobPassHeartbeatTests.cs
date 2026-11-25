using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// Which passes of the key mover and the partition maintenance count for the job heartbeat (JobHeartbeats): one that did its
/// work, or had none, does; one that tried and failed throughout does not, so the job shows as stalled in time.
/// </summary>
public sealed class JobPassHeartbeatTests
{
    [Fact]
    public void A_key_mover_pass_counts_unless_it_moved_nothing_and_failed_one_or_more()
    {
        FieldKeyMoverService.MovedNothingAndFailed(new FieldKeyMoveResult(0, 0, 0, false)).ShouldBeFalse("nothing to move");
        FieldKeyMoverService.MovedNothingAndFailed(new FieldKeyMoveResult(40, 0, 2, false)).ShouldBeFalse("some failed, others moved");
        FieldKeyMoverService.MovedNothingAndFailed(new FieldKeyMoveResult(0, 3, 1, false)).ShouldBeFalse("documents moved");
        FieldKeyMoverService.MovedNothingAndFailed(new FieldKeyMoveResult(0, 0, 5, true)).ShouldBeTrue();
    }

    [Fact]
    public void A_partition_pass_counts_unless_every_table_failed()
    {
        PartitionMaintenanceJob.EveryTableFailed(null).ShouldBeFalse("another node holds the lock");
        PartitionMaintenanceJob.EveryTableFailed([]).ShouldBeFalse("no table is partitioned");
        PartitionMaintenanceJob.EveryTableFailed([Pass("a", failed: true), Pass("b", failed: false)]).ShouldBeFalse();
        PartitionMaintenanceJob.EveryTableFailed([Pass("a", unfinished: true), Pass("b", failed: true)]).ShouldBeFalse("a table left unfinished still made its months");
        PartitionMaintenanceJob.EveryTableFailed([Pass("a", failed: true), Pass("b", failed: true)]).ShouldBeTrue();
    }

    private static PartitionPass Pass(string table, bool failed = false, bool unfinished = false) =>
        new(table, [], 0) { Failed = failed, Unfinished = unfinished };
}
