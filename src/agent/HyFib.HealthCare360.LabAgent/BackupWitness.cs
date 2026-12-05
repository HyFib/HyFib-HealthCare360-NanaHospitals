using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.LabAgent;

/// <summary>
/// The backup witness's settings (SRS BKS-04), in <c>backup-witness.json</c> beside agent.json, which
/// Install-HC360LabAgent.ps1 writes through <c>HC360LabAgent.exe witness</c> (<see cref="WitnessCommand"/>): this PC's copy of
/// the backups' synced folder, the vault outside OneDrive where the backups found whole are kept, and its quota. Kept apart
/// from agent.json, so enrolling the agent again keeps them, and setting them does not restart the analysers' relays.
/// </summary>
internal sealed class BackupWitnessSettings
{
    public const string FileName = "backup-witness.json";
    public const int DefaultQuotaGb = 120;
    public const int MaxQuotaGb = 100_000;
    public const int DefaultEveryMinutes = 60;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>
    /// This PC's copy of the synced folder, kept by the OneDrive client here with the account the server's backups go to
    /// (<c>C:\Users\…\OneDrive - …\HC360-Backups</c>), set to "Always keep on this device".
    /// </summary>
    public string? SyncedFolder { get; set; }

    /// <summary>Where the backups found whole are kept, outside OneDrive: a deletion or an encryption OneDrive brings over does not reach it.</summary>
    public string? VaultDirectory { get; set; }

    public int VaultQuotaGb { get; set; } = DefaultQuotaGb;

    /// <summary>
    /// This PC syncs only the backups' <c>db\</c> (OneDrive › Settings › Account › Choose folders), for a disk smaller than
    /// the documents: the backups' own files are checked and kept, their documents neither.
    /// </summary>
    public bool DatabaseOnly { get; set; }

    /// <summary>How often the witness looks, in minutes.</summary>
    public int EveryMinutes { get; set; } = DefaultEveryMinutes;

    [JsonIgnore]
    public long QuotaBytes => (long)Math.Clamp(VaultQuotaGb, 1, MaxQuotaGb) << 30;

    /// <summary>What is wrong with the settings, as a sentence; null when nothing is.</summary>
    public string? Problem()
    {
        if (!IsFullLocalPath(SyncedFolder))
        {
            return "The backup witness has no synced folder: give this PC's copy of the backups' OneDrive folder as a full path on this PC (-BackupSyncedFolder).";
        }

        if (!IsFullLocalPath(VaultDirectory))
        {
            return "The backup witness has no vault: give a folder outside OneDrive as a full path on this PC (-BackupVaultDir).";
        }

        var synced = Normal(SyncedFolder!);
        var vault = Normal(VaultDirectory!);
        if (Within(vault, synced) || Within(synced, vault))
        {
            return $"The vault {vault} and the synced folder {synced} must not be one inside the other: OneDrive would bring a deletion or an encryption into the vault.";
        }

        if (vault.Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase)))
        {
            return $"The vault {vault} is in a OneDrive folder: give a folder OneDrive does not sync, such as D:\\HC360-Vault (-BackupVaultDir).";
        }

        if (VaultQuotaGb is < 1 or > MaxQuotaGb)
        {
            return string.Create(CultureInfo.InvariantCulture, $"The vault's quota is in GB, from 1 to {MaxQuotaGb} (-BackupVaultQuotaGb).");
        }

        return EveryMinutes is < 15 or > 1440 ? "The backup witness looks every 15 to 1440 minutes." : null;
    }

    /// <summary>The settings saved at <paramref name="path"/>; null when the witness is not set up. Settings that cannot be read are none (<see cref="Problem"/> says so).</summary>
    public static BackupWitnessSettings? Load(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<BackupWitnessSettings>(File.ReadAllBytes(path), Json) ?? new BackupWitnessSettings();
        }
        catch (JsonException)
        {
            return new BackupWitnessSettings();
        }
    }

    /// <summary>Written to a temporary file first, so a power cut never leaves half the settings.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(this, Json));
        File.Move(temporary, path, overwrite: true);
    }

    internal static string Normal(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));

    internal static bool Within(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static bool IsFullLocalPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path.Trim()) && !path.Trim().StartsWith(@"\\", StringComparison.Ordinal);
}

