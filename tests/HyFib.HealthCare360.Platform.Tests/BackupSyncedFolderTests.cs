using System.Security.Cryptography;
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
/// The backups' second copy in the folder the OneDrive client syncs on the server (SRS BKS-01), over real backup runs and
/// real folders: every file reaches the folder whole, by a rename from the staging folder; nothing there is written in
/// place or rewritten; the lock and every temporary file stay in the staging folder; the backups are in <c>db\</c> and the
/// documents in <c>files\</c>; the folder keeps its own, shorter retention; and a folder that would upload the keys is refused.
/// </summary>
public sealed class BackupSyncedFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-tests", Guid.NewGuid().ToString("N"));
    private readonly PlatformOptions _options;
    private readonly DataDirectories _directories;
    private readonly FieldProtector _protector;
    private readonly RecoveryKeyStore _recoveryKeys;
    private readonly Auditing.AuditSealKey _sealKey;
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    public BackupSyncedFolderTests()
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

    private string FilesFolder => Path.Combine(Synced, BackupSecondary.FilesFolder);

    private string Staging => _options.Backup.SyncedFolder.StagingDirectory!;

    [Fact]
    public async Task The_backups_go_to_db_and_their_documents_to_files_and_restore_from_the_synced_folder_alone()
    {
        AddDocuments(4);
        var result = await NightAsync(0);

        result.SecondaryCopied.ShouldBeTrue(result.Warning);
        File.ReadAllBytes(Path.Combine(Db, result.FileName)).ShouldBe(File.ReadAllBytes(Path.Combine(_directories.Backups, result.FileName)));
        File.Exists(Path.Combine(Db, Path.ChangeExtension(result.FileName, BackupStore.ReferencesExtension))).ShouldBeTrue();
        File.Exists(Path.Combine(Db, BackupStore.MarkerFileName)).ShouldBeTrue();
        File.Exists(Path.Combine(Db, BackupDisk.MarkerFileName)).ShouldBeTrue("the folder is given an id as a disk is");
        result.SecondaryDisk.ShouldNotBeNull();

        // Each document once, under files\, named by its SHA-256; none under db\.
        var blobs = Directory.EnumerateFiles(Path.Combine(FilesFolder, BackupStore.BlobsFolder), "*" + BackupStore.BlobExtension, SearchOption.AllDirectories).ToList();
        blobs.Count.ShouldBe(4);
        foreach (var blob in blobs)
        {
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(blob))).ShouldBe(Path.GetFileNameWithoutExtension(blob));
        }

        Directory.Exists(Path.Combine(Db, BackupStore.BlobsFolder)).ShouldBeFalse();
        Directory.EnumerateFileSystemEntries(Synced).Select(Path.GetFileName).Order(StringComparer.Ordinal).ShouldBe([BackupSecondary.DbFolder, BackupSecondary.FilesFolder]);

        // The lock and every file being written stayed in the staging folder, and nothing is left there but the lock.
        Directory.EnumerateFiles(Synced, "*", SearchOption.AllDirectories).Where(SyncedFolderWatch.IsWorkingFile).ShouldBeEmpty();
        Directory.EnumerateFiles(Staging).Select(Path.GetFileName).ShouldBe([BackupStore.LockFileName]);

        // A restore from the synced folder alone finds every document beside db\, in files\.
        var contents = await ContentsAsync(Path.Combine(Db, result.FileName));
        (await BackupBlobs.CheckAsync(BackupBlobs.FolderOf(Path.Combine(Db, result.FileName)), contents, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_onedrive_client_only_ever_sees_whole_files_moved_in_never_one_written_in_place()
    {
        Directory.CreateDirectory(Synced);
        using var watch = new SyncedFolderWatch(Synced);
        var checkpoints = new List<string>();
        AddDocuments(3);
        await NightAsync(-1, step => checkpoints.Add(Inspect(step)));
        AddDocuments(2);
        await NightAsync(0, step => checkpoints.Add(Inspect(step)));

        var seen = await watch.DrainAsync(Ct);
        SyncedFolderWatch.RewrittenFiles(seen).ShouldBeEmpty("a file the OneDrive client saw change after it appeared was written in place");
        SyncedFolderWatch.WorkingFiles(seen).ShouldBeEmpty("a temporary, partial or lock file appeared in the synced folder");
        seen.ShouldContain(e => e.Change == WatcherChangeTypes.Created && e.Path.EndsWith(BackupService.FileExtension, StringComparison.Ordinal));
        checkpoints.Where(c => c.Length > 0).ShouldBeEmpty();

        // At every step of both backups, whatever was in the synced folder was whole.
        string Inspect(string step)
        {
            if (!Directory.Exists(Synced))
            {
                return string.Empty;
            }

            var problems = new List<string>();
            foreach (var file in Directory.EnumerateFiles(Synced, "*", SearchOption.AllDirectories))
            {
                if (SyncedFolderWatch.IsWorkingFile(file))
                {
                    problems.Add($"{step}: {file} is a working file");
                }
                else if (file.EndsWith(BackupStore.BlobExtension, StringComparison.Ordinal)
                         && Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))) != Path.GetFileNameWithoutExtension(file))
                {
                    problems.Add($"{step}: {file} is not whole");
                }
                else if (file.EndsWith(BackupService.FileExtension, StringComparison.Ordinal)
                         && new FileInfo(file).Length != new FileInfo(Path.Combine(_directories.Backups, Path.GetFileName(file))).Length)
                {
                    problems.Add($"{step}: {file} is not whole");
                }
            }

            return string.Join("; ", problems);
        }
    }

    [Fact]
    public async Task Each_file_written_has_its_quickxorhash_noted_for_the_manifest()
    {
        AddDocuments(2);
        var primaryKey = BackupService.ReferencesKeyOf(_protector);
        await NightAsync(0);
        var store = BackupStore.Open(Db, _protector.Fingerprint, primaryKey, TimeProvider.System, layout: BackupSecondary.Of(_options)!.Layout);
        using (var held = store.Lock())
        {
            var before = BackupArchive.ListDocuments(_directories.Files).Select(d => d.RelativePath).ToHashSet(StringComparer.Ordinal);
            AddDocuments(1);
            var document = BackupArchive.ListDocuments(_directories.Files).Single(d => !before.Contains(d.RelativePath));
            var source = Path.Combine(_directories.Files, document.RelativePath);
            var id = await BackupStore.HashFileAsync(source, Ct);
            (await store.AddAsync(held, source, id, Ct)).ShouldBeTrue();
            store.QuickXorHashes[store.PathOf(id)].ShouldBe(QuickXorHash.Of(File.ReadAllBytes(store.PathOf(id))));
        }
    }

    [Fact]
    public async Task The_synced_folder_keeps_its_own_shorter_retention()
    {
        _options.Backup.Retention = new BackupRetentionOptions { Daily = 30, Weekly = 0, Monthly = 0 };
        _options.Backup.SyncedFolder.Retention = new BackupRetentionOptions { Daily = 2, Weekly = 0, Monthly = 0 };
        var names = new List<string>();
        for (var night = -4; night <= 0; night++)
        {
            AddDocuments(1);
            names.Add((await NightAsync(night)).FileName);
        }

        BackupFile.In(_directories.Backups).Count.ShouldBe(5);
        BackupFile.In(Db).Select(f => Path.GetFileName(f.Path)).Order(StringComparer.Ordinal).ShouldBe(names.TakeLast(2));
        Directory.EnumerateFiles(Db, "*" + BackupStore.ReferencesExtension).Count().ShouldBe(2);

        // The documents only the removed backups needed went too; the newest backup needs all five.
        Directory.EnumerateFiles(Path.Combine(FilesFolder, BackupStore.BlobsFolder), "*" + BackupStore.BlobExtension, SearchOption.AllDirectories).Count().ShouldBe(5);
    }

    [Fact]
    public async Task A_synced_folder_that_holds_the_data_directory_is_refused_and_nothing_is_written_to_it()
    {
        // The data directory, with the keys and the recovery key, inside the OneDrive folder.
        _options.Backup.SecondaryDirectory = _root;
        AddDocuments(1);
        var result = await NightAsync(0);

        result.SecondaryCopied.ShouldBeFalse();
        result.Warning.ShouldNotBeNull().ShouldStartWith(BackupService.CopyFailedNote);
        result.Warning.ShouldContain("recovery key");
        Directory.Exists(Path.Combine(_root, BackupSecondary.DbFolder)).ShouldBeFalse();
        Directory.Exists(Path.Combine(_root, BackupSecondary.FilesFolder)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_staging_folder_inside_the_synced_folder_is_refused()
    {
        _options.Backup.SyncedFolder.StagingDirectory = Path.Combine(Synced, "staging");
        var result = await NightAsync(0);

        result.SecondaryCopied.ShouldBeFalse();
        result.Warning.ShouldNotBeNull().ShouldContain("files still being written");
        Directory.Exists(Db).ShouldBeFalse();
    }

    [Fact]
    public async Task A_copy_that_no_longer_matches_is_replaced_by_a_whole_copy_moved_over_it()
    {
        AddDocuments(2);
        var result = await NightAsync(0);
        var copy = Path.Combine(Db, result.FileName);
        var bytes = File.ReadAllBytes(copy);
        bytes[100] ^= 0xFF;
        File.WriteAllBytes(copy, bytes);
        var run = new BackupRun
        {
            StartedAt = result.StartedAt,
            Kind = result.Kind,
            Status = BackupStatus.Succeeded,
            FileName = result.FileName,
            Sha256 = result.Sha256,
            SecondaryCopied = true,
            SecondaryCopies = BackupCopies.With(null, new BackupCopy(result.SecondaryDisk, result.CompletedAt)),
        };

        using var watch = new SyncedFolderWatch(Synced);
        (await Upkeep().CheckCopiesAsync(BackupSecondary.Of(_options)!, [run], _ => Task.CompletedTask, DateTimeOffset.UtcNow.AddHours(1), Ct)).ShouldBe(1);

        BackupCopies.Read(run.SecondaryCopies).ShouldHaveSingleItem().Problem.ShouldBeNull();
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(copy))).ShouldBe(result.Sha256);
        var seen = await watch.DrainAsync(Ct);
        SyncedFolderWatch.RewrittenFiles(seen).ShouldBeEmpty("the damaged copy is replaced by a rename, not rewritten in place");
        SyncedFolderWatch.WorkingFiles(seen).ShouldBeEmpty();
    }

    [Fact]
    public void A_synced_folder_is_set_out_as_db_and_files_with_a_staging_folder_in_the_data_directory_by_default()
    {
        _options.Backup.SyncedFolder.StagingDirectory = null;
        var target = BackupSecondary.Of(_options).ShouldNotBeNull();

        target.IsSynced.ShouldBeTrue();
        target.Root.ShouldBe(Path.GetFullPath(Synced));
        target.StoreDirectory.ShouldBe(Path.Combine(target.Root, "db"));
        target.BlobDirectory.ShouldBe(Path.Combine(target.Root, "files"));
        target.StagingDirectory.ShouldBe(Path.Combine(_directories.Root, "backup-staging"));

        _options.Backup.SecondaryKind = BackupSecondaryKind.Disk;
        var disk = BackupSecondary.Of(_options).ShouldNotBeNull();
        (disk.StoreDirectory, disk.BlobDirectory, disk.StagingDirectory).ShouldBe((disk.Root, disk.Root, null));
        _options.Backup.SecondaryDirectory = " ";
        BackupSecondary.Of(_options).ShouldBeNull();
    }

    private Task<BackupResult> NightAsync(int day, Action<string>? checkpoint = null) =>
        Service(checkpoint).CreateAsync(BackupKind.Scheduled, _now.AddDays(day), includeDocuments: true, ["20260928102924_InitialCreate"], Ct);

    private void AddDocuments(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var path = Path.Combine(_directories.Files, "2027", "01", $"{Guid.NewGuid():N}.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, _protector.ProtectBytes(RandomNumberGenerator.GetBytes(3_000), "files"));
        }
    }

    private async Task<BackupContents> ContentsAsync(string path)
    {
        await using var input = File.OpenRead(path);
        await using var payload = await BackupEncryption.OpenAsync(input, BackupRecoveryKey.Original(_protector.ExportMasterKey()), Ct);
        return await BackupArchive.ReadAsync(payload, new BackupReadTargets(), Ct);
    }

    private BackupService Service(Action<string>? checkpoint) => new(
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
        NullLogger<BackupService>.Instance)
    {
        Checkpoint = checkpoint,
    };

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
