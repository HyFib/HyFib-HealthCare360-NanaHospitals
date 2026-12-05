using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Jobs;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// The manifests of the backups in a synced folder (SRS BKS-03), over real backup runs and real folders: each backup's
/// manifest names every file it needs with its size, SHA-256 and QuickXorHash, through document lists that later backups
/// share; it is written after every file it names, and <c>latest.json</c> after it; old ones go with their backups; a copy
/// cut short, changed or missing is found; and nothing in the folder holds a key.
/// </summary>
public sealed class BackupSetManifestTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-tests", Guid.NewGuid().ToString("N"));
    private readonly PlatformOptions _options;
    private readonly DataDirectories _directories;
    private readonly FieldProtector _protector;
    private readonly RecoveryKeyStore _recoveryKeys;
    private readonly Auditing.AuditSealKey _sealKey;
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    public BackupSetManifestTests()
    {
        _options = new PlatformOptions { DataDirectory = Path.Combine(_root, "data") };
        _options.Backup.SecondaryDirectory = Path.Combine(_root, "OneDrive - Nana Hospitals", "HC360-Backups");
        _options.Backup.SecondaryKind = BackupSecondaryKind.SyncedFolder;
        _options.Backup.SyncedFolder.StagingDirectory = Path.Combine(_root, "staging");
        _directories = new DataDirectories(_options);
        _directories.EnsureCreated();
        var protection = new EphemeralDataProtectionProvider();
        _protector = new FieldProtector(_directories, protection);
        _recoveryKeys = new RecoveryKeyStore(_directories, protection, _protector, TimeProvider.System);
        _sealKey = new Auditing.AuditSealKey(_directories, protection);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Synced => _options.Backup.SecondaryDirectory!;

    private string Db => Path.Combine(Synced, BackupSecondary.DbFolder);

    private BackupSecondaryTarget Target => BackupSecondary.Of(_options)!;

    [Fact]
    public async Task Each_backup_gets_a_manifest_of_every_file_it_needs_and_latest_json_names_it()
    {
        AddDocuments(3);
        var result = await NightAsync(0);

        var id = BackupSetManifests.IdOf(result.FileName);
        var path = BackupSetManifests.PathOf(Target, id);
        path.ShouldBe(Path.Combine(Db, "manifests", id + ".manifest.json"));
        result.SyncedManifestSha256.ShouldBe(Sha256Of(path), "the run records the manifest it wrote");
        var manifest = BackupSetManifests.Read(path).ShouldNotBeNull();
        (manifest.BackupId, manifest.Kind, manifest.Installation).ShouldBe((id, "scheduled", _protector.Fingerprint));
        manifest.StartedAt.ShouldBe(BackupFile.From(result.FileName)!.StartedAt);

        // The backup's own files, under db/, with their sizes and both hashes.
        manifest.Files.Select(f => f.Path).ShouldBe([$"db/{result.FileName}", $"db/{id}{BackupStore.ReferencesExtension}"]);
        manifest.Files[0].Sha256.ShouldBe(Convert.ToHexStringLower(Convert.FromHexString(result.Sha256)));
        foreach (var file in manifest.Files)
        {
            ShouldDescribe(file);
        }

        // Every document, through the lists, each named by its SHA-256 under files/blobs/.
        var list = manifest.DocumentLists.ShouldHaveSingleItem();
        list.Path.ShouldStartWith("files/lists/");
        ShouldDescribe(list);
        var documents = BackupSetManifests.ParseList(File.ReadAllBytes(Full(list.Path))).ShouldNotBeNull().Files;
        documents.Count.ShouldBe(3);
        foreach (var document in documents)
        {
            document.Path.ShouldBe($"files/blobs/{document.Sha256[..2]}/{document.Sha256[2..4]}/{document.Sha256}{BackupStore.BlobExtension}");
            ShouldDescribe(document);
        }

        (manifest.Documents, manifest.DocumentBytes).ShouldBe((3, documents.Sum(d => d.Size)));
        manifest.FileCount.ShouldBe(6);
        (await BackupSetManifests.VerifyAsync(Synced, manifest, documents: true, Ct)).ShouldBeEmpty();

        var latest = BackupSetManifests.ReadLatest(Path.Combine(Db, "latest.json")).ShouldNotBeNull();
        (latest.BackupId, latest.Manifest, latest.ManifestSha256).ShouldBe((id, $"db/manifests/{id}.manifest.json", result.SyncedManifestSha256));
    }

    [Fact]
    public async Task A_manifest_is_written_after_every_file_it_names_and_latest_json_after_it_each_moved_in_whole()
    {
        // The folders made first, so the watch sees what is moved into them (Linux adds a new folder's watch only once it sees it).
        Directory.CreateDirectory(Path.Combine(Db, "manifests"));
        Directory.CreateDirectory(Path.Combine(Synced, "files", "lists"));
        using var watch = new SyncedFolderWatch(Synced);
        AddDocuments(2);
        var first = await NightAsync(-1);
        AddDocuments(2);
        var second = await NightAsync(0);

        var seen = await watch.DrainAsync(Ct);
        SyncedFolderWatch.RewrittenFiles(seen).ShouldBeEmpty("a manifest, list or latest.json was written in place");
        SyncedFolderWatch.WorkingFiles(seen).ShouldBeEmpty();
        var created = seen.Select((e, i) => (e.Change, e.Path, Index: i)).Where(e => e.Change is WatcherChangeTypes.Created or WatcherChangeTypes.Renamed).ToList();
        foreach (var result in new[] { first, second })
        {
            var manifestPath = BackupSetManifests.PathOf(Target, BackupSetManifests.IdOf(result.FileName));
            var manifest = BackupSetManifests.Read(manifestPath).ShouldNotBeNull();
            var at = created.Last(e => e.Path == manifestPath).Index;
            var named = manifest.Files.Concat(manifest.DocumentLists)
                .Concat(manifest.DocumentLists.SelectMany(l => BackupSetManifests.ParseList(File.ReadAllBytes(Full(l.Path)))!.Files))
                .Select(f => Full(f.Path)).ToHashSet(StringComparer.Ordinal);
            named.Count.ShouldBe(manifest.FileCount);
            created.Where(e => named.Contains(e.Path)).ShouldAllBe(e => e.Index < at, $"every file {result.FileName} needs is in the folder before its manifest");
        }

        var latestAt = created.Last(e => e.Path == Path.Combine(Db, "latest.json")).Index;
        latestAt.ShouldBeGreaterThan(created.Last(e => e.Path == BackupSetManifests.PathOf(Target, BackupSetManifests.IdOf(second.FileName))).Index);
    }

    [Fact]
    public async Task A_later_backup_names_the_lists_it_shares_and_puts_only_its_new_documents_in_a_new_one()
    {
        AddDocuments(3);
        var first = Manifest(await NightAsync(-1));
        AddDocuments(2);
        var second = Manifest(await NightAsync(0));

        second.DocumentLists.Count.ShouldBe(2);
        second.DocumentLists[0].ShouldBe(first.DocumentLists.ShouldHaveSingleItem(), "the first backup's list, named as it is");
        BackupSetManifests.ParseList(File.ReadAllBytes(Full(second.DocumentLists[1].Path)))!.Files.Count.ShouldBe(2);
        second.Documents.ShouldBe(5);
        Directory.EnumerateFiles(Path.Combine(Synced, "files", "lists")).Count().ShouldBe(2);
        (await BackupSetManifests.VerifyAsync(Synced, second, documents: true, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_document_no_longer_needed_puts_the_rest_of_its_list_in_a_new_one_and_old_manifests_and_lists_go_with_their_backups()
    {
        _options.Backup.SyncedFolder.Retention = new BackupRetentionOptions { Daily = 2, Weekly = 0, Monthly = 0 };
        AddDocuments(3);
        var first = Manifest(await NightAsync(-1));
        File.Delete(BackupArchive.ListDocuments(_directories.Files).Select(d => Path.Combine(_directories.Files, d.RelativePath)).First());
        var second = Manifest(await NightAsync(0));

        second.Documents.ShouldBe(2);
        var list = second.DocumentLists.ShouldHaveSingleItem();
        list.ShouldNotBe(first.DocumentLists.Single(), "the first list names a document the second backup does not need");
        BackupSetManifests.ParseList(File.ReadAllBytes(Full(list.Path)))!.Files
            .ShouldAllBe(d => BackupSetManifests.ParseList(File.ReadAllBytes(Full(first.DocumentLists[0].Path)))!.Files.Contains(d));
        File.Exists(Full(first.DocumentLists[0].Path)).ShouldBeTrue("the first backup still needs it");

        AddDocuments(1);
        var third = await NightAsync(1);

        Directory.EnumerateFiles(Path.Combine(Db, "manifests")).Select(Path.GetFileName).Order(StringComparer.Ordinal)
            .ShouldBe([second.BackupId + ".manifest.json", BackupSetManifests.IdOf(third.FileName) + ".manifest.json"]);
        File.Exists(Full(first.DocumentLists[0].Path)).ShouldBeFalse("no remaining backup names the first list");
        var named = new[] { second, Manifest(third) }.SelectMany(m => m.DocumentLists).Select(l => Full(l.Path)).ToHashSet(StringComparer.Ordinal);
        Directory.EnumerateFiles(Path.Combine(Synced, "files", "lists")).ShouldAllBe(f => named.Contains(f));
    }

    [Fact]
    public async Task A_copy_cut_short_changed_or_missing_is_found_and_a_check_of_db_alone_leaves_the_documents_out()
    {
        AddDocuments(2);
        var result = await NightAsync(0);
        var manifest = Manifest(result);
        var document = BackupSetManifests.ParseList(File.ReadAllBytes(Full(manifest.DocumentLists[0].Path)))!.Files[0];
        File.WriteAllBytes(Full(document.Path), File.ReadAllBytes(Full(document.Path))[..100]);

        (await BackupSetManifests.VerifyAsync(Synced, manifest, documents: true, Ct)).ShouldHaveSingleItem().ShouldBe($"{document.Path} is 100 bytes, not {document.Size}.");
        (await BackupSetManifests.VerifyAsync(Synced, manifest, documents: false, Ct)).ShouldBeEmpty("a lab PC that syncs only db\\ does not have the documents");

        var archive = Path.Combine(Db, result.FileName);
        var bytes = File.ReadAllBytes(archive);
        bytes[200] ^= 0xFF;
        File.WriteAllBytes(archive, bytes);
        File.Delete(Path.Combine(Db, Path.ChangeExtension(result.FileName, BackupStore.ReferencesExtension)));

        (await BackupSetManifests.VerifyAsync(Synced, manifest, documents: false, Ct)).ShouldBe([
            $"db/{result.FileName} does not hold what was written: its SHA-256 differs.",
            $"db/{BackupSetManifests.IdOf(result.FileName)}{BackupStore.ReferencesExtension} is missing.",
        ]);
    }

    [Fact]
    public async Task The_nights_upkeep_writes_a_manifest_that_could_not_be_written_and_records_it()
    {
        AddDocuments(2);
        var result = await NightAsync(0);
        var path = BackupSetManifests.PathOf(Target, BackupSetManifests.IdOf(result.FileName));
        File.Delete(path);
        File.Delete(Path.Combine(Db, "latest.json"));
        var run = new BackupRun
        {
            StartedAt = result.StartedAt,
            Kind = result.Kind,
            Status = BackupStatus.Succeeded,
            FileName = result.FileName,
            Sha256 = result.Sha256,
            SecondaryCopied = true,
            Error = BackupService.ManifestMissingNote,
        };

        (await Upkeep().CatchUpCopiesAsync(Target, [run], _ => Task.CompletedTask, Ct)).ShouldBe(0, "the backup itself is there already");

        run.SyncedManifestSha256.ShouldBe(Sha256Of(path));
        run.Error.ShouldBeNull("the note that its manifest was missing goes once it is written");
        BackupSetManifests.ReadLatest(Path.Combine(Db, "latest.json")).ShouldNotBeNull().ManifestSha256.ShouldBe(run.SyncedManifestSha256);

        // One that cannot be read is written again.
        await File.WriteAllTextAsync(path, "{ not a manifest", Ct);
        await Upkeep().CatchUpCopiesAsync(Target, [run], _ => Task.CompletedTask, Ct);
        BackupSetManifests.Read(path).ShouldNotBeNull();
    }

    [Fact]
    public void A_manifest_naming_a_path_outside_the_folder_is_not_read()
    {
        var file = new BackupSetFile("db/a.hc360bak", 1, new string('a', 64), "AAAA");
        var manifest = new BackupSetManifest(1, "hc360-20270101-200000-scheduled", "f", "scheduled", _now, _now, [file], [], 0, 0);
        BackupSetManifests.Serialize(BackupSetManifests.Parse(BackupSetManifests.Serialize(manifest)).ShouldNotBeNull()).ShouldBe(BackupSetManifests.Serialize(manifest));
        foreach (var bad in new[] { "../keys/backup-recovery.key", "/etc/passwd", "db/../../x", "C:/x", "db\\x", "db//x" })
        {
            BackupSetManifests.Parse(BackupSetManifests.Serialize(manifest with { Files = [file with { Path = bad }] })).ShouldBeNull(bad);
        }

        BackupSetManifests.Parse("{ \"format\": 2 }"u8).ShouldBeNull("a later format is not read as this one");
        BackupSetManifests.FullPath(_root, "files/blobs/ab/cd/x.blob").ShouldBe(Path.Combine(_root, "files", "blobs", "ab", "cd", "x.blob"));
    }

    [Fact]
    public async Task Nothing_in_the_synced_folder_holds_a_key_or_a_key_file()
    {
        AddDocuments(2);
        await NightAsync(-1);
        AddDocuments(1);
        await NightAsync(0);
        Directory.EnumerateFiles(Path.Combine(Db, "manifests")).ShouldNotBeEmpty();

        var recovery = _recoveryKeys.Current().Key;
        var master = _protector.ExportMasterKey();
        var references = BackupService.ReferencesKeyOf(_protector);
        var secrets = new List<(string Name, byte[] Bytes)>();
        foreach (var (name, key) in new[] { ("recovery key", recovery), ("field master key", master), ("references key", references) })
        {
            secrets.Add((name, key));
            secrets.Add((name + " (hex)", Encoding.ASCII.GetBytes(Convert.ToHexString(key))));
            secrets.Add((name + " (hex, lower case)", Encoding.ASCII.GetBytes(Convert.ToHexStringLower(key))));
            secrets.Add((name + " (base64)", Encoding.ASCII.GetBytes(Convert.ToBase64String(key))));
        }

        secrets.Add(("recovery key as shown", Encoding.ASCII.GetBytes(BackupRecoveryKey.Format(recovery))));
        var keyFiles = new[] { RecoveryKeyStore.FileName, RecoveryKeyStore.PendingFileName, FieldMasterKey.FileName, Auditing.AuditSealKey.FileName };
        foreach (var file in Directory.EnumerateFiles(Synced, "*", SearchOption.AllDirectories))
        {
            keyFiles.ShouldNotContain(Path.GetFileName(file));
            var content = File.ReadAllBytes(file);
            foreach (var (name, bytes) in secrets)
            {
                content.AsSpan().IndexOf(bytes).ShouldBe(-1, $"{file} holds the {name}");
            }
        }
    }

    [Fact]
    public async Task A_synced_folder_inside_the_keys_folder_is_refused_and_gets_no_manifest()
    {
        _options.Backup.SecondaryDirectory = Path.Combine(_directories.Keys, "OneDrive");
        AddDocuments(1);
        var result = await NightAsync(0);

        result.SecondaryCopied.ShouldBeFalse();
        result.SyncedManifestSha256.ShouldBeNull();
        result.Warning.ShouldNotBeNull().ShouldContain("recovery key");
        Directory.Exists(_options.Backup.SecondaryDirectory).ShouldBeFalse();
    }

    private void ShouldDescribe(BackupSetFile file)
    {
        var bytes = File.ReadAllBytes(Full(file.Path));
        (file.Size, file.Sha256, file.QuickXorHash).ShouldBe((bytes.LongLength, Convert.ToHexStringLower(SHA256.HashData(bytes)), QuickXorHash.Of(bytes)), file.Path);
    }

    private string Full(string relative) => BackupSetManifests.FullPath(Synced, relative).ShouldNotBeNull();

    private BackupSetManifest Manifest(BackupResult result) =>
        BackupSetManifests.Read(BackupSetManifests.PathOf(Target, BackupSetManifests.IdOf(result.FileName))).ShouldNotBeNull();

    private static string Sha256Of(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private Task<BackupResult> NightAsync(int day) =>
        Service().CreateAsync(BackupKind.Scheduled, _now.AddDays(day), includeDocuments: true, ["20260928102924_InitialCreate"], Ct);

    private void AddDocuments(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var path = Path.Combine(_directories.Files, "2027", "01", $"{Guid.NewGuid():N}.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, _protector.ProtectBytes(RandomNumberGenerator.GetBytes(3_000), "files"));
        }
    }

    private BackupService Service() => new(
        Substitute.For<IDbContextFactory<HospitalDbContext>>(),
        Options.Create(_options),
        _directories,
        _recoveryKeys,
        _protector,
        _sealKey,
        new NoDocumentsLock(),
        new FakePostgres(),
        Substitute.For<INotificationService>(),
        TimeProvider.System,
        NullLogger<BackupService>.Instance);

    private BackupUpkeep Upkeep() => new(
        Substitute.For<IDbContextFactory<HospitalDbContext>>(),
        Options.Create(_options),
        _directories,
        _protector,
        TimeProvider.System,
        NullLogger<BackupUpkeep>.Instance);

    private sealed class FakePostgres : IPostgresTools
    {
        public string DatabaseName => "hc360_test";

        public Task<long> GetDatabaseSizeAsync(CancellationToken ct) => Task.FromResult(1024L);

        public async Task<IReadOnlyDictionary<string, long>> DumpAsync(string outputFile, bool lowPriority, CancellationToken ct)
        {
            await File.WriteAllBytesAsync(outputFile, [.. "PGDMP"u8, .. RandomNumberGenerator.GetBytes(4096)], ct);
            return new Dictionary<string, long>(StringComparer.Ordinal);
        }

        public Task<bool> TryValidateDumpAsync(string dumpFile, CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class NoDocumentsLock : IDocumentStoreLock
    {
        public Task<IAsyncDisposable> HoldSharedAsync(CancellationToken cancellationToken) => Task.FromResult<IAsyncDisposable>(new Released());

        private sealed class Released : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
