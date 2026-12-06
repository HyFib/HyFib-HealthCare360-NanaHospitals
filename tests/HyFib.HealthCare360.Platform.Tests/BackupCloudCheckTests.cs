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
/// The backups' cloud check (SRS BKS-02), over real backups in a real synced folder, with Microsoft Graph a fake one
/// (<see cref="FakeGraph"/>) whose drive holds what the OneDrive client uploaded: the newest backup is confirmed only when
/// OneDrive holds every file its manifest names, of the same size and QuickXorHash; what is missing or different is named;
/// a large backup is asked about over several passes, none asked twice; and a manifest that is not the one
/// <c>latest.json</c> names is not trusted.
/// </summary>
public sealed class BackupCloudCheckTests : IDisposable
{
    private const string CloudFolder = "HC360-Backups";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-tests", Guid.NewGuid().ToString("N"));
    private readonly PlatformOptions _options;
    private readonly DataDirectories _directories;
    private readonly FieldProtector _protector;
    private readonly RecoveryKeyStore _recoveryKeys;
    private readonly Auditing.AuditSealKey _sealKey;
    private readonly FakeGraph _graph = new();
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    public BackupCloudCheckTests()
    {
        _options = new PlatformOptions
        {
            DataDirectory = Path.Combine(_root, "data"),
            DocumentCopy = FakeGraph.Options().Value.DocumentCopy,
        };
        _options.Backup.SecondaryDirectory = Path.Combine(_root, "OneDrive - Nana Hospitals", CloudFolder);
        _options.Backup.SecondaryKind = BackupSecondaryKind.SyncedFolder;
        _options.Backup.SyncedFolder.StagingDirectory = Path.Combine(_root, "staging");
        _options.Backup.SyncedFolder.CloudPath = "/" + CloudFolder + "/";
        _directories = new DataDirectories(_options);
        _directories.EnsureCreated();
        var protection = new EphemeralDataProtectionProvider();
        _protector = new FieldProtector(_directories, protection);
        _recoveryKeys = new RecoveryKeyStore(_directories, protection, _protector, TimeProvider.System);
        _sealKey = new Auditing.AuditSealKey(_directories, protection);
    }

