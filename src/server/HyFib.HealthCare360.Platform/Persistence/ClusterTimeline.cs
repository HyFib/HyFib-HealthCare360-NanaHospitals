namespace HyFib.HealthCare360.Platform.Persistence;

/// <summary>
/// The PostgreSQL cluster and timeline HC360 last started on, as the database itself records it
/// (<see cref="Numbering.NumberSeriesStartupCheck.ClusterSetting"/>). Being in the database, the record goes wherever the
/// data goes: to the standby by replication, and into every base backup and dump.
/// </summary>
/// <param name="SystemIdentifier">The cluster's system identifier (<see cref="DatabaseCluster.SystemIdentifier"/>).</param>
/// <param name="Timeline">The timeline the cluster was on (<see cref="DatabaseCluster.Timeline"/>).</param>
/// <param name="SeenAt">When HC360 first started on that timeline.</param>
public sealed record ClusterSeen(string SystemIdentifier, int Timeline, DateTimeOffset SeenAt)
{
    public static ClusterSeen Of(DatabaseCluster cluster, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        return new(cluster.SystemIdentifier, cluster.Timeline, now);
    }

    /// <summary>Whether this record names <paramref name="cluster"/> as it is now: the same cluster on the same timeline.</summary>
    public bool Names(DatabaseCluster cluster)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        return string.Equals(SystemIdentifier, cluster.SystemIdentifier, StringComparison.Ordinal) && Timeline == cluster.Timeline;
    }
}

/// <summary>How the cluster HC360 starts on differs from the one its database last started on (<see cref="ClusterTimeline.Between"/>).</summary>
public enum ClusterMove
{
    /// <summary>The same cluster on the same timeline: a restart, or a crash recovered as PostgreSQL always does.</summary>
    None,

    /// <summary>No record yet: the first start of a version that keeps one.</summary>
    FirstStart,

    /// <summary>
    /// Another cluster: new hardware or a new PostgreSQL installation, as after a major upgrade. A restore onto it made with
    /// Restore-HC360.ps1 leaves its own marker (<see cref="Numbering.RestoreMarker"/>).
    /// </summary>
    OtherCluster,

    /// <summary>
    /// The same cluster on an older timeline than the database last started on: a dump of later data restored into it,
    /// which Restore-HC360.ps1 marks as a restore. Nothing was promoted or recovered here.
    /// </summary>
    OlderTimeline,

    /// <summary>
    /// The same cluster on a newer timeline: a standby was promoted in place of the primary (a failover, by
    /// Invoke-HC360Failover.ps1 or by hand), or the database was recovered to a point in time. Either way the database
    /// went back: what the old primary committed after the standby last received it, or what was committed after the
    /// point recovered to, is not in it, though its effects are in the world (numbers printed, messages sent).
    /// </summary>
    NewTimeline,
}

/// <summary>
/// Recognises, at start-up, a database that a promotion or a point-in-time recovery put back. PostgreSQL starts a new
/// timeline whenever a standby is promoted or archive recovery ends, and never otherwise; a restart, or the crash recovery
/// after a power cut, stays on its timeline.
/// </summary>
public static class ClusterTimeline
{
    public static ClusterMove Between(ClusterSeen? last, DatabaseCluster now)
    {
        ArgumentNullException.ThrowIfNull(now);
        if (last is null)
        {
            return ClusterMove.FirstStart;
        }

        if (!string.Equals(last.SystemIdentifier, now.SystemIdentifier, StringComparison.Ordinal))
        {
            return ClusterMove.OtherCluster;
        }

        return now.Timeline > last.Timeline ? ClusterMove.NewTimeline
            : now.Timeline < last.Timeline ? ClusterMove.OlderTimeline
            : ClusterMove.None;
    }
}
