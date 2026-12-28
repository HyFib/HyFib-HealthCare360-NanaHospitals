using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quartz;

namespace HyFib.HealthCare360.Platform.Jobs;

/// <summary>What one pass of the cloud check found: the backup it asked about, whether OneDrive holds all of it, how many files it asked about.</summary>
internal sealed record BackupCloudCheckRun(string? BackupId, bool Confirmed, int Asked, string? Problem);

/// <summary>
/// The backups' cloud check (SRS BKS-02): whether OneDrive holds the newest backup in the synced folder, every file its
/// manifest names (<see cref="BackupSetManifests"/>) of the same size and QuickXorHash, the hash OneDrive keeps of each
/// file, asked of Microsoft Graph with the document copy's app registration (<see cref="OneDriveFolder.At"/>). The
/// OneDrive client on the server only says it is "up to date"; this shows the files reached OneDrive, and so left the
/// server. A file confirmed once is not asked about again while the newest backup names it, nor a list of documents
/// every one of whose documents was (in <see cref="StateFileName"/>, beside the server's backups): a first backup with
/// every document takes several passes, of <see cref="SyncedFolderOptions.CloudConfirmBatch"/> files each. It confirms the
/// upload, not that the files stay unchanged: that is the lab PC's witness's part (<see cref="BackupWitnessReport"/>).
/// </summary>
internal sealed class BackupCloudCheck(
    IDbContextFactory<HospitalDbContext> contexts,
    IOptions<PlatformOptions> options,
    DataDirectories directories,
    OneDriveFolder oneDrive,
    TimeProvider time,
    ILogger<BackupCloudCheck> logger)
{
    public const string StateFileName = "hc360-cloud-check.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Whether the cloud check is set up: a synced folder, its path in the OneDrive, a drive, and the document copy's app
    /// registration, which a personal account's document copy has no use of: HC360 may see its own folder there alone.
    /// </summary>
    public static bool IsConfigured(PlatformOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var backup = options.Backup;
        return backup.SecondaryKind == BackupSecondaryKind.SyncedFolder && !string.IsNullOrWhiteSpace(backup.SecondaryDirectory)
               && !string.IsNullOrWhiteSpace(backup.SyncedFolder.CloudPath) && options.DocumentCopy is { Enabled: true, IsPersonal: false }
               && !string.IsNullOrWhiteSpace(backup.SyncedFolder.CloudDriveId ?? options.DocumentCopy.DriveId);
    }

    private string StatePath => Path.Combine(directories.Backups, StateFileName);

    /// <summary>
    /// Asks OneDrive about the newest backup in the synced folder, as <c>latest.json</c> names it, until it holds all of
    /// it, and records what was found on the backup's run: when it was confirmed, or what is missing or different.
    /// </summary>
    public async Task<BackupCloudCheckRun> RunAsync(CancellationToken ct)
    {
        var settings = options.Value;
        if (!IsConfigured(settings) || BackupSecondary.Of(settings.Backup, directories) is not { IsSynced: true } target
            || BackupSetManifests.ReadLatest(BackupSetManifests.LatestPath(target)) is not { } latest)
        {
            return new BackupCloudCheckRun(null, false, 0, null);
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var fileName = latest.BackupId + BackupService.FileExtension;
        var run = await db.Set<BackupRun>().Where(r => r.FileName == fileName && r.Status == BackupStatus.Succeeded).OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(ct);
        if (run is null || run.CloudConfirmedAt is not null)
        {
            return new BackupCloudCheckRun(latest.BackupId, run?.CloudConfirmedAt is not null, 0, null);
        }

        var outcome = new BackupCloudCheckRun(latest.BackupId, false, 0, null);
        try
        {
            outcome = await ConfirmAsync(target, latest, ct);
        }
        catch (OneDriveException ex)
        {
            outcome = outcome with { Problem = "Microsoft Graph could not be asked: " + ex.Message };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            outcome = outcome with { Problem = "The synced folder could not be read: " + ex.Message };
        }

        var now = time.GetUtcNow();
        run.CloudCheckedAt = now;
        run.CloudConfirmedAt = outcome.Confirmed ? now : null;
        run.CloudProblem = outcome.Confirmed || outcome.Problem is null ? null : outcome.Problem.Length > 2000 ? outcome.Problem[..2000] : outcome.Problem;
        await db.SaveChangesAsync(ct);
        if (outcome.Confirmed)
        {
            logger.LogInformation("OneDrive holds every file of backup {Backup}", latest.BackupId);
        }
        else if (outcome.Problem is not null)
        {
            logger.LogInformation("Backup {Backup} is not yet confirmed in OneDrive: {Problem}", latest.BackupId, outcome.Problem);
        }

        return outcome;
    }

    /// <summary>
    /// One pass over the backup <paramref name="latest"/> names: the manifest is read only when it is the one
    /// <c>latest.json</c> names by its SHA-256, and each file it names is asked about until the pass's budget is spent.
    /// </summary>
    internal async Task<BackupCloudCheckRun> ConfirmAsync(BackupSecondaryTarget target, BackupSetLatest latest, CancellationToken ct)
    {
        var manifestPath = BackupSetManifests.FullPath(target.Root, latest.Manifest)
                           ?? throw new InvalidDataException($"latest.json names {latest.Manifest}, which is not in the synced folder.");
        var bytes = await File.ReadAllBytesAsync(manifestPath, ct);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != latest.ManifestSha256 || BackupSetManifests.Parse(bytes) is not { } manifest)
        {
            throw new InvalidDataException($"latest.json names a manifest that is not the one in the synced folder ({latest.Manifest}).");
        }

        var settings = options.Value.Backup.SyncedFolder;
        var folder = oneDrive.At(settings.CloudDriveId ?? options.Value.DocumentCopy.DriveId!, settings.CloudPath!.Trim('/'));
        var state = CloudCheckState.Load(StatePath);
        var budget = Math.Max(1, settings.CloudConfirmBatch);
        var asked = 0;
        var confirmed = 0;
        var missing = new List<string>();
        var different = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var kept = new Dictionary<string, int>(StringComparer.Ordinal);

        async Task<bool> HeldAsync(BackupSetFile file)
        {
            var key = file.Path + "|" + file.Sha256;
            seen.Add(key);
            if (state.Files.Contains(key))
            {
                return true;
            }

            if (asked >= budget)
            {
                return false;
            }

            asked++;
            var remote = await folder.GetAsync(file.Path, ct);
            if (remote is null)
            {
                missing.Add(file.Path);
                return false;
            }

            if (remote.Size != file.Size || !string.Equals(remote.QuickXorHash, file.QuickXorHash, StringComparison.Ordinal))
            {
                different.Add(file.Path);
                return false;
            }

            state.Files.Add(key);
            return true;
        }

        // The manifest itself, the backup's own files, then each list and its documents.
        var whole = true;
        foreach (var file in manifest.Files.Prepend(new BackupSetFile(latest.Manifest, bytes.Length, latest.ManifestSha256, QuickXorHash.Of(bytes))))
        {
            if (await HeldAsync(file))
            {
                confirmed++;
            }
            else
            {
                whole = false;
            }
        }

        foreach (var entry in manifest.DocumentLists)
        {
            ct.ThrowIfCancellationRequested();
            if (state.Lists.TryGetValue(entry.Sha256, out var count))
            {
                kept[entry.Sha256] = count;
                confirmed += count + 1;
                continue;
            }

            var listPath = BackupSetManifests.FullPath(target.Root, entry.Path) ?? throw new InvalidDataException($"The manifest names {entry.Path}, which is not in the synced folder.");
            var list = BackupSetManifests.ParseList(await File.ReadAllBytesAsync(listPath, ct))
                       ?? throw new InvalidDataException($"{entry.Path} is not a list of documents this version reads.");
            var all = await HeldAsync(entry);
            if (all)
            {
                confirmed++;
            }

            foreach (var document in list.Files)
            {
                if (await HeldAsync(document))
                {
                    confirmed++;
                }
                else
                {
                    all = false;
                }
            }

            if (all)
            {
                // Kept as the list alone from now on.
                kept[entry.Sha256] = list.Files.Count;
                state.Files.Remove(entry.Path + "|" + entry.Sha256);
                state.Files.ExceptWith(list.Files.Select(d => d.Path + "|" + d.Sha256));
            }

            whole &= all;
        }

        // Only what the newest backup names is kept.
        state.Files.IntersectWith(seen);
        state.Lists = kept;
        state.Save(StatePath);
        if (whole)
        {
            return new BackupCloudCheckRun(latest.BackupId, true, asked, null);
        }

        var total = manifest.FileCount + 1;
        var problem = string.Create(CultureInfo.InvariantCulture, $"{confirmed} of its {total} files are confirmed in OneDrive");
        if (missing.Count > 0)
        {
            problem += string.Create(CultureInfo.InvariantCulture, $"; {missing.Count} are not there yet (the first, {missing[0]})");
        }

        if (different.Count > 0)
        {
            problem += string.Create(CultureInfo.InvariantCulture, $"; {different.Count} differ from the server's copy (the first, {different[0]})");
        }

        if (asked >= budget)
        {
            problem += "; the rest are asked about in the next passes";
        }

        return new BackupCloudCheckRun(latest.BackupId, false, asked, problem + ".");
    }

    /// <summary>What the cloud check confirmed already: files by path and SHA-256, and lists of documents by SHA-256 with how many they name.</summary>
    private sealed class CloudCheckState
    {
        public HashSet<string> Files { get; set; } = new(StringComparer.Ordinal);

        public Dictionary<string, int> Lists { get; set; } = new(StringComparer.Ordinal);

        public static CloudCheckState Load(string path)
        {
            try
            {
                return File.Exists(path) && JsonSerializer.Deserialize<CloudCheckState>(File.ReadAllBytes(path), Json) is { } state
                    ? new CloudCheckState
                    {
                        Files = new HashSet<string>(state.Files ?? [], StringComparer.Ordinal),
                        Lists = new Dictionary<string, int>(state.Lists ?? [], StringComparer.Ordinal),
                    }
                    : new CloudCheckState();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Asked again: only time is lost.
                return new CloudCheckState();
            }
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(this, Json));
            File.Move(temporary, path, overwrite: true);
        }
    }
}

/// <summary>
/// Runs the backups' cloud check (<see cref="BackupCloudCheck"/>) every half hour on the server that runs the jobs, while it
/// is set up; each due time is claimed once for the hospital (<see cref="JobSlotClaim"/>).
/// </summary>
[DisallowConcurrentExecution]
internal sealed class BackupCloudCheckJob(BackupCloudCheck check, ILogger<BackupCloudCheckJob> logger) : IJob
{
    /// <summary>At 5 and 35 minutes past each hour, apart from the off-site upload's quarter hours.</summary>
    public const string Schedule = "0 5/30 * * * ?";

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        try
        {
            await check.RunAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The backups' cloud check failed");
        }
    }
}
