using System.Globalization;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quartz;

namespace HyFib.HealthCare360.Platform.Jobs;

/// <summary>
/// A full backup taken at once after a change that the backups taken before do not carry (SRS DED-16, DED-20), rather than
/// at the next night's: a rotation of the data encryption key, which a standby or replacement hardware can read data
/// encrypted with only once a backup has carried the key there; and a failover, after which the promoted server has no
/// backup of its own and runs on a new timeline. Only a backup that succeeded after the change, and reached the second
/// copy when there is one, settles it: until then the new key is on this server's disk alone, and data encrypted with it
/// could be read nowhere else if that disk failed. A backup that failed is tried again <see cref="RetryAfter"/> later,
/// and System health is critical meanwhile (<see cref="BackupKeyWarnings"/>).
/// </summary>
public static class BackupAfterChange
{
    /// <summary>
    /// How long after a backup that failed the next is tried while a change is unsettled: soon enough to carry the key away
    /// within the hour, not so often that a backup failing for good (a full disk, say) runs all day.
    /// </summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

    /// <summary>
    /// Why a full backup is due at <paramref name="now"/>, given when one was last tried (<paramref name="lastAttemptAt"/>),
    /// when the last one that succeeded and reached the second copy was started (<paramref name="lastCarriedAt"/>), since
    /// when the current data key has been current (null for the original key) and when this server was promoted (null when
    /// it was not); null when none is, or one tried since the change failed less than <see cref="RetryAfter"/> ago.
    /// </summary>
    public static string? Reason(DateTimeOffset? lastAttemptAt, DateTimeOffset? lastCarriedAt, DateTimeOffset? dataKeySince, DateTimeOffset? promotedAt, DateTimeOffset now)
    {
        if (Unsettled(lastCarriedAt, dataKeySince, promotedAt) is not { } change)
        {
            return null;
        }

        return lastAttemptAt is { } tried && tried >= change.Since && now - tried < RetryAfter ? null : change.Reason;
    }

    /// <summary>The change no backup that succeeded since carries away, and when it happened; null when every change is carried.</summary>
    public static (string Reason, DateTimeOffset Since)? Unsettled(DateTimeOffset? lastCarriedAt, DateTimeOffset? dataKeySince, DateTimeOffset? promotedAt)
    {
        if (promotedAt is { } promoted && !(lastCarriedAt >= promoted))
        {
            return ("this server was promoted from the warm standby, and has no backup since", promoted);
        }

        return dataKeySince is { } rotated && !(lastCarriedAt >= rotated)
            ? ("the data encryption key was rotated, and no backup carries the new key yet", rotated)
            : null;
    }

    /// <summary>
    /// The full backups that carry the database away from this server's disk: those that succeeded and, when there is a
    /// second copy (<paramref name="secondary"/>), were copied to it.
    /// </summary>
    internal static IQueryable<BackupRun> Carried(IQueryable<BackupRun> runs, bool secondary) =>
        runs.Where(r => (r.Kind == BackupKind.Scheduled || r.Kind == BackupKind.Manual)
                        && r.Status == BackupStatus.Succeeded && (!secondary || r.SecondaryCopied));
}

/// <summary>
/// System health while the current data encryption key is in no backup that left this server's disk (SRS DED-16): data
/// encrypted since the rotation could be read nowhere else if that disk failed, not on the standby, not on new hardware.
/// Critical, which tells IT on-call, once the backup taken after the rotation has had its time (<see cref="Grace"/>).
/// </summary>
internal sealed class BackupKeyWarnings(HospitalDbContext db, IFieldKeyRing ring, IOptions<PlatformOptions> options, TimeProvider time) : IHealthWarningSource
{
    public const string Code = "backup.key_not_backed_up";

    /// <summary>How long after a rotation the warning waits: the backup after it starts within five minutes and takes some.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(30);

    public async Task<IReadOnlyList<HealthWarning>> WarningsAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (settings.AllowsSimulators || !settings.Backup.Enabled || ring.CurrentSince is not { } rotated)
        {
            return [];
        }

        var secondary = settings.Backup.SecondaryDirectory is { Length: > 0 };
        var carried = await BackupAfterChange.Carried(db.Set<BackupRun>().AsNoTracking(), secondary).AnyAsync(r => r.StartedAt >= rotated, cancellationToken);
        return Warning(rotated, carried, secondary, time.GetUtcNow(), PlatformServiceCollectionExtensions.ResolveTimeZone(settings.TimeZone)) is { } warning
            ? [warning]
            : [];
    }

    /// <summary>The warning at <paramref name="now"/> for a key current since <paramref name="rotatedAt"/>; null when a backup carried it away, or it is too soon to say.</summary>
    internal static HealthWarning? Warning(DateTimeOffset rotatedAt, bool carried, bool secondary, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (carried || now - rotatedAt < Grace)
        {
            return null;
        }

        var at = TimeZoneInfo.ConvertTime(rotatedAt, zone).ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture);
        return new HealthWarning(Code, "critical",
            $"The data encryption key was rotated on {at} and no backup {(secondary ? "copied to the second disk or NAS " : string.Empty)}carries it yet: if this server's disk failed now, the data encrypted since could not be read on the standby or on new hardware. HC360 tries a backup every hour until one succeeds: see why the last one failed under Administration › Backups, and fix it.");
    }
}

/// <summary>
/// Checks every five minutes, on the server that runs the jobs, whether a backup is due after a change
/// (<see cref="BackupAfterChange"/>), and takes it.
/// </summary>
[DisallowConcurrentExecution]
internal sealed class BackupAfterChangeJob(
    BackupService backups,
    IDbContextFactory<HospitalDbContext> contexts,
    IFieldKeyRing ring,
    IOptions<PlatformOptions> options,
    DataDirectories directories,
    TimeProvider time,
    ILogger<BackupAfterChangeJob> logger) : IJob
{
    public const string Schedule = "0 2/5 * * * ?";

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        if (await DueAsync(cancellationToken) is { } reason)
        {
            logger.LogWarning("Taking a full backup now: {Reason}", reason);
            await backups.RunAsync(BackupKind.Scheduled, null, cancellationToken);
        }
    }

    /// <summary>Why a backup is due now; null when none is, or one is under way.</summary>
    private async Task<string?> DueAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var full = db.Set<BackupRun>().AsNoTracking().Where(r => r.Kind == BackupKind.Scheduled || r.Kind == BackupKind.Manual);
        var recent = time.GetUtcNow().AddHours(-3);
        if (await full.AnyAsync(r => r.Status == BackupStatus.Running && r.StartedAt > recent, ct))
        {
            return null;
        }

        var lastAttemptAt = await full.MaxAsync(r => (DateTimeOffset?)r.StartedAt, ct);
        var secondary = options.Value.Backup.SecondaryDirectory is { Length: > 0 };
        var lastCarriedAt = await BackupAfterChange.Carried(db.Set<BackupRun>().AsNoTracking(), secondary).MaxAsync(r => (DateTimeOffset?)r.StartedAt, ct);
        var records = PrimaryFence.Read(directories, options.Value);
        var promotedAt = records.Count == 0
            ? null
            : PrimaryFence.PromotionOf(await PrimaryFence.ReadClusterAsync(db, ct), Environment.MachineName, records)?.PromotedAt;
        return BackupAfterChange.Reason(lastAttemptAt, lastCarriedAt, ring.CurrentSince, promotedAt, time.GetUtcNow());
    }
}
