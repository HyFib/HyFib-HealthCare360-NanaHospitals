using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HyFib.HealthCare360.LabAgent;

/// <summary>A file a backup in the vault needs: its path in the synced folder, its size and its SHA-256, which names its object.</summary>
internal sealed record VaultEntry(string Path, long Size, string Sha256);

/// <summary>A backup the vault holds whole: every file it needs, its manifest included, as the synced folder had them.</summary>
/// <param name="DatabaseOnly">Only the backup's own files, as a PC that syncs only <c>db\</c> keeps it: no documents.</param>
/// <param name="StoredAt">When the witness found it whole and copied it in, checking each file.</param>
internal sealed record VaultSet(int Format, string BackupId, DateTimeOffset StartedAt, string ManifestSha256, bool DatabaseOnly, DateTimeOffset StoredAt,
    IReadOnlyList<VaultEntry> Files)
{
    /// <summary>The bytes of its files, each object once.</summary>
    [JsonIgnore]
    public long Bytes => Files.DistinctBy(f => f.Sha256).Sum(f => f.Size);
}

/// <summary>
/// The backup witness's vault (SRS BKS-04), a folder outside OneDrive, so a deletion or an encryption OneDrive brings to
/// this PC does not reach it:
/// <list type="bullet">
/// <item><c>objects\ab\&lt;sha256&gt;</c>: each file once, under its SHA-256, so the documents and lists consecutive backups
/// share are kept once. Each is checked by its SHA-256 as it is copied, in <c>incoming\</c>, and moved in whole.</item>
/// <item><c>sets\&lt;backup&gt;.json</c>: each backup it holds whole (<see cref="VaultSet"/>), written after every object it
/// names.</item>
/// <item><c>sidecars\</c>: the newest erasure ledger's copy and number series' high-water mark the server keeps beside the
/// backups, which a restore reads beside the backup file (<see cref="KeepSidecar"/>).</item>
/// <item><c>keep.json</c>: how many days the server last said a backup may be kept (<see cref="SaveKeepDays"/>).</item>
/// </list>
/// The newest backups are kept within the quota, newest first, none older than the server keeps its own, and the newest it
/// holds is never removed (<see cref="Plan"/>). <see cref="RestoreAsync"/> writes one back out, laid out as the synced folder.
/// </summary>
internal sealed class BackupVault
{
    public const string SetsFolder = "sets";
    public const string ObjectsFolder = "objects";
    public const string IncomingFolder = "incoming";
    public const string SidecarsFolder = "sidecars";
    public const string CacheFileName = "hashes.json";
    public const string KeepFileName = "keep.json";

    /// <summary>The most days the server may give: it keeps its own backups at most 3,690 days (its retention's longest).</summary>
    public const int MaxKeepDays = 3_700;

    /// <summary>The erasure ledger's copy beside the backups (the server's ErasureLedgerFiles), only ever added to.</summary>
    public const string ErasureLedgerFileName = "erasure-ledger.log";

    /// <summary>The number series' high-water mark beside the backups (the server's NumberSeriesHighWaterMark), sealed by the server.</summary>
    public const string HighWaterMarkFileName = "number-series-high-water-mark.json";

    private readonly Dictionary<string, long> _objects;

    private BackupVault(string root, Dictionary<string, long> objects)
    {
        Root = root;
        _objects = objects;
    }

    public string Root { get; }

    public string CachePath => Path.Combine(Root, CacheFileName);

    /// <summary>The bytes of the objects it holds.</summary>
    public long Bytes => _objects.Values.Sum();

    private string Sets => Path.Combine(Root, SetsFolder);

    private string Sidecars => Path.Combine(Root, SidecarsFolder);

    /// <summary>The vault at <paramref name="root"/>, made when it is not there, with the objects it holds.</summary>
    public static BackupVault Open(string root)
    {
        Directory.CreateDirectory(root);
        var objects = new Dictionary<string, long>(StringComparer.Ordinal);
        var folder = new DirectoryInfo(Path.Combine(root, ObjectsFolder));
        if (folder.Exists)
        {
            foreach (var file in folder.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                if (WitnessFormat.IsSha256(file.Name) && string.Equals(file.Directory?.Name, file.Name[..2], StringComparison.Ordinal))
                {
                    objects[file.Name] = file.Length;
                }
            }
        }

        return new BackupVault(root, objects);
    }