    public void Dispose()
    {
        _graph.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Synced => _options.Backup.SecondaryDirectory!;

    private BackupSecondaryTarget Target => BackupSecondary.Of(_options)!;

    [Fact]
    public async Task OneDrive_holding_every_file_the_newest_manifest_names_unchanged_confirms_the_backup()
    {
        BackupCloudCheck.IsConfigured(_options).ShouldBeTrue();
        AddDocuments(3);
        await NightAsync(0);
        Upload();

        var latest = Latest();
        var pass = await Check().ConfirmAsync(Target, latest, Ct);

        pass.ShouldBe(new BackupCloudCheckRun(latest.BackupId, true, 7, null), "the manifest, the backup's two files, the list and its three documents");
        var asked = _graph.Requests.Where(r => r.Uri.Host == "graph.microsoft.com").ToList();
        asked.Count.ShouldBe(7);
        asked.ShouldAllBe(r => r.Method == HttpMethod.Get && r.Uri.AbsolutePath.Contains($"/root:/{CloudFolder}/"), "it only reads, and only in the backups' folder");
    }

    [Fact]
    public async Task A_file_not_yet_in_onedrive_or_different_there_leaves_the_backup_unconfirmed_and_is_named()
    {
        AddDocuments(2);
        var result = await NightAsync(0);
        var archive = $"{BackupSecondary.DbFolder}/{result.FileName}";
        Upload(except: archive);
        var manifest = BackupSetManifests.Read(BackupSetManifests.PathOf(Target, BackupSetManifests.IdOf(result.FileName))).ShouldNotBeNull();
        var list = BackupSetManifests.ParseList(File.ReadAllBytes(BackupSetManifests.FullPath(Synced, manifest.DocumentLists[0].Path)!)).ShouldNotBeNull();
        var changed = list.Files[0].Path;
        _graph.Put($"{CloudFolder}/{changed}", RandomNumberGenerator.GetBytes(64));

        var pass = await Check().ConfirmAsync(Target, Latest(), Ct);

        pass.Confirmed.ShouldBeFalse();
        pass.Problem.ShouldBe($"4 of its 6 files are confirmed in OneDrive; 1 are not there yet (the first, {archive}); 1 differ from the server's copy (the first, {changed}).");

        Upload();
        (await Check().ConfirmAsync(Target, Latest(), Ct)).Confirmed.ShouldBeTrue("once OneDrive has uploaded them");
    }

    [Fact]
    public async Task A_large_backup_is_confirmed_over_several_passes_and_nothing_confirmed_is_asked_about_again()
    {
        _options.Backup.SyncedFolder.CloudConfirmBatch = 3;
        AddDocuments(5);
        await NightAsync(-1);
        Upload();

        // Nine files, three a pass; each pass a new check, as after a restart: what was confirmed is kept beside the backups.
        var passes = new List<BackupCloudCheckRun>();
        do
        {
            passes.Add(await Check().ConfirmAsync(Target, Latest(), Ct));
        }
        while (!passes[^1].Confirmed && passes.Count < 10);

        passes.Select(p => (p.Confirmed, p.Asked)).ShouldBe([(false, 3), (false, 3), (true, 3)]);
        passes[0].Problem.ShouldBe("3 of its 9 files are confirmed in OneDrive; the rest are asked about in the next passes.");
        File.Exists(Path.Combine(_directories.Backups, BackupCloudCheck.StateFileName)).ShouldBeTrue();
        Directory.EnumerateFiles(Synced, BackupCloudCheck.StateFileName, SearchOption.AllDirectories).ShouldBeEmpty("nothing of the check's own goes in the synced folder");
        var firstDocuments = DocumentsOf(Latest());

        // The next backup shares the first one's list, confirmed whole: only its own manifest, files, list and document are asked about.
        AddDocuments(1);
        await NightAsync(0);
        Upload();
        var before = _graph.Requests.Count;
        var next = new[] { await Check().ConfirmAsync(Target, Latest(), Ct), await Check().ConfirmAsync(Target, Latest(), Ct) };

        next.Select(p => (p.Confirmed, p.Asked)).ShouldBe([(false, 3), (true, 2)]);
        _graph.Requests.Skip(before).Where(r => r.Uri.Host == "graph.microsoft.com")
            .ShouldNotContain(r => firstDocuments.Any(d => r.Uri.AbsolutePath.Contains(d, StringComparison.Ordinal)), "the first backup's documents were confirmed with their list");
    }

    [Fact]
    public async Task A_manifest_that_is_not_the_one_latest_json_names_is_not_trusted()
    {
        AddDocuments(1);
        await NightAsync(0);
        Upload();
        var latest = Latest();
        var path = BackupSetManifests.FullPath(Synced, latest.Manifest)!;
        File.WriteAllBytes(path, [.. File.ReadAllBytes(path), (byte)' ']);

        var refused = await Should.ThrowAsync<InvalidDataException>(() => Check().ConfirmAsync(Target, latest, Ct));

        refused.Message.ShouldContain("not the one in the synced folder");
        _graph.Requests.ShouldNotContain(r => r.Uri.Host == "graph.microsoft.com", "nothing is asked about a manifest not trusted");
    }

    [Fact]
    public void The_cloud_check_needs_a_synced_folder_a_path_in_onedrive_and_the_document_copys_app_registration()
    {
        BackupCloudCheck.IsConfigured(_options).ShouldBeTrue();
        BackupCloudCheck.IsConfigured(new PlatformOptions()).ShouldBeFalse();

        _options.Backup.SyncedFolder.CloudPath = null;
        BackupCloudCheck.IsConfigured(_options).ShouldBeFalse("no path in OneDrive");
        _options.Backup.SyncedFolder.CloudPath = CloudFolder;
        _options.Backup.SecondaryKind = BackupSecondaryKind.Disk;
        BackupCloudCheck.IsConfigured(_options).ShouldBeFalse("a disk is not synced");
        _options.Backup.SecondaryKind = BackupSecondaryKind.SyncedFolder;
        _options.DocumentCopy = new DocumentCopyOptions();
        BackupCloudCheck.IsConfigured(_options).ShouldBeFalse("no app registration");
    }

    /// <summary>What the OneDrive client would have uploaded by now: every file in the synced folder but <paramref name="except"/>.</summary>
    private void Upload(string? except = null)
    {
        foreach (var file in Directory.EnumerateFiles(Synced, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(Synced, file).Replace(Path.DirectorySeparatorChar, '/');
            if (relative != except)
            {
                _graph.Put($"{CloudFolder}/{relative}", File.ReadAllBytes(file));
            }
        }
    }

    private BackupSetLatest Latest() => BackupSetManifests.ReadLatest(BackupSetManifests.LatestPath(Target)).ShouldNotBeNull();

    private List<string> DocumentsOf(BackupSetLatest latest)
    {
        var manifest = BackupSetManifests.Read(BackupSetManifests.FullPath(Synced, latest.Manifest)!).ShouldNotBeNull();
        return [.. manifest.DocumentLists.SelectMany(l => BackupSetManifests.ParseList(File.ReadAllBytes(BackupSetManifests.FullPath(Synced, l.Path)!))!.Files)
            .Select(d => Path.GetFileName(d.Path))];
    }

    private BackupCloudCheck Check()
    {
        var options = Options.Create(_options);
        var folder = new OneDriveFolder(options, new GraphTokens(options, _graph.Clients(), _graph.Store(), TimeProvider.System), _graph.Clients());
        return new BackupCloudCheck(Substitute.For<IDbContextFactory<HospitalDbContext>>(), options, _directories, folder, TimeProvider.System,
            NullLogger<BackupCloudCheck>.Instance);
    }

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
