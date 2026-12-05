using System.Globalization;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Jobs;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Platform.Networking;

/// <summary>The newest backup copied to the synced folder, as the cloud check and System health see it.</summary>
internal sealed record SyncedRunEvidence(
    string BackupId, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt, string? ManifestSha256, DateTimeOffset? CloudConfirmedAt, DateTimeOffset? CloudCheckedAt,
    string? CloudProblem);

/// <summary>What shows that the backups in the synced folder left the server: the cloud check of the newest one, and each lab PC's witness.</summary>
internal sealed record SyncedEvidence(SyncedRunEvidence? Newest, IReadOnlyList<BackupWitnessDto> Witnesses);

/// <summary>
/// System health of a second copy in a folder the OneDrive client syncs (SRS BKS-02). The folder is on the server's own disk,
/// so it is a copy elsewhere only once something shows it left: OneDrive holding every file of the newest backup, as the
/// cloud check asks Microsoft Graph (<see cref="BackupCloudCheck"/>), and the lab PC's witness finding a recent backup whole
/// in its own copy of the folder (<see cref="BackupWitnessReport"/>). With neither set up, nothing shows it, which is
/// critical. A source that falls behind is a warning while the other still shows the copy, and critical once none does.
/// </summary>
internal static class SystemHealthSyncedBackups
{
    public const string NoEvidenceCode = "backup.synced_no_evidence";
    public const string CloudUnconfirmedCode = "backup.cloud_unconfirmed";
    public const string LabCopyStaleCode = "backup.lab_copy_stale";

    /// <summary>The newest backup copied to the second copy, and the newest report of each lab PC.</summary>
    public static async Task<SyncedEvidence> EvidenceAsync(HospitalDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var newest = await db.Set<BackupRun>().AsNoTracking()
            .Where(r => r.Status == BackupStatus.Succeeded && r.SecondaryCopied && r.FileName != null)
            .OrderByDescending(r => r.StartedAt)
            .Select(r => new { r.FileName, r.StartedAt, r.CompletedAt, r.SyncedManifestSha256, r.CloudConfirmedAt, r.CloudCheckedAt, r.CloudProblem })
            .FirstOrDefaultAsync(ct);
        return new SyncedEvidence(
            newest is null
                ? null
                : new SyncedRunEvidence(BackupSetManifests.IdOf(newest.FileName!), newest.StartedAt, newest.CompletedAt, newest.SyncedManifestSha256, newest.CloudConfirmedAt,
                    newest.CloudCheckedAt, newest.CloudProblem),
            await BackupWitnessEndpoints.WitnessesAsync(db, now, ct));
    }

    /// <summary>System health's warnings of the synced folder, from <paramref name="evidence"/>, with times in the hospital's <paramref name="zone"/>.</summary>
    public static IReadOnlyList<HealthWarning> Warnings(PlatformOptions options, SyncedEvidence evidence, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(evidence);
        var backup = options.Backup;
        if (options.AllowsSimulators || !backup.Enabled || backup.SecondaryKind != BackupSecondaryKind.SyncedFolder || string.IsNullOrWhiteSpace(backup.SecondaryDirectory))
        {
            return [];
        }

        var synced = backup.SyncedFolder;
        var folder = backup.SecondaryDirectory.Trim();
        var cloud = BackupCloudCheck.IsConfigured(options);
        if (!cloud && evidence.Witnesses.Count == 0)
        {
            return
            [
                new(NoEvidenceCode, "critical",
                    $"Backups are copied to the OneDrive folder {folder} on this server, but nothing shows they leave it: no lab PC's witness has reported " +
                    $"in the last {BackupWitnessEndpoints.KeepFor.TotalDays:0} days, and no cloud check is set up. OneDrive may be signed out, paused or full, " +
                    "and a failure of this server would then take every copy. Set up the backup witness on the lab PC (Install-HC360LabAgent.ps1 " +
                    "-BackupSyncedFolder), or the cloud check (HealthCare360:Backup:SyncedFolder:CloudPath, with the document copy's app registration), " +
                    "as the deployment guide says (section 8)."),
            ];
        }

        var (cloudFresh, cloudFault) = cloud ? Cloud(evidence.Newest, synced, now, zone) : (false, null);
        var (labFresh, labFault) = evidence.Witnesses.Count > 0 ? Lab(evidence.Witnesses, synced, now, zone) : (false, null);
        var severity = cloudFresh || labFresh ? "warning" : "critical";
        var warnings = new List<HealthWarning>();
        if (cloudFault is not null)
        {
            warnings.Add(new(CloudUnconfirmedCode, severity, cloudFault));
        }

        if (labFault is not null)
        {
            warnings.Add(new(LabCopyStaleCode, severity, labFault));
        }

        return warnings;
    }

