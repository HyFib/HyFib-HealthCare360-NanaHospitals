using HyFib.HealthCare360.Platform.Persistence;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// A failover or a point-in-time recovery puts the database back as a restore does, and leaves no marker when it is done by
/// hand. PostgreSQL starts a newer timeline for both, and for nothing else, so start-up compares the cluster and timeline
/// it starts on with those the database last started on.
/// </summary>
public sealed class ClusterTimelineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);

    private const string Cluster = "7713241377806171520";

    private static DatabaseCluster On(string system, int timeline) => new(system, $"{timeline:X8}000000000000002A");

    [Fact]
    public void A_restart_or_the_recovery_after_a_power_cut_stays_on_its_timeline()
    {
        ClusterTimeline.Between(new ClusterSeen(Cluster, 1, T0), On(Cluster, 1)).ShouldBe(ClusterMove.None);
        ClusterTimeline.Between(new ClusterSeen(Cluster, 3, T0), On(Cluster, 3)).ShouldBe(ClusterMove.None);
    }

    [Fact]
    public void A_promoted_standby_or_a_recovery_to_a_point_in_time_is_on_a_newer_timeline_of_the_same_cluster()
    {
        ClusterTimeline.Between(new ClusterSeen(Cluster, 1, T0), On(Cluster, 2)).ShouldBe(ClusterMove.NewTimeline);
        // A failover and a failback since HC360 last started: it went back all the same.
        ClusterTimeline.Between(new ClusterSeen(Cluster, 2, T0), On(Cluster, 4)).ShouldBe(ClusterMove.NewTimeline);
        // Timelines beyond 9 are hexadecimal in the WAL file's name.
        ClusterTimeline.Between(new ClusterSeen(Cluster, 15, T0), On(Cluster, 16)).ShouldBe(ClusterMove.NewTimeline);
    }

    [Fact]
    public void Another_cluster_is_new_hardware_or_a_new_installation_not_a_move_back()
    {
        ClusterTimeline.Between(new ClusterSeen(Cluster, 1, T0), On("7713241377806170001", 2)).ShouldBe(ClusterMove.OtherCluster);
    }

    [Fact]
    public void An_older_timeline_of_the_same_cluster_is_a_dump_of_later_data_restored_into_it()
    {
        ClusterTimeline.Between(new ClusterSeen(Cluster, 2, T0), On(Cluster, 1)).ShouldBe(ClusterMove.OlderTimeline);
    }

    [Fact]
    public void The_first_start_of_a_version_that_keeps_the_record_has_nothing_to_compare_with()
    {
        ClusterTimeline.Between(null, On(Cluster, 2)).ShouldBe(ClusterMove.FirstStart);
    }

    [Fact]
    public void The_record_names_a_cluster_only_on_the_same_timeline()
    {
        var seen = ClusterSeen.Of(On(Cluster, 2), T0);

        seen.ShouldBe(new ClusterSeen(Cluster, 2, T0));
        seen.Names(On(Cluster, 2)).ShouldBeTrue();
        seen.Names(On(Cluster, 3)).ShouldBeFalse();
        seen.Names(On("7713241377806170001", 2)).ShouldBeFalse();
    }
}
