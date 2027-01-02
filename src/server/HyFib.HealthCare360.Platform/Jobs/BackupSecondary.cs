using System.Globalization;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Networking;

namespace HyFib.HealthCare360.Platform.Jobs;

/// <summary>
/// Where a backup folder in a synced folder keeps what does not belong in the folder itself (<see cref="BackupStore"/>):
/// the stored documents' own folder, and the staging folder every file is written in before it is moved into place.
/// </summary>
/// <param name="BlobDirectory">The folder whose <c>blobs\</c> holds the stored documents (the synced folder's <c>files\</c>).</param>
/// <param name="StagingDirectory">Where files are written, and the folder's lock held, outside the synced folder and on its volume.</param>
internal sealed record BackupStoreLayout(string BlobDirectory, string StagingDirectory);

/// <summary>
/// The backups' second copy as this server's settings give it (<see cref="BackupSecondary.Of(BackupOptions, string)"/>): a
/// disk or NAS share, where everything is in <see cref="Root"/>; or a folder the OneDrive client syncs, where the backups,
/// their lists and manifests and the sidecars are in <see cref="StoreDirectory"/> (<c>db\</c>) and the stored documents in
/// <see cref="BlobDirectory"/> (<c>files\</c>), so a lab PC with a small disk can sync <c>db\</c> alone.
/// </summary>
/// <param name="Kind">A disk, or a synced folder.</param>
/// <param name="Root">The folder <c>HealthCare360:Backup:SecondaryDirectory</c> names, as a full path.</param>
/// <param name="StoreDirectory">Where the backups and their lists are: <see cref="Root"/>, or its <c>db\</c>.</param>
/// <param name="BlobDirectory">Where the stored documents' <c>blobs\</c> is: <see cref="Root"/>, or its <c>files\</c>.</param>
/// <param name="StagingDirectory">Where files bound for a synced folder are written first; null for a disk.</param>
public sealed record BackupSecondaryTarget(BackupSecondaryKind Kind, string Root, string StoreDirectory, string BlobDirectory, string? StagingDirectory)
{
    public bool IsSynced => Kind == BackupSecondaryKind.SyncedFolder;

    /// <summary>The layout <see cref="BackupStore.Open"/> is given for a synced folder; null for a disk.</summary>
    internal BackupStoreLayout? Layout => IsSynced ? new BackupStoreLayout(BlobDirectory, StagingDirectory!) : null;

    /// <summary>Where the sidecars go (the number series' high-water mark, the erasure ledger's copy): beside the backups.</summary>
    public string SidecarDirectory => StoreDirectory;
}

/// <summary>
/// The backups' second copy, by kind (SRS BKS-01): a disk or NAS share, which HC360 writes like any folder; or a folder the
/// OneDrive client syncs (<see cref="BackupSecondaryKind.SyncedFolder"/>). The OneDrive client uploads whatever appears
/// in its folder, as it appears: a file still being written, a temporary file, a lock file, and every change of a file
/// rewritten in place (each a new version in OneDrive). So in a synced folder HC360:
/// <list type="bullet">
/// <item>writes each new file in the staging folder (<see cref="SyncedFolderOptions.StagingDirectory"/>), on the same
/// volume and outside the synced folder, flushes it to the disk and moves it in by a rename
/// (<see cref="PlaceAsync"/>, <see cref="Place"/>), so the client only ever sees a whole file;</item>
/// <item>rewrites nothing in place: a backup, its list and each stored document are written once under a name of their
/// own, and the few files that change (<c>latest.json</c>, the sidecars) are replaced whole by a rename, at a low
/// cadence;</item>
/// <item>keeps its lock, and every temporary file, in the staging folder;</item>
/// <item>never puts a key there: a synced folder that holds, or is inside, the data directory, its keys or its
/// configuration is refused (<see cref="Problems"/>, <see cref="KeysRefusal"/>), as the recovery key and the field keys would
/// be uploaded with the rest.</item>
/// </list>
/// </summary>
public static class BackupSecondary
{
    /// <summary>The synced folder's subfolder of the backups, their lists, manifests and sidecars.</summary>
    public const string DbFolder = "db";

    /// <summary>The synced folder's subfolder of the stored documents.</summary>
    public const string FilesFolder = "files";

    /// <summary>The staging folder's name in the data directory, by default.</summary>
    public const string StagingFolderName = "backup-staging";

    /// <summary>The ending of a file written in the staging folder, until it is moved into place.</summary>
    internal const string StagingExtension = ".staging";

    /// <summary>The second copy these settings set, or null when none is set.</summary>
    public static BackupSecondaryTarget? Of(PlatformOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Of(options.Backup, DataDirectories.ResolveRoot(options.DataDirectory));
    }