    /// <summary>Whether the cloud check shows the newest backup in OneDrive, or may still (within <see cref="SyncedFolderOptions.CloudConfirmHours"/>); otherwise why not.</summary>
    private static (bool Fresh, string? Fault) Cloud(SyncedRunEvidence? newest, SyncedFolderOptions synced, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (newest is null || newest.CloudConfirmedAt is not null)
        {
            // Nothing copied yet is a backup's own warning (backup.stale, a failed copy), not the cloud check's.
            return (newest is not null, null);
        }

        var made = newest.CompletedAt ?? newest.StartedAt;
        if (now - made < TimeSpan.FromHours(synced.CloudConfirmHours))
        {
            return (true, null);
        }

        var why = newest.ManifestSha256 is null
            ? "its manifest was not written to the synced folder, so there is nothing to ask OneDrive about (see the backup's note)"
            : newest.CloudProblem is { Length: > 0 } problem ? Sentence(problem) : "the cloud check has not been able to ask OneDrive yet";
        return (false, string.Create(CultureInfo.InvariantCulture,
                $"OneDrive has not been shown to hold the newest backup, {newest.BackupId} of {Local(made, zone)}, {synced.CloudConfirmHours} hours on: {why} ") +
            "Check that OneDrive is signed in and syncing on the server (its icon in the notification area), that the account has space, and that the " +
            "server's account is signed in to Windows, as the deployment guide says (section 8).");
    }

    /// <summary>Whether a lab PC found a backup whole that is newer than <see cref="SyncedFolderOptions.LabCopyStaleHours"/>; otherwise what they found.</summary>
    private static (bool Fresh, string? Fault) Lab(IReadOnlyList<BackupWitnessDto> witnesses, SyncedFolderOptions synced, DateTimeOffset now, TimeZoneInfo zone)
    {
        var stale = TimeSpan.FromHours(synced.LabCopyStaleHours);
        var counted = witnesses.Where(w => w.ManifestMatches != false && w.VerifiedBackupStartedAt is not null).ToList();
        if (counted.MaxBy(w => w.VerifiedBackupStartedAt) is { } best && now - best.VerifiedBackupStartedAt!.Value <= stale)
        {
            return (true, null);
        }

        var details = witnesses.Select(w =>
        {
            var found = w.VerifiedBackupId is null
                ? "has found no backup whole yet"
                : w.ManifestMatches == false
                    ? $"checked {w.VerifiedBackupId} against a manifest that is not the one HC360 wrote, so its copy may have been changed"
                    : $"last found {w.VerifiedBackupId} whole";
            var notes = new List<string>();
            if (w.NotDownloaded > 0)
            {
                notes.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{w.NotDownloaded} files are online-only there: set the folder to \"Always keep on this device\""));
            }

            if (w.Problems.Count > 0)
            {
                notes.Add(w.Problems[0].TrimEnd('.') + (w.Problems.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $" (and {w.Problems.Count - 1} more)") : string.Empty));
            }

            return $"{w.DeviceName} {found} (reported {Local(w.ReceivedAt, zone)}{(notes.Count > 0 ? "; " + string.Join("; ", notes) : string.Empty)})";
        });
        return (false, string.Create(CultureInfo.InvariantCulture,
                $"The lab PC has no copy of a backup newer than {synced.LabCopyStaleHours} hours: {string.Join("; ", details)}. ") +
            "Check that OneDrive is signed in and syncing on the lab PC, that the HC360 lab agent runs there, and the witness's problems above, as the " +
            "deployment guide says (section 8).");
    }

    private static string Local(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture);

    private static string Sentence(string text) => text.TrimEnd().EndsWith('.') ? text.TrimEnd() : text.TrimEnd() + ".";
}
