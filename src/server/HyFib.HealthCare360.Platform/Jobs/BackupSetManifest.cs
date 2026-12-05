using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Platform.Jobs;

/// <summary>
/// One file of a backup in a synced folder, as its manifest or a document list names it: its path from the folder's top,
/// with <c>/</c> (<c>db/hc360-….hc360bak</c>, <c>files/blobs/ab/cd/….blob</c>), its size, its SHA-256 and its
/// QuickXorHash, the hash OneDrive keeps of every file (Microsoft Graph's <c>file.hashes.quickXorHash</c>).
/// </summary>
public sealed record BackupSetFile(string Path, long Size, string Sha256, string QuickXorHash);

/// <summary>
/// What one backup in a synced folder is (SRS BKS-03), so that the lab PC's witness can tell a whole, unchanged copy from
/// one cut short, one still downloading or one ransomware rewrote, and the cloud check can ask OneDrive whether it holds
/// each file. Written after every file it names, in <c>db\manifests\</c>, under the backup's name.
/// <para>
/// <see cref="Files"/> are the backup's own files, its archive and its list of documents, both under <c>db/</c>. The
/// documents it needs (over a million after a few years, most of them needed by every backup) are named in document lists
/// (<see cref="DocumentLists"/>, <see cref="BackupSetDocumentList"/>) under <c>files/lists/</c>, which consecutive backups
/// share: each manifest stays small, each list is written once, and a lab PC that syncs only <c>db\</c> verifies the
/// backups' own files without them. Together the manifest and its lists give every file's path, size and both hashes.
/// </para>
/// </summary>
/// <param name="BackupId">The backup's file name without its extension (<c>hc360-20261205-200000-scheduled</c>).</param>
/// <param name="Installation">The fingerprint of the installation that made it, as its folder's marker has it.</param>
/// <param name="Kind">scheduled, manual or premigration, as its name says.</param>
/// <param name="Documents">How many documents its lists name: as many as it needs.</param>
/// <param name="DocumentBytes">Their bytes.</param>
public sealed record BackupSetManifest(int Format, string BackupId, string Installation, string Kind, DateTimeOffset StartedAt, DateTimeOffset WrittenAt,
    IReadOnlyList<BackupSetFile> Files, IReadOnlyList<BackupSetFile> DocumentLists, int Documents, long DocumentBytes)
{
    /// <summary>The bytes of every file it needs: its own, its lists and its documents.</summary>
    [JsonIgnore]
    public long Bytes => Files.Sum(f => f.Size) + DocumentLists.Sum(f => f.Size) + DocumentBytes;

    /// <summary>How many files it needs: its own, its lists and its documents.</summary>
    [JsonIgnore]
    public int FileCount => Files.Count + DocumentLists.Count + Documents;
}

/// <summary>
/// Some of the documents the backups in a synced folder need (<see cref="BackupSetManifests.ListLimit"/> at most), in
/// <c>files\lists\</c> under its own SHA-256: written once and never changed, named by the manifests of every backup that
/// needs all of them, removed once none does.
/// </summary>
public sealed record BackupSetDocumentList(int Format, IReadOnlyList<BackupSetFile> Files);

/// <summary>
/// <c>db\latest.json</c>: the newest backup in a synced folder whose manifest is written, the manifest's path from the
/// folder's top and its SHA-256, which the lab PC's witness reports back so the server can tell the manifest it read from
/// the one HC360 wrote.
/// </summary>
public sealed record BackupSetLatest(int Format, string BackupId, string Manifest, string ManifestSha256, DateTimeOffset WrittenAt);

/// <summary>
/// The manifests of the backups in a synced folder (SRS BKS-03), their document lists and <c>latest.json</c>. After each
/// copy to the folder, and the night's catch-up, every backup there that has none is given one, oldest first; the
/// manifests of backups retention removed go, then the lists no manifest names; and <c>latest.json</c> is replaced last.
/// So a manifest is only ever written once all of its backup's files are in the folder, a list before the manifest that
/// names it, and <c>latest.json</c> only names a manifest that is there. Each is written in the staging folder and moved
/// in whole (<see cref="BackupSecondary.Place"/>); a manifest or list is never changed once written. Nothing in them is
/// secret: names, sizes and hashes of files that are encrypted already, never a key (<see cref="BackupSecondary.KeysRefusal"/>).
/// </summary>
public static class BackupSetManifests
{
    public const int Format = 1;
    public const string FolderName = "manifests";
    public const string Extension = ".manifest.json";
    public const string LatestFileName = "latest.json";