/// <summary>A file a backup's manifest names: its path from the synced folder's top, with <c>/</c>, its size and its SHA-256.</summary>
internal sealed record WitnessFile(string Path, long Size, string Sha256);

/// <summary>
/// A backup's manifest as the server writes it in <c>db\manifests\</c> (the server's BackupSetManifest, format 1; what the
/// witness does not use, such as the QuickXorHashes, is not read). A test checks the agent reads what the server writes.
/// </summary>
internal sealed record WitnessManifest(int Format, string BackupId, DateTimeOffset StartedAt, IReadOnlyList<WitnessFile> Files,
    IReadOnlyList<WitnessFile> DocumentLists, int Documents);

/// <summary>A list of documents a manifest names, in <c>files\lists\</c>.</summary>
internal sealed record WitnessDocumentList(int Format, IReadOnlyList<WitnessFile> Files);

/// <summary><c>db\latest.json</c>: the newest backup whose manifest is written, the manifest's path and its SHA-256.</summary>
internal sealed record WitnessLatest(int Format, string BackupId, string Manifest, string ManifestSha256);

/// <summary>Reads what the server writes in the synced folder, refusing anything not in the shape it writes.</summary>
internal static partial class WitnessFormat
{
    public const int Format = 1;
    public const string DbFolder = "db";
    public const string ManifestsFolder = "manifests";
    public const string ManifestExtension = ".manifest.json";
    public const string LatestFileName = "latest.json";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static WitnessManifest? Manifest(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize<WitnessManifest>(bytes, Json);
            return manifest is { Format: Format, Files: not null, DocumentLists: not null, Documents: >= 0 } && IsBackupId(manifest.BackupId)
                   && manifest.Files.Concat(manifest.DocumentLists).All(Valid)
                ? manifest with { Files = [.. manifest.Files.Select(Lower)], DocumentLists = [.. manifest.DocumentLists.Select(Lower)] }
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static WitnessDocumentList? List(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var list = JsonSerializer.Deserialize<WitnessDocumentList>(bytes, Json);
            return list is { Format: Format, Files: not null } && list.Files.All(Valid) ? list with { Files = [.. list.Files.Select(Lower)] } : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static WitnessLatest? Latest(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var latest = JsonSerializer.Deserialize<WitnessLatest>(bytes, Json);
            return latest is { Format: Format, Manifest: not null } && IsBackupId(latest.BackupId) && IsSha256(latest.ManifestSha256)
                   && FullPath("r", latest.Manifest) is not null
                ? latest with { ManifestSha256 = latest.ManifestSha256.ToLowerInvariant() }
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A backup's id as the server names backups: <c>hc360-yyyyMMdd-HHmmss-scheduled</c> (or manual, premigration).</summary>
    public static bool IsBackupId(string? id) => id is not null && BackupIdPattern().IsMatch(id);

    public static bool IsSha256(string? text) => text is not null && Sha256Pattern().IsMatch(text);

    /// <summary>The full path under <paramref name="root"/> of a path a manifest names; null when it would leave the folder.</summary>
    public static string? FullPath(string root, string relative)
    {
        if (string.IsNullOrEmpty(relative) || relative.Contains('\\', StringComparison.Ordinal) || relative.Contains(':', StringComparison.Ordinal)
            || relative.StartsWith('/') || relative.Split('/').Any(part => part is "" or "." or ".."))
        {
            return null;
        }

        return Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    private static bool Valid(WitnessFile? file) => file is { Path: not null, Size: >= 0 } && FullPath("r", file.Path) is not null && IsSha256(file.Sha256);

    private static WitnessFile Lower(WitnessFile file) => file with { Sha256 = file.Sha256.ToLowerInvariant() };

    [GeneratedRegex("^hc360-[0-9]{8}-[0-9]{6}-(scheduled|manual|premigration)$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BackupIdPattern();

    [GeneratedRegex("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Sha256Pattern();
}

/// <summary>
/// What the witness asks of this PC's disk beyond reading folders. Behind an interface because whether a file is
/// online-only is Windows' own attribute of a OneDrive placeholder, which the tests stand in for.
/// </summary>
internal interface IWitnessFiles
{
    /// <summary>
    /// Whether the file is online-only (OneDrive Files On-Demand): its content is not on this PC, and reading it would make
    /// OneDrive download it. The witness never reads one: it reports it as not downloaded.
    /// </summary>
    bool IsOnlineOnly(string path);

    /// <summary>The file's content, read from the start.</summary>
    Stream OpenRead(string path);

    /// <summary>The bytes free on the disk of <paramref name="directory"/>.</summary>
    long FreeBytes(string directory);
}

/// <summary>This PC's disk, with OneDrive's placeholders told by their attributes.</summary>
internal sealed class OneDriveWitnessFiles : IWitnessFiles
{
    // FILE_ATTRIBUTE_OFFLINE, FILE_ATTRIBUTE_RECALL_ON_OPEN and FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS: a placeholder whose
    // content is in the cloud. Reading the attributes downloads nothing.
    private const FileAttributes OnlineOnly = (FileAttributes)(0x1000 | 0x40000 | 0x400000);

    public bool IsOnlineOnly(string path) => (File.GetAttributes(path) & OnlineOnly) != 0;

    public Stream OpenRead(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 20, FileOptions.SequentialScan | FileOptions.Asynchronous);

    public long FreeBytes(string directory) => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))!).AvailableFreeSpace;
}

/// <summary>
/// The SHA-256 of each file the witness read and the vault does not hold yet, by its path, size and time of last change,
/// kept in the vault: a file unchanged is not read again while its backup waits for the rest of its files, and one
/// OneDrive changed (a new version, an encryption) is. Only the files read in a pass are kept for the next.
/// </summary>
internal sealed class WitnessHashCache
{
    private readonly Dictionary<string, Entry> _entries;
    private readonly Dictionary<string, Entry> _used = new(StringComparer.Ordinal);

    private WitnessHashCache(Dictionary<string, Entry> entries) => _entries = entries;

    public static WitnessHashCache Load(string path)
    {
        try
        {
            return new WitnessHashCache(File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllBytes(path), WitnessFormat.Json) ?? new(StringComparer.Ordinal)
                : new(StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Read the files again: only time is lost.
            return new WitnessHashCache(new(StringComparer.Ordinal));
        }
    }

    public string? Get(string relative, FileInfo info) =>
        _entries.TryGetValue(relative, out var entry) && entry is not null && entry.Size == info.Length && entry.Modified == info.LastWriteTimeUtc.Ticks
            ? Use(relative, entry).Sha256
            : null;

    public void Put(string relative, FileInfo info, string sha256) => Use(relative, new Entry(info.Length, info.LastWriteTimeUtc.Ticks, sha256));

    /// <summary>Saves the files used in this pass, written whole.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(_used, WitnessFormat.Json));
        File.Move(temporary, path, overwrite: true);
    }

    private Entry Use(string relative, Entry entry)
    {
        _entries[relative] = entry;
        _used[relative] = entry;
        return entry;
    }

    internal sealed record Entry(long Size, long Modified, string Sha256);
}

/// <summary>What one pass of the witness found, and what the vault holds after it.</summary>
/// <param name="VerifiedBackupId">The newest backup the vault holds whole, which it verified as it copied it in.</param>
/// <param name="VerifiedAt">When it did.</param>
/// <param name="NotDownloaded">The files the witness needed that are online-only on this PC.</param>
internal sealed record WitnessPass(
    bool DatabaseOnly,
    string? NewestBackupId,
    string? VerifiedBackupId,
    string? VerifiedManifestSha256,
    DateTimeOffset? VerifiedAt,
    int FilesVerified,
    long BytesVerified,
    int NotDownloaded,
    IReadOnlyList<string> Problems,
    long VaultBytes,
    long VaultQuotaBytes,
    int VaultSets)
{
    /// <summary>A pass that could not look: <paramref name="problem"/> says why.</summary>
    public static WitnessPass Unchecked(BackupWitnessSettings settings, string problem)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new WitnessPass(settings.DatabaseOnly, null, null, null, null, 0, 0, 0, [problem], 0, settings.QuotaBytes, 0);
    }

    /// <summary>
    /// The report the server takes (<see cref="AgentProtocol.BackupWitnessPath"/>): at most
    /// <see cref="BackupWitnessReport.MaxProblems"/> problems of <see cref="BackupWitnessReport.MaxProblemLength"/> characters.
    /// </summary>
    public BackupWitnessReport ToReport(string? agentVersion) =>
        new(DatabaseOnly, NewestBackupId, VerifiedBackupId, VerifiedManifestSha256, VerifiedAt, FilesVerified, BytesVerified, NotDownloaded,
            [.. Problems.Select(p => p.Trim()).Where(p => p.Length > 0).Take(BackupWitnessReport.MaxProblems)
                .Select(p => p.Length > BackupWitnessReport.MaxProblemLength ? p[..(BackupWitnessReport.MaxProblemLength - 1)] + "…" : p)],
            VaultBytes, VaultQuotaBytes, VaultSets,
            agentVersion is { Length: > BackupWitnessReport.MaxVersionLength } ? agentVersion[..BackupWitnessReport.MaxVersionLength] : agentVersion);
}

/// <summary>
/// The lab PC's backup witness (SRS BKS-04). The server copies each backup into a folder the OneDrive client syncs and
/// writes its manifest there last; OneDrive brings the folder to this PC with the same account. Each pass:
/// <list type="number">
/// <item>reads <c>db\latest.json</c> and the manifests in <c>db\manifests\</c>, newest first;</item>
/// <item>finds the newest backup whole: every file its manifest names is either in the vault already, as it was checked
/// when copied in, or on this PC of its size and SHA-256 (each read once while unchanged, <see cref="WitnessHashCache"/>);
/// the manifest <c>latest.json</c> names must be the one in the folder. A file online-only (Files On-Demand) is never read,
/// which would download it: it is reported as not downloaded, and the folder must be set to "Always keep on this device".
/// With <see cref="BackupWitnessSettings.DatabaseOnly"/> only the backup's own files under <c>db/</c> are needed;</item>
/// <item>copies that backup into the vault outside OneDrive (<see cref="BackupVault"/>), each file it lacks checked again
/// as it is copied, the oldest backups going first when the quota needs room, never the newest the vault holds;</item>
/// <item>keeps the newest backups in the vault within its quota, none made longer ago than the server keeps its own, as
/// its answer to the last report said (<see cref="BackupVault.KeepDays"/>, SRS BKS-07), the newest aside; and reports the
/// newest it holds whole.</item>
/// </list>
/// Sync is not backup: OneDrive brings a deletion, a file cut short or one ransomware encrypted on the server to this PC as
/// faithfully as a backup. The witness tells them from a whole backup, and the vault keeps what it found whole.
/// </summary>
internal sealed class BackupWitness(IWitnessFiles files, TimeProvider time, ILogger logger)
{
    /// <summary>The space left free on the vault's disk beyond what a backup copied in needs.</summary>
    public const long FreeMargin = 1L << 30;

    public async Task<WitnessPass> RunAsync(BackupWitnessSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Problem() is { } wrong)
        {
            return WitnessPass.Unchecked(settings, wrong);
        }

        var root = BackupWitnessSettings.Normal(settings.SyncedFolder!);
        var vault = BackupVault.Open(BackupWitnessSettings.Normal(settings.VaultDirectory!));
        var problems = new List<string>();
        var onlineOnly = new HashSet<string>(StringComparer.Ordinal);
        string? newest = null;
        Found? whole = null;
        if (!Directory.Exists(root))
        {
            problems.Add($"The synced folder {root} is not on this PC: check that OneDrive is signed in here with the account the server's backups go to, and syncs the backups' folder.");
        }
        else
        {
            var cache = WitnessHashCache.Load(vault.CachePath);
            var (latest, candidates) = await ReadManifestsAsync(root, onlineOnly, problems, ct);
            newest = latest?.BackupId ?? candidates.FirstOrDefault()?.Manifest.BackupId;
            foreach (var candidate in candidates)
            {
                if (latest is not null && candidate.Manifest.BackupId == latest.BackupId && candidate.Sha256 != latest.ManifestSha256)
                {
                    problems.Add($"{candidate.Path} is not the manifest {WitnessFormat.DbFolder}/{WitnessFormat.LatestFileName} names: it is not trusted.");
                    continue;
                }

                var found = await CheckAsync(root, vault, candidate, settings.DatabaseOnly, cache, onlineOnly, ct);
                if (found.Problem is null)
                {
                    whole = found;
                    break;
                }

                problems.Add(found.Problem);
            }

            try
            {
                cache.Save(vault.CachePath);
                await KeepSidecarsAsync(root, vault, onlineOnly, problems, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"The vault {vault.Root} cannot be written: {ex.Message}");
            }
        }

        if (whole is not null && !vault.Holds(whole.BackupId, whole.ManifestSha256))
        {
            await StoreAsync(root, vault, whole, settings, problems, ct);
        }

        var kept = vault.Retain(settings.QuotaBytes, NotBefore(vault));
        if (kept.Count == 1 && kept[0].Bytes > settings.QuotaBytes)
        {
            problems.Add($"The vault holds only backup {kept[0].BackupId}, larger than its quota ({Gb(settings.QuotaBytes)}): raise the quota (-BackupVaultQuotaGb).");
        }

        VaultSet? held = null;
        foreach (var set in kept)
        {
            if (vault.Damage(set) is { } damage)
            {
                problems.Add($"The vault's copy of backup {set.BackupId} is damaged ({damage}): it is copied again while the synced folder has it.");
                continue;
            }

            held = set;
            break;
        }

        return new WitnessPass(settings.DatabaseOnly, newest, held?.BackupId, held?.ManifestSha256, held?.StoredAt, held?.Files.Count ?? 0, held?.Bytes ?? 0,
            onlineOnly.Count, problems, vault.Bytes, settings.QuotaBytes, kept.Count);
    }

    /// <summary>
    /// Keeps in the vault the newest erasure ledger's copy and number series' high-water mark the server keeps beside the
    /// backups (<see cref="BackupVault.KeepSidecar"/>): a restore from the vault reads them beside the backup file.
    /// </summary>
    private async Task KeepSidecarsAsync(string root, BackupVault vault, HashSet<string> onlineOnly, List<string> problems, CancellationToken ct)
    {
        foreach (var name in new[] { BackupVault.ErasureLedgerFileName, BackupVault.HighWaterMarkFileName })
        {
            var path = Path.Combine(root, WitnessFormat.DbFolder, name);
            if (!File.Exists(path))
            {
                continue;
            }

            if (files.IsOnlineOnly(path))
            {
                onlineOnly.Add($"{WitnessFormat.DbFolder}/{name}");
            }
            else if (vault.KeepSidecar(name, await ReadAsync(path, ct)) is { } problem)
            {
                problems.Add(problem);
            }
        }
    }

    /// <summary><c>latest.json</c>, and the manifests that can be read, newest first.</summary>
    private async Task<(WitnessLatest? Latest, List<Candidate> Candidates)> ReadManifestsAsync(string root, HashSet<string> onlineOnly, List<string> problems,
        CancellationToken ct)
    {
        WitnessLatest? latest = null;
        const string latestRelative = WitnessFormat.DbFolder + "/" + WitnessFormat.LatestFileName;
        var latestPath = WitnessFormat.FullPath(root, latestRelative)!;
        if (!File.Exists(latestPath))
        {
            problems.Add($"{latestRelative} is not on this PC yet: OneDrive has not brought a backup's manifest here.");
        }
        else if (files.IsOnlineOnly(latestPath))
        {
            onlineOnly.Add(latestRelative);
        }
        else if ((latest = WitnessFormat.Latest(await ReadAsync(latestPath, ct))) is null)
        {
            problems.Add($"{latestRelative} is not one this agent reads.");
        }

        var candidates = new List<Candidate>();
        var folder = Path.Combine(root, WitnessFormat.DbFolder, WitnessFormat.ManifestsFolder);
        foreach (var path in Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*" + WitnessFormat.ManifestExtension) : [])
        {
            var relative = $"{WitnessFormat.DbFolder}/{WitnessFormat.ManifestsFolder}/{Path.GetFileName(path)}";
            if (files.IsOnlineOnly(path))
            {
                onlineOnly.Add(relative);
                continue;
            }

            var bytes = await ReadAsync(path, ct);
            var manifest = WitnessFormat.Manifest(bytes);
            if (manifest is null || manifest.BackupId + WitnessFormat.ManifestExtension != Path.GetFileName(path))
            {
                problems.Add($"{relative} is not a manifest this agent reads.");
                continue;
            }

            candidates.Add(new Candidate(manifest, relative, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes))));
        }

        return (latest, [.. candidates.OrderByDescending(c => c.Manifest.StartedAt)]);
    }

    /// <summary>Whether every file <paramref name="candidate"/> needs is in the vault, or on this PC of its size and SHA-256.</summary>
    private async Task<Found> CheckAsync(string root, BackupVault vault, Candidate candidate, bool databaseOnly, WitnessHashCache cache, HashSet<string> onlineOnly,
        CancellationToken ct)
    {
        var manifest = candidate.Manifest;
        var missing = new List<string>();
        var changed = new List<string>();
        var unreadable = new List<string>();
        var placeholders = 0;

        // The manifest was read and hashed just now.
        var needed = new List<VaultEntry> { new(candidate.Path, candidate.Size, candidate.Sha256) };

        async Task<bool> CheckFileAsync(WitnessFile file)
        {
            ct.ThrowIfCancellationRequested();
            if (vault.Has(file.Sha256, file.Size))
            {
                needed.Add(new VaultEntry(file.Path, file.Size, file.Sha256));
                return true;
            }

            var path = WitnessFormat.FullPath(root, file.Path)!;
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                missing.Add(file.Path);
                return false;
            }

            if (files.IsOnlineOnly(path))
            {
                onlineOnly.Add(file.Path);
                placeholders++;
                return false;
            }

            if (info.Length != file.Size || (cache.Get(file.Path, info) ?? await HashAsync(path, file.Path, info, cache, ct)) != file.Sha256)
            {
                changed.Add(file.Path);
                return false;
            }

            needed.Add(new VaultEntry(file.Path, file.Size, file.Sha256));
            return true;
        }

        foreach (var file in manifest.Files)
        {
            await CheckFileAsync(file);
        }

        var total = 1 + manifest.Files.Count;
        if (!databaseOnly)
        {
            total += manifest.DocumentLists.Count + manifest.Documents;
            var documents = 0;
            foreach (var entry in manifest.DocumentLists)
            {
                if (!await CheckFileAsync(entry))
                {
                    continue;
                }

                // A list the vault holds is read from the vault: its copy here may be online-only or gone.
                var path = vault.Has(entry.Sha256, entry.Size) ? vault.ObjectPath(entry.Sha256) : WitnessFormat.FullPath(root, entry.Path)!;
                if (WitnessFormat.List(await ReadAsync(path, ct)) is not { } list)
                {
                    unreadable.Add(entry.Path);
                    continue;
                }

                foreach (var document in list.Files)
                {
                    await CheckFileAsync(document);
                    documents++;
                }
            }

            if (missing.Count + changed.Count + unreadable.Count + placeholders == 0 && documents != manifest.Documents)
            {
                return new Found(manifest.BackupId, manifest.StartedAt, candidate.Sha256, needed,
                    string.Create(CultureInfo.InvariantCulture, $"Backup {manifest.BackupId}'s lists name {documents} documents, not the {manifest.Documents} it needs."));
            }
        }

        return new Found(manifest.BackupId, manifest.StartedAt, candidate.Sha256, needed, Describe(manifest.BackupId, total, missing, placeholders, changed, unreadable));
    }

    private async Task<string> HashAsync(string path, string relative, FileInfo info, WitnessHashCache cache, CancellationToken ct)
    {
        string sha256;
        await using (var stream = files.OpenRead(path))
        {
            sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
        }

        cache.Put(relative, info, sha256);
        return sha256;
    }

    private async Task<byte[]> ReadAsync(string path, CancellationToken ct)
    {
        await using var stream = files.OpenRead(path);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }

    private static string? Describe(string backupId, int total, List<string> missing, int placeholders, List<string> changed, List<string> unreadable)
    {
        var parts = new List<string>();
        if (missing.Count > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{missing.Count} of its {total} files are not here yet (the first, {missing[0]})"));
        }

        if (placeholders > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{placeholders} are online-only (set the folder to \"Always keep on this device\")"));
        }

        if (changed.Count > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{changed.Count} differ from what the server wrote (the first, {changed[0]})"));
        }

        if (unreadable.Count > 0)
        {
            parts.Add($"{unreadable[0]} is not a list of documents this agent reads");
        }

        return parts.Count == 0 ? null : $"Backup {backupId} is not whole on this PC: {string.Join("; ", parts)}.";
    }