    public string ObjectPath(string sha256) => Path.Combine(Root, ObjectsFolder, sha256[..2], sha256);

    /// <summary>Whether the vault holds the object <paramref name="sha256"/>, of <paramref name="size"/> bytes.</summary>
    public bool Has(string sha256, long size) => _objects.TryGetValue(sha256, out var held) && held == size;

    /// <summary>The backups the vault holds, newest first; a set that cannot be read is none.</summary>
    public IReadOnlyList<VaultSet> ReadSets()
    {
        if (!Directory.Exists(Sets))
        {
            return [];
        }

        var sets = new List<VaultSet>();
        foreach (var file in Directory.EnumerateFiles(Sets, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<VaultSet>(File.ReadAllBytes(file), WitnessFormat.Json) is { Format: WitnessFormat.Format, Files: not null } set
                    && WitnessFormat.IsBackupId(set.BackupId) && Path.GetFileNameWithoutExtension(file) == set.BackupId && WitnessFormat.IsSha256(set.ManifestSha256)
                    && set.Files.All(f => f is { Path: not null, Size: >= 0 } && WitnessFormat.FullPath("r", f.Path) is not null && WitnessFormat.IsSha256(f.Sha256)))
                {
                    sets.Add(set);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Not one of the vault's sets: removed with the rest.
            }
        }

        return [.. sets.OrderByDescending(s => s.StartedAt)];
    }

    /// <summary>Whether the vault holds <paramref name="backupId"/> whole, as the manifest <paramref name="manifestSha256"/> describes it.</summary>
    public bool Holds(string backupId, string manifestSha256) =>
        ReadSets().Any(s => s.BackupId == backupId && s.ManifestSha256 == manifestSha256 && Damage(s) is null);

    /// <summary>What is wrong with the vault's copy of <paramref name="set"/>: the first file whose object is missing or of another size; null when none is.</summary>
    public string? Damage(VaultSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return set.Files.FirstOrDefault(f => !Has(f.Sha256, f.Size)) is { } bad ? $"{bad.Path} is not in it whole" : null;
    }