    /// <summary>The folder of the document lists, beside <c>blobs\</c> in the synced folder's <c>files\</c>.</summary>
    public const string ListsFolder = "lists";

    public const string ListExtension = ".json";

    /// <summary>
    /// The most documents one list names: about 2.5 MB of list. A document no backup needs any more makes the next manifest
    /// write its list again without it, so a list is kept small enough for that to cost little.
    /// </summary>
    public const int ListLimit = 10_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>A backup's id: its file name without the extension.</summary>
    public static string IdOf(string archiveName) => Path.GetFileNameWithoutExtension(archiveName);

    /// <summary>The manifest of <paramref name="backupId"/> in a synced folder.</summary>
    public static string PathOf(BackupSecondaryTarget target, string backupId)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Path.Combine(target.StoreDirectory, FolderName, backupId + Extension);
    }

    /// <summary>The synced folder's <c>latest.json</c>.</summary>
    public static string LatestPath(BackupSecondaryTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Path.Combine(target.StoreDirectory, LatestFileName);
    }

    /// <summary>The document list whose SHA-256 is <paramref name="sha256"/> in a synced folder.</summary>
    public static string ListPath(BackupSecondaryTarget target, string sha256)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Path.Combine(target.BlobDirectory, ListsFolder, sha256 + ListExtension);
    }

    /// <summary>A path from the synced folder's top, with <c>/</c>, as manifests write them.</summary>
    public static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    /// <summary>The full path of a file a manifest names under <paramref name="root"/>, or null when its path would leave it.</summary>
    public static string? FullPath(string root, string relative)
    {
        if (string.IsNullOrEmpty(relative) || relative.Contains('\\', StringComparison.Ordinal) || relative.Contains(':', StringComparison.Ordinal)
            || relative.StartsWith('/') || relative.Split('/').Any(part => part is "" or "." or ".."))
        {
            return null;
        }

        return Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>The manifest's bytes, as written.</summary>
    public static byte[] Serialize(BackupSetManifest manifest) => JsonSerializer.SerializeToUtf8Bytes(manifest, Json);

    /// <summary>The list's bytes, as written.</summary>
    public static byte[] Serialize(BackupSetDocumentList list) => JsonSerializer.SerializeToUtf8Bytes(list, Json);

    /// <summary>The manifest in <paramref name="bytes"/>; null when they are not one this version reads.</summary>
    public static BackupSetManifest? Parse(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize<BackupSetManifest>(bytes, Json);
            return manifest is { Format: Format, BackupId.Length: > 0, Files: not null, DocumentLists: not null }
                   && manifest.Files.Concat(manifest.DocumentLists).All(Valid)
                ? manifest
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The list in <paramref name="bytes"/>; null when they are not one this version reads.</summary>
    public static BackupSetDocumentList? ParseList(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var list = JsonSerializer.Deserialize<BackupSetDocumentList>(bytes, Json);
            return list is { Format: Format, Files: not null } && list.Files.All(Valid) ? list : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The pointer in <paramref name="bytes"/>; null when they are not one this version reads.</summary>
    public static BackupSetLatest? ParseLatest(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var latest = JsonSerializer.Deserialize<BackupSetLatest>(bytes, Json);
            return latest is { Format: Format, BackupId.Length: > 0, Manifest.Length: > 0, ManifestSha256.Length: 64 } ? latest : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Gives every backup in the synced folder <paramref name="store"/> that has none its manifest, oldest first; removes
    /// the manifests of backups no longer there and the lists no remaining manifest names; and replaces <c>latest.json</c>
    /// with the newest backup's. A backup whose list of documents is missing or does not verify, or one of whose documents
    /// is missing, gets none: it is not whole. Returns each manifest's SHA-256 by the backup's file name, for the backups
    /// that have one.
    /// </summary>
    /// <param name="sha256">The SHA-256 of archives known already (by file name), so they need not be read again.</param>
    internal static async Task<IReadOnlyDictionary<string, string>> RefreshAsync(BackupStore store, BackupStoreLock held, BackupSecondaryTarget target,
        byte[] referencesKey, IReadOnlyDictionary<string, string> sha256, TimeProvider time, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(sha256);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        if (!target.IsSynced || target.StagingDirectory is null || !held.IsHeld)
        {
            throw new InvalidOperationException("Manifests are written to a synced folder, under its lock.");
        }

        var archives = store.ArchiveNames().Select(name => (Name: name, File: BackupFile.From(name))).Where(a => a.File is not null)
            .OrderBy(a => a.File!.StartedAt).ToList();
        var manifests = new Dictionary<string, string>(StringComparer.Ordinal);
        var kept = new List<BackupSetManifest>();
        BackupSetManifest? previous = null;
        foreach (var (name, file) in archives)
        {
            ct.ThrowIfCancellationRequested();
            var path = PathOf(target, IdOf(name));
            if (File.Exists(path) && await File.ReadAllBytesAsync(path, ct) is var existing && Parse(existing) is { } read && read.BackupId == IdOf(name))
            {
                manifests[name] = Hex(existing);
                kept.Add(read);
                previous = read;
                continue;
            }

            var built = await BuildAsync(store, target, name, file!, referencesKey, sha256, previous, time, logger, ct);
            if (built is null)
            {
                continue;
            }

            // Replacing one that could not be read: a manifest is otherwise never changed.
            var bytes = Serialize(built);
            BackupSecondary.Place(target.StagingDirectory, path, bytes, replace: true);
            manifests[name] = Hex(bytes);
            kept.Add(built);
            previous = built;
        }

        RemoveUnnamed(target, archives.Select(a => IdOf(a.Name) + Extension).ToHashSet(StringComparer.OrdinalIgnoreCase), kept);

        var newest = archives.LastOrDefault(a => manifests.ContainsKey(a.Name)).Name;
        var latestPath = LatestPath(target);
        if (newest is null)
        {
            File.Delete(latestPath);
            return manifests;
        }

        var latest = new BackupSetLatest(Format, IdOf(newest), Relative(target.Root, PathOf(target, IdOf(newest))), manifests[newest], time.GetUtcNow());
        if (ReadLatest(latestPath) is not { } current || current.BackupId != latest.BackupId || current.ManifestSha256 != latest.ManifestSha256)
        {
            BackupSecondary.Place(target.StagingDirectory, latestPath, JsonSerializer.SerializeToUtf8Bytes(latest, Indented), replace: true);
        }

        return manifests;
    }

    /// <summary>The manifest at <paramref name="path"/>; null when there is none, or it cannot be read as one.</summary>
    public static BackupSetManifest? Read(string path)
    {
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllBytes(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The pointer at <paramref name="path"/>; null when there is none, or it cannot be read as one.</summary>
    public static BackupSetLatest? ReadLatest(string path)
    {
        try
        {
            return File.Exists(path) ? ParseLatest(File.ReadAllBytes(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// What is wrong with the copy under <paramref name="root"/> of the files <paramref name="manifest"/> names, each a
    /// sentence: a file missing, of another size, or whose SHA-256 is not the one named. With <paramref name="documents"/>
    /// the lists' documents are checked too; without, only the backup's own files under <c>db/</c>, as a lab PC that syncs
    /// only <c>db\</c> has them. Empty when every file is whole.
    /// </summary>
    public static async Task<IReadOnlyList<string>> VerifyAsync(string root, BackupSetManifest manifest, bool documents, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var problems = new List<string>();
        foreach (var file in manifest.Files)
        {
            await VerifyFileAsync(root, file, problems, ct);
        }

        if (!documents)
        {
            return problems;
        }

        var count = 0;
        foreach (var entry in manifest.DocumentLists)
        {
            if (!await VerifyFileAsync(root, entry, problems, ct))
            {
                continue;
            }

            var list = ParseList(await File.ReadAllBytesAsync(FullPath(root, entry.Path)!, ct));
            if (list is null)
            {
                problems.Add($"{entry.Path} is not a list of documents this version reads.");
                continue;
            }

            foreach (var file in list.Files)
            {
                await VerifyFileAsync(root, file, problems, ct);
                count++;
            }
        }

        if (count != manifest.Documents && problems.Count == 0)
        {
            problems.Add($"Its lists name {count} documents, not the {manifest.Documents} it needs.");
        }

        return problems;
    }

    private static async Task<bool> VerifyFileAsync(string root, BackupSetFile file, List<string> problems, CancellationToken ct)
    {
        var path = FullPath(root, file.Path);
        var info = path is null ? null : new FileInfo(path);
        if (info is not { Exists: true })
        {
            problems.Add($"{file.Path} is missing.");
            return false;
        }

        if (info.Length != file.Size)
        {
            problems.Add($"{file.Path} is {info.Length} bytes, not {file.Size}.");
            return false;
        }

        if (!string.Equals(await BackupStore.HashFileAsync(info.FullName, ct), file.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"{file.Path} does not hold what was written: its SHA-256 differs.");
            return false;
        }

        return true;
    }

    /// <summary>
    /// The manifest of one backup, or null when it is not whole in the folder. The lists of <paramref name="previous"/>
    /// whose documents this backup all needs are named as they are; the documents it needs that no such list names, those
    /// of lists it needs only some of and the new ones, go into new lists.
    /// </summary>
    private static async Task<BackupSetManifest?> BuildAsync(BackupStore store, BackupSecondaryTarget target, string archiveName, BackupFile file,
        byte[] referencesKey, IReadOnlyDictionary<string, string> sha256, BackupSetManifest? previous, TimeProvider time, ILogger logger, CancellationToken ct)
    {
        IReadOnlyList<string>? ids;
        try
        {
            ids = store.ReadReferences(archiveName, referencesKey);
        }
        catch (InvalidDataException ex)
        {
            logger.LogWarning("Backup {File} in {Directory} gets no manifest: {Problem}", archiveName, target.Root, ex.Message);
            return null;
        }

        if (ids is null)
        {
            logger.LogWarning("Backup {File} in {Directory} gets no manifest: it has no list of its documents there", archiveName, target.Root);
            return null;
        }

        var archive = Path.Combine(store.Directory, archiveName);
        var files = new List<BackupSetFile>
        {
            await DescribeAsync(store, target, archive, sha256.GetValueOrDefault(archiveName), ct),
            await DescribeAsync(store, target, store.ReferencesPath(archiveName), null, ct),
        };

        // Not yet in a list this manifest names.
        var unlisted = ids.ToHashSet(StringComparer.Ordinal);
        var documents = unlisted.Count;
        long documentBytes = 0;
        var lists = new List<BackupSetFile>();
        var described = new Dictionary<string, BackupSetFile>(StringComparer.Ordinal);
        foreach (var entry in previous?.DocumentLists ?? [])
        {
            ct.ThrowIfCancellationRequested();
            if (await LoadListAsync(target, entry, ct) is not { } list)
            {
                // Lost or damaged: its documents are described again, from the folder.
                logger.LogWarning("The document list {List} in {Directory} is missing or damaged, and is written again", entry.Path, target.Root);
                continue;
            }

            if (list.Files.All(f => unlisted.Contains(f.Sha256)))
            {
                lists.Add(entry);
                foreach (var document in list.Files)
                {
                    unlisted.Remove(document.Sha256);
                    documentBytes += document.Size;
                }
            }
            else
            {
                foreach (var document in list.Files.Where(f => unlisted.Contains(f.Sha256)))
                {
                    described.TryAdd(document.Sha256, document);
                }
            }
        }

        var fresh = new List<BackupSetFile>(unlisted.Count);
        foreach (var id in unlisted.Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (described.TryGetValue(id, out var known))
            {
                fresh.Add(known);
                continue;
            }

            var blob = store.PathOf(id);
            if (!File.Exists(blob))
            {
                logger.LogWarning("Backup {File} in {Directory} gets no manifest: its document {Blob} is not there", archiveName, target.Root, Relative(target.Root, blob));
                return null;
            }

            fresh.Add(await DescribeAsync(store, target, blob, id, ct));
        }

        foreach (var chunk in fresh.Chunk(ListLimit))
        {
            var bytes = Serialize(new BackupSetDocumentList(Format, chunk));
            var listSha256 = Hex(bytes);
            var path = ListPath(target, listSha256);
            if (!File.Exists(path) || new FileInfo(path).Length != bytes.Length || await BackupStore.HashFileAsync(path, ct) != listSha256)
            {
                BackupSecondary.Place(target.StagingDirectory!, path, bytes, replace: true);
            }

            lists.Add(new BackupSetFile(Relative(target.Root, path), bytes.Length, listSha256, QuickXorHash.Of(bytes)));
            documentBytes += chunk.Sum(d => d.Size);
        }

        var kind = archiveName[(archiveName.LastIndexOf('-') + 1)..^BackupService.FileExtension.Length];
        return new BackupSetManifest(Format, IdOf(archiveName), store.Marker.Installation, kind, file.StartedAt, time.GetUtcNow(), files, lists, documents, documentBytes);
    }

    /// <summary>The list <paramref name="entry"/> names, when it is there and still what was written; otherwise null.</summary>
    private static async Task<BackupSetDocumentList?> LoadListAsync(BackupSecondaryTarget target, BackupSetFile entry, CancellationToken ct)
    {
        var path = FullPath(target.Root, entry.Path);
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(path, ct);
        return bytes.Length == entry.Size && Hex(bytes) == entry.Sha256 ? ParseList(bytes) : null;
    }

    /// <summary>
    /// A file as a manifest or list names it: its QuickXorHash as recorded when HC360 wrote it (<see cref="BackupStore.QuickXorHashes"/>)
    /// or else read from it now, and its SHA-256 as known (a document's is its name; an archive's as its backup was
    /// verified, in lower case like every other) or else read from it now.
    /// </summary>
    private static async Task<BackupSetFile> DescribeAsync(BackupStore store, BackupSecondaryTarget target, string path, string? sha256, CancellationToken ct)
    {
        var quickXor = store.QuickXorHashes.GetValueOrDefault(path) ?? await BackupStore.QuickXorHashOfFileAsync(path, ct);
        var hash = sha256 is null ? await BackupStore.HashFileAsync(path, ct) : Convert.ToHexStringLower(Convert.FromHexString(sha256));
        return new BackupSetFile(Relative(target.Root, path), new FileInfo(path).Length, hash, quickXor);
    }

    /// <summary>Removes the manifests of backups no longer in the folder, then the lists no remaining manifest names.</summary>
    private static void RemoveUnnamed(BackupSecondaryTarget target, HashSet<string> backups, IReadOnlyList<BackupSetManifest> kept)
    {
        var folder = Path.Combine(target.StoreDirectory, FolderName);
        if (Directory.Exists(folder))
        {
            foreach (var orphan in Directory.EnumerateFiles(folder, "*" + Extension).Where(f => !backups.Contains(Path.GetFileName(f))).ToList())
            {
                File.Delete(orphan);
            }
        }

        var lists = Path.Combine(target.BlobDirectory, ListsFolder);
        if (Directory.Exists(lists))
        {
            var named = kept.SelectMany(m => m.DocumentLists).Select(l => Path.GetFileName(l.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var unnamed in Directory.EnumerateFiles(lists, "*" + ListExtension).Where(f => !named.Contains(Path.GetFileName(f))).ToList())
            {
                File.Delete(unnamed);
            }
        }
    }

    private static bool Valid(BackupSetFile file) =>
        file is { Path.Length: > 0, Sha256.Length: 64, QuickXorHash.Length: > 0, Size: >= 0 } && FullPath("r", file.Path) is not null;

    private static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