    /// <summary>The oldest a backup in the vault may have been made, by the days the server last said (<see cref="BackupVault.KeepDays"/>); null when it has not said.</summary>
    private DateTimeOffset? NotBefore(BackupVault vault) => vault.KeepDays() is { } days ? time.GetUtcNow().AddDays(-days) : null;

    /// <summary>
    /// Copies <paramref name="whole"/> into the vault: room within the quota first, the oldest backups the vault holds going
    /// while it lacks it (never the newest it holds), then each file it lacks, checked again as it is copied, then its set.
    /// A backup larger than the quota, or than the disk has room for, is not copied, and the problem says so.
    /// </summary>
    private async Task StoreAsync(string root, BackupVault vault, Found whole, BackupWitnessSettings settings, List<string> problems, CancellationToken ct)
    {
        var set = new VaultSet(WitnessFormat.Format, whole.BackupId, whole.StartedAt, whole.ManifestSha256, settings.DatabaseOnly, time.GetUtcNow(), whole.Files);
        if (set.Bytes > settings.QuotaBytes)
        {
            problems.Add($"The vault's quota, {Gb(settings.QuotaBytes)}, cannot hold backup {set.BackupId} ({Gb(set.Bytes)}): raise it (-BackupVaultQuotaGb), " +
                         "or have this PC sync and keep only the backups' db folder (-BackupDatabaseOnly).");
            return;
        }

        vault.MakeRoom(set, settings.QuotaBytes, NotBefore(vault));
        var lacking = set.Files.DistinctBy(f => f.Sha256).Where(f => !vault.Has(f.Sha256, f.Size)).ToList();
        var need = lacking.Sum(f => f.Size);
        var free = files.FreeBytes(vault.Root);
        if (need + FreeMargin > free)
        {
            problems.Add($"The vault's disk has {Gb(free)} free; backup {set.BackupId} needs {Gb(need)} more, and 1 GB to spare.");
            return;
        }

        foreach (var file in lacking)
        {
            ct.ThrowIfCancellationRequested();
            var path = WitnessFormat.FullPath(root, file.Path)!;
            bool added;
            try
            {
                await using var source = files.OpenRead(path);
                added = await vault.AddAsync(source, file.Sha256, file.Size, ct);
            }
            catch (FileNotFoundException)
            {
                added = false;
            }

            if (!added)
            {
                problems.Add($"{file.Path} changed while it was copied into the vault: backup {set.BackupId} is copied on the next pass.");
                return;
            }
        }

        vault.Save(set);
        logger.LogInformation("Backup {Backup} is whole on this PC and kept in the vault", set.BackupId);
    }

    internal static string Gb(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 30):0.0} GB");

    private sealed record Candidate(WitnessManifest Manifest, string Path, long Size, string Sha256);

    private sealed record Found(string BackupId, DateTimeOffset StartedAt, string ManifestSha256, IReadOnlyList<VaultEntry> Files, string? Problem);
}