    /// <summary>Copies <paramref name="source"/> in as the object <paramref name="sha256"/>, checking it as it goes; false when what was read is not that.</summary>
    public async Task<bool> AddAsync(Stream source, string sha256, long size, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        var temporary = Incoming();
        try
        {
            if (!await CopyCheckedAsync(source, temporary, sha256, size, ct))
            {
                return false;
            }

            var path = ObjectPath(sha256);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Move(temporary, path, overwrite: true);
            _objects[sha256] = size;
            return true;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>Writes the set of a backup whose every object is in the vault, whole.</summary>
    public void Save(VaultSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        Directory.CreateDirectory(Sets);
        var temporary = Path.Combine(Sets, set.BackupId + ".tmp");
        File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(set, WitnessFormat.Json));
        File.Move(temporary, Path.Combine(Sets, set.BackupId + ".json"), overwrite: true);
    }

    /// <summary>
    /// Records how many days the server says a backup may be kept, counted from when it was made: the days it keeps its own
    /// (SRS BKS-07), so the vault keeps none longer than the privacy notice counts. Replaced whole, as each report's answer.
    /// </summary>
    public static void SaveKeepDays(string root, int days)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(days, MaxKeepDays);
        Directory.CreateDirectory(root);
        var temporary = Path.Combine(root, KeepFileName + ".tmp");
        File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new KeepFile(days), WitnessFormat.Json));
        File.Move(temporary, Path.Combine(root, KeepFileName), overwrite: true);
    }

    /// <summary>The days the server last said a backup may be kept (<see cref="SaveKeepDays"/>); null when it has not said, or the file does not read.</summary>
    public int? KeepDays()
    {
        try
        {
            return JsonSerializer.Deserialize<KeepFile>(File.ReadAllBytes(Path.Combine(Root, KeepFileName)), WitnessFormat.Json) is { Days: >= 1 and <= MaxKeepDays } keep
                ? keep.Days
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The newest of <paramref name="sets"/> that fit <paramref name="quota"/> together, each object counted once, newest
    /// first: the newest always, then each older one while they all fit and it was made at <paramref name="notBefore"/> or
    /// later, stopping at the first that does not.
    /// </summary>
    public static IReadOnlyList<VaultSet> Plan(IEnumerable<VaultSet> sets, long quota, DateTimeOffset? notBefore = null)
    {
        var kept = new List<VaultSet>();
        var objects = new HashSet<string>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (var set in sets.OrderByDescending(s => s.StartedAt))
        {
            var extra = set.Files.DistinctBy(f => f.Sha256).Where(f => !objects.Contains(f.Sha256)).ToList();
            var more = extra.Sum(f => f.Size);
            if (kept.Count > 0 && (bytes + more > quota || set.StartedAt < notBefore))
            {
                break;
            }

            kept.Add(set);
            objects.UnionWith(extra.Select(f => f.Sha256));
            bytes += more;
        }

        return kept;
    }

    /// <summary>
    /// Makes room for <paramref name="set"/> within <paramref name="quota"/> before it is copied in: the oldest sets go while
    /// they and it do not fit, and those made before <paramref name="notBefore"/>, though never the newest the vault holds,
    /// which stays until the new one is whole in it.
    /// </summary>
    public void MakeRoom(VaultSet set, long quota, DateTimeOffset? notBefore = null)
    {
        ArgumentNullException.ThrowIfNull(set);
        var held = ReadSets().Where(s => s.BackupId != set.BackupId).ToList();
        var keep = Plan([set, .. held], quota, notBefore).Where(s => !ReferenceEquals(s, set)).ToList();
        if (held.Count > 0 && keep.All(s => s.BackupId != held[0].BackupId))
        {
            keep.Add(held[0]);
        }

        Prune(keep, set.Files.Select(f => f.Sha256));
    }

    /// <summary>
    /// Keeps the newest sets within <paramref name="quota"/>, none made before <paramref name="notBefore"/> but the newest
    /// (<see cref="Plan"/>), and removes the rest; the sets kept, newest first.
    /// </summary>
    public IReadOnlyList<VaultSet> Retain(long quota, DateTimeOffset? notBefore = null)
    {
        var kept = Plan(ReadSets(), quota, notBefore);
        Prune(kept);
        return kept;
    }

    /// <summary>
    /// Keeps the newest copy of a file the server keeps beside the backups, read from <paramref name="source"/> (the synced
    /// folder's <c>db\</c>): the erasure ledger's lines are added to the vault's, none ever removed, and only from a copy
    /// that is text; the high-water mark replaces the vault's when it reads as JSON (the server checks its seal). Returns a
    /// problem, or null.
    /// </summary>
    public string? KeepSidecar(string name, byte[] source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Directory.CreateDirectory(Sidecars);
        var path = Path.Combine(Sidecars, name);
        byte[] bytes;
        if (name == ErasureLedgerFileName)
        {
            string text;
            try
            {
                text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(source);
            }
            catch (DecoderFallbackException)
            {
                return $"db/{name} is not text: the vault keeps the copy it has.";
            }

            var kept = File.Exists(path) ? Lines(File.ReadAllText(path)) : [];
            var present = kept.ToHashSet(StringComparer.Ordinal);
            var added = Lines(text).Where(present.Add).ToList();
            if (added.Count == 0)
            {
                return null;
            }

            bytes = Encoding.UTF8.GetBytes(string.Concat(kept.Concat(added).Select(l => l + "\n")));
        }
        else
        {
            try
            {
                using var document = JsonDocument.Parse(source);
            }
            catch (JsonException)
            {
                return $"db/{name} does not read as JSON: the vault keeps the copy it has.";
            }

            if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(source))
            {
                return null;
            }

            bytes = source;
        }

        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, overwrite: true);
        return null;
    }

    /// <summary>
    /// Writes <paramref name="set"/> out of the vault under <paramref name="target"/>, laid out as the synced folder (the
    /// backup in <c>db\</c>, its documents in <c>files\</c>, the sidecars beside the backup), each file checked by its SHA-256
    /// as it is copied: the server's restore reads the backup there as from the synced folder. Returns what is wrong; empty
    /// when every file is whole.
    /// </summary>
    public async Task<IReadOnlyList<string>> RestoreAsync(VaultSet set, string target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(set);
        var problems = new List<string>();
        foreach (var file in set.Files.DistinctBy(f => f.Path))
        {
            ct.ThrowIfCancellationRequested();
            var path = WitnessFormat.FullPath(target, file.Path)!;
            var source = ObjectPath(file.Sha256);
            if (!File.Exists(source))
            {
                problems.Add($"{file.Path} is not in the vault.");
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".part";
            try
            {
                await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan | FileOptions.Asynchronous))
                {
                    if (!await CopyCheckedAsync(input, temporary, file.Sha256, file.Size, ct))
                    {
                        problems.Add($"{file.Path} does not hold what the vault took in: its SHA-256 differs.");
                        continue;
                    }
                }

                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        if (Directory.Exists(Sidecars))
        {
            var db = Path.Combine(target, WitnessFormat.DbFolder);
            Directory.CreateDirectory(db);
            foreach (var name in new[] { ErasureLedgerFileName, HighWaterMarkFileName }.Where(n => File.Exists(Path.Combine(Sidecars, n))))
            {
                File.Copy(Path.Combine(Sidecars, name), Path.Combine(db, name), overwrite: true);
            }
        }

        return problems;
    }

    /// <summary>Removes the sets <paramref name="keep"/> does not name, every object no kept set needs (nor <paramref name="alsoNeeded"/>), and what a copy cut short left.</summary>
    private void Prune(IReadOnlyCollection<VaultSet> keep, IEnumerable<string>? alsoNeeded = null)
    {
        var names = keep.Select(s => s.BackupId + ".json").ToHashSet(StringComparer.Ordinal);
        if (Directory.Exists(Sets))
        {
            foreach (var file in Directory.EnumerateFiles(Sets).Where(f => !names.Contains(Path.GetFileName(f))).ToList())
            {
                File.Delete(file);
            }
        }

        var needed = keep.SelectMany(s => s.Files.Select(f => f.Sha256)).Concat(alsoNeeded ?? []).ToHashSet(StringComparer.Ordinal);
        foreach (var sha256 in _objects.Keys.Where(k => !needed.Contains(k)).ToList())
        {
            File.Delete(ObjectPath(sha256));
            _objects.Remove(sha256);
        }

        var incoming = Path.Combine(Root, IncomingFolder);
        if (Directory.Exists(incoming))
        {
            foreach (var file in Directory.EnumerateFiles(incoming).ToList())
            {
                File.Delete(file);
            }
        }
    }

    private string Incoming()
    {
        var incoming = Path.Combine(Root, IncomingFolder);
        Directory.CreateDirectory(incoming);
        return Path.Combine(incoming, Guid.NewGuid().ToString("N") + ".part");
    }

    /// <summary>Copies <paramref name="source"/> to a new file at <paramref name="path"/>, flushed to the disk; whether it was <paramref name="size"/> bytes of SHA-256 <paramref name="sha256"/>.</summary>
    private static async Task<bool> CopyCheckedAsync(Stream source, string path, string sha256, long size, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long copied = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous);
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
                copied += read;
            }

            await target.FlushAsync(ct);
            target.Flush(flushToDisk: true);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return copied == size && Convert.ToHexStringLower(hash.GetHashAndReset()) == sha256;
    }

    private static List<string> Lines(string text) => [.. text.Split('\n').SkipLast(1).Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0)];

    /// <summary><see cref="KeepFileName"/>: the days the server last said a backup may be kept.</summary>
    private sealed record KeepFile(int Days);
}