    /// <inheritdoc cref="Of(PlatformOptions)"/>
    public static BackupSecondaryTarget? Of(BackupOptions backup, DataDirectories directories)
    {
        ArgumentNullException.ThrowIfNull(directories);
        return Of(backup, directories.Root);
    }

    /// <summary>The second copy these settings set, the staging folder's default in <paramref name="dataRoot"/>; null when none is set.</summary>
    public static BackupSecondaryTarget? Of(BackupOptions backup, string dataRoot)
    {
        ArgumentNullException.ThrowIfNull(backup);
        if (string.IsNullOrWhiteSpace(backup.SecondaryDirectory))
        {
            return null;
        }

        var root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(backup.SecondaryDirectory.Trim()));
        return backup.SecondaryKind != BackupSecondaryKind.SyncedFolder
            ? new BackupSecondaryTarget(BackupSecondaryKind.Disk, root, root, root, null)
            : new BackupSecondaryTarget(BackupSecondaryKind.SyncedFolder, root, Path.Combine(root, DbFolder), Path.Combine(root, FilesFolder),
                StagingDirectory(backup, dataRoot));
    }

    /// <summary>A disk or NAS share at <paramref name="directory"/>: what a backup folder given by its path alone is.</summary>
    public static BackupSecondaryTarget Disk(string directory)
    {
        var root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(directory));
        return new BackupSecondaryTarget(BackupSecondaryKind.Disk, root, root, root, null);
    }

    /// <summary>The staging folder of a synced folder: as set, or <c>backup-staging</c> in the data directory.</summary>
    public static string StagingDirectory(BackupOptions backup, string dataRoot)
    {
        ArgumentNullException.ThrowIfNull(backup);
        var configured = backup.SyncedFolder.StagingDirectory;
        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(dataRoot, StagingFolderName)
            : configured.Trim()));
    }

    /// <summary>The retention of the second copy: the synced folder's own (<see cref="SyncedFolderOptions.Retention"/>), or the server's.</summary>
    public static BackupRetentionOptions RetentionOf(BackupOptions backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        return backup.SecondaryKind == BackupSecondaryKind.SyncedFolder ? backup.SyncedFolder.Retention : backup.Retention;
    }

    /// <summary>
    /// Why a backup must not be written to <paramref name="target"/>, or null: a synced folder that holds, or is inside, the
    /// data directory, its keys, its configuration, its temporary files (where the database dump is written before it is
    /// encrypted) or the server's own backups would upload the recovery key and the field keys, or the dump, to OneDrive.
    /// Checked before every write to it, whatever the settings' check at start-up found (<see cref="Problems"/>).
    /// </summary>
    public static string? KeysRefusal(BackupSecondaryTarget target, DataDirectories directories)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(directories);
        if (!target.IsSynced)
        {
            return null;
        }

        foreach (var (name, folder) in new[]
                 {
                     ("data directory", directories.Root), ("keys folder", directories.Keys), ("configuration folder", directories.Config),
                     ("temporary folder", directories.Temp), ("backup folder", directories.Backups),
                 })
        {
            var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(folder));
            if (Overlap(target.Root, full))
            {
                return $"The synced folder {target.Root} {(IsSameOrInside(target.Root, full) ? "is inside" : "holds")} the server's {name} ({full}): " +
                       "OneDrive would upload the recovery key, the field keys or an unencrypted dump with the backups. Give the backups a folder of their own in the OneDrive.";
            }
        }

        if (target.StagingDirectory is { } staging && Overlap(staging, target.Root))
        {
            return $"The staging folder {staging} is {(IsSameOrInside(staging, target.Root) ? "inside" : "around")} the synced folder {target.Root}: " +
                   "the OneDrive client would upload files still being written.";
        }

        return null;
    }

    /// <summary>
    /// The settings' problems with the second copy's kind, each a sentence, for the server's check at start-up
    /// (<see cref="PlatformOptionsValidator"/>): Windows path rules, on whatever system the check runs. None for a disk.
    /// </summary>
    public static IReadOnlyList<string> Problems(PlatformOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var backup = options.Backup;
        if (backup.SecondaryKind != BackupSecondaryKind.SyncedFolder)
        {
            return [];
        }

        var synced = backup.SyncedFolder;
        var problems = new List<string>();
        const string Kind = "HealthCare360:Backup:SecondaryKind is SyncedFolder";
        if (string.IsNullOrWhiteSpace(backup.SecondaryDirectory))
        {
            problems.Add($"{Kind}, but HealthCare360:Backup:SecondaryDirectory does not name the folder the OneDrive client syncs.");
            return problems;
        }

        var folder = backup.SecondaryDirectory.Trim();
        var root = SystemHealthBackups.VolumeRoot(folder, out var host);
        if (root is null || host is not null)
        {
            problems.Add($"{Kind}, so HealthCare360:Backup:SecondaryDirectory must be a folder on this server's own disk that the OneDrive client syncs " +
                         $"(C:\\Users\\…\\OneDrive - …\\HC360-Backups), not '{folder}'.");
        }

        if (backup.SecondaryAppendOnly)
        {
            problems.Add($"{Kind}: HealthCare360:Backup:SecondaryAppendOnly does not apply to a synced folder, which HC360 must be able to rename into and delete from. Set it false.");
        }

        // A Windows path is taken as it is written, wherever the check runs; any other is resolved as the server resolves it.
        var dataRoot = options.DataDirectory is { } configured && SystemHealthBackups.VolumeRoot(configured.Trim(), out _) is not null
            ? configured.Trim()
            : DataDirectories.ResolveRoot(options.DataDirectory);
        var staging = string.IsNullOrWhiteSpace(synced.StagingDirectory) ? Path.Combine(dataRoot, StagingFolderName) : synced.StagingDirectory.Trim();
        var stagingRoot = SystemHealthBackups.VolumeRoot(staging, out var stagingHost);
        if (root is not null && host is null && (stagingRoot is null || stagingHost is not null || !string.Equals(stagingRoot, root, StringComparison.OrdinalIgnoreCase)))
        {
            problems.Add($"The backups' staging folder '{staging}' must be on the same drive as the synced folder '{folder}' ({root}), so that a finished file " +
                         $"is moved into the synced folder by a rename the OneDrive client cannot catch half done: set {SyncedFolderOptions.Section}:StagingDirectory.");
        }

        if (Overlap(WindowsFull(staging), WindowsFull(folder)))
        {
            problems.Add($"The backups' staging folder '{staging}' must be outside the synced folder '{folder}': the OneDrive client would upload files still being written.");
        }

        var keys = options.Cluster.IsShared ? options.Cluster.SharedDirectory! : dataRoot;
        foreach (var (name, path) in new[] { ("data directory", dataRoot), ("keys", keys), ("backup folder", backup.Directory) })
        {
            if (!string.IsNullOrWhiteSpace(path) && Overlap(WindowsFull(folder), WindowsFull(path)))
            {
                problems.Add($"The synced folder '{folder}' and the server's {name} ('{path}') overlap: OneDrive would upload the recovery key and the field keys. " +
                             "Give the backups a folder of their own in the OneDrive.");
            }
        }

        if (synced.SidecarRefreshMinutes is < SyncedFolderOptions.MinSidecarRefreshMinutes or > 1440)
        {
            problems.Add(string.Create(CultureInfo.InvariantCulture,
                $"{SyncedFolderOptions.Section}:SidecarRefreshMinutes is {synced.SidecarRefreshMinutes}; it must be between {SyncedFolderOptions.MinSidecarRefreshMinutes} and 1440."));
        }

        problems.AddRange(RetentionProblems(synced.Retention, SyncedFolderOptions.Section + ":Retention"));
        foreach (var (name, value, min, max) in new[]
                 {
                     ("CloudConfirmHours", synced.CloudConfirmHours, 1, 168), ("CloudConfirmBatch", synced.CloudConfirmBatch, 1, 100_000),
                     ("LabCopyStaleHours", synced.LabCopyStaleHours, 1, 720), ("CloudRecycleDays", synced.CloudRecycleDays, 0, 3650),
                 })
        {
            if (value < min || value > max)
            {
                problems.Add(string.Create(CultureInfo.InvariantCulture, $"{SyncedFolderOptions.Section}:{name} is {value}; it must be between {min} and {max}."));
            }
        }

        if (!string.IsNullOrWhiteSpace(synced.CloudPath))
        {
            if (CloudPathProblem(synced.CloudPath) is { } path)
            {
                problems.Add($"{SyncedFolderOptions.Section}:CloudPath is '{synced.CloudPath}': {path}");
            }

            if (!options.DocumentCopy.UsesGraph)
            {
                problems.Add($"{SyncedFolderOptions.Section}:CloudPath is set, but HC360 has no app registration to ask Microsoft Graph with: set up the document copy " +
                             "(Enable-HC360DocumentCopy.ps1), or clear CloudPath and rely on the lab PC's witness.");
            }

            if (string.IsNullOrWhiteSpace(synced.CloudDriveId ?? options.DocumentCopy.DriveId))
            {
                problems.Add($"{SyncedFolderOptions.Section}:CloudPath is set, but no drive is: set {SyncedFolderOptions.Section}:CloudDriveId to the OneDrive's drive ID (b!…).");
            }
        }

        return problems;
    }

    /// <summary>The problems with a retention's counts, each a sentence.</summary>
    internal static IEnumerable<string> RetentionProblems(BackupRetentionOptions retention, string section)
    {
        if (retention.Daily is < 1 or > BackupRetentionOptions.MaxDaily)
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"{section}:Daily is {retention.Daily}; it must be between 1 and {BackupRetentionOptions.MaxDaily}.");
        }

        if (retention.Weekly is < 0 or > BackupRetentionOptions.MaxWeekly)
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"{section}:Weekly is {retention.Weekly}; it must be between 0 and {BackupRetentionOptions.MaxWeekly}.");
        }

        if (retention.Monthly is < 0 or > BackupRetentionOptions.MaxMonthly)
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"{section}:Monthly is {retention.Monthly}; it must be between 0 and {BackupRetentionOptions.MaxMonthly}.");
        }
    }

    /// <summary>Why a path in the OneDrive is not one Microsoft Graph can be asked about, or null.</summary>
    internal static string? CloudPathProblem(string path)
    {
        var segments = path.Trim('/').Split('/');
        return segments.Any(s => s.Length == 0 || s.Trim() != s || s is "." or ".." || s.Any(c => char.IsControl(c) || "\\:*?\"<>|#%".Contains(c, StringComparison.Ordinal)))
            ? "it must be a path of folder names separated by /, with none empty and none holding \\ : * ? \" < > | # %."
            : null;
    }

    /// <summary>
    /// Writes <paramref name="content"/> to <paramref name="target"/> in a synced folder: in full in
    /// <paramref name="staging"/>, flushed to the disk, then moved into place by a rename. With <paramref name="replace"/>
    /// a file already at <paramref name="target"/> is replaced whole; without it, one there is left as it is
    /// (<see cref="IOException"/>).
    /// </summary>
    public static void Place(string staging, string target, ReadOnlySpan<byte> content, bool replace)
    {
        var temp = StagingPath(staging, target);
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(content);
                file.Flush(flushToDisk: true);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(temp, target, overwrite: replace);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>Copies <paramref name="source"/> to <paramref name="target"/> in a synced folder, as <see cref="Place"/> writes.</summary>
    public static void PlaceFile(string staging, string source, string target, bool replace)
    {
        var temp = StagingPath(staging, target);
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                input.CopyTo(output, 1 << 20);
                output.Flush(flushToDisk: true);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(temp, target, overwrite: replace);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <inheritdoc cref="PlaceFile"/>
    public static async Task PlaceAsync(string staging, string source, string target, bool replace, CancellationToken ct)
    {
        var temp = StagingPath(staging, target);
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous))
            {
                await input.CopyToAsync(output, 1 << 20, ct);
                output.Flush(flushToDisk: true);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(temp, target, overwrite: replace);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>A new file's path in <paramref name="staging"/> for <paramref name="target"/>: its name, a random part and <see cref="StagingExtension"/>.</summary>
    internal static string StagingPath(string staging, string target)
    {
        Directory.CreateDirectory(staging);
        return Path.Combine(staging, $"{Path.GetFileName(target)}.{Guid.NewGuid():N}{StagingExtension}");
    }

    /// <summary>Whether one of two full paths is the other or inside it.</summary>
    internal static bool Overlap(string a, string b) => IsSameOrInside(a, b) || IsSameOrInside(b, a);

    /// <summary>Whether full path <paramref name="path"/> is <paramref name="folder"/> or inside it, ignoring case and the separator used.</summary>
    internal static bool IsSameOrInside(string path, string folder)
    {
        static string Norm(string p) => p.Replace('/', '\\').TrimEnd('\\');
        var p = Norm(path);
        var f = Norm(folder);
        return p.Length > 0 && f.Length > 0
               && (string.Equals(p, f, StringComparison.OrdinalIgnoreCase) || p.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A Windows path made comparable: environment variables expanded, <c>.</c> and <c>..</c> resolved by name.</summary>
    private static string WindowsFull(string path)
    {
        var parts = new List<string>();
        foreach (var part in Environment.ExpandEnvironmentVariables(path.Trim()).Replace('/', '\\').Split('\\'))
        {
            if (part == "..")
            {
                if (parts.Count > 1)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            else if (part.Length > 0 && part != ".")
            {
                parts.Add(part);
            }
        }

        return (path.TrimStart().StartsWith(@"\\", StringComparison.Ordinal) ? @"\\" : string.Empty) + string.Join('\\', parts);
    }
}
