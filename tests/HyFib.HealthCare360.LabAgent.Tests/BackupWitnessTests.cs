using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HyFib.HealthCare360.Platform.Jobs;
using Microsoft.Extensions.Logging.Abstractions;

namespace HyFib.HealthCare360.LabAgent.Tests;

/// <summary>
/// The lab PC's backup witness (SRS BKS-04; how long its vault keeps a backup, BKS-07) against folders of the test's own:
/// a synced folder laid out as the server writes it, with the server's own manifests, lists and latest.json
/// (<see cref="BackupSetManifests"/>), and the vault. Whether a file is online-only is the test's to say
/// (<see cref="FakeFiles"/>), as Windows' attribute of a OneDrive placeholder is not on this machine; every file the
/// witness opens is counted.
/// </summary>
public sealed class BackupWitnessTests : IDisposable
{
    private static readonly DateTimeOffset Monday = new(2027, 1, 11, 1, 30, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "hc360-agent-tests", "witness-" + Guid.NewGuid().ToString("N"));
    private readonly FakeFiles _files = new();
    private readonly FixedTime _time = new(Monday.AddHours(3));

    public BackupWitnessTests()
    {
        Synced = new SyncedFolder(Path.Combine(_folder, "OneDrive - Nana Hospitals", "HC360-Backups"));
        Settings = new BackupWitnessSettings { SyncedFolder = Synced.Root, VaultDirectory = Path.Combine(_folder, "HC360-Vault") };
    }

    private SyncedFolder Synced { get; }

    private BackupWitnessSettings Settings { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task Finds_the_newest_backup_whole_keeps_it_in_the_vault_and_reports_it_as_the_server_reads_it()
    {
        var documents = Synced.Documents(3);
        var backup = Synced.Backup(Monday, documents);

        var pass = await RunAsync();

        pass.Problems.ShouldBeEmpty();
        (pass.NewestBackupId, pass.VerifiedBackupId, pass.VerifiedManifestSha256).ShouldBe((backup.Id, backup.Id, backup.ManifestSha256));
        pass.VerifiedAt.ShouldBe(_time.GetUtcNow(), "when the vault took it in");
        pass.FilesVerified.ShouldBe(7, "the manifest, the archive and its list of documents, one document list and three documents");
        pass.BytesVerified.ShouldBe(backup.Bytes);
        (pass.VaultSets, pass.VaultBytes, pass.VaultQuotaBytes, pass.NotDownloaded).ShouldBe((1, backup.Bytes, 120L << 30, 0));

        // The server takes the report as it is sent.
        var sent = JsonSerializer.Deserialize<BackupWitnessReportRequest>(JsonSerializer.Serialize(pass.ToReport("1.4.0"), Web), Web)!;
        new BackupWitnessReportRequestValidator().Validate(sent).IsValid.ShouldBeTrue();
        (sent.VerifiedBackupId, sent.VerifiedManifestSha256, sent.FilesVerified, sent.BytesVerified, sent.VaultSets, sent.AgentVersion)
            .ShouldBe((backup.Id, backup.ManifestSha256, 7, backup.Bytes, 1, "1.4.0"));

        // A second pass with nothing new reads no document again: the vault holds them, checked as they were copied in.
        _files.Opened.Clear();
        (await RunAsync()).VerifiedBackupId.ShouldBe(backup.Id);
        _files.Opened.ShouldNotContain(p => p.StartsWith(Path.Combine(Synced.Root, "files", "blobs"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Keeps_the_documents_consecutive_backups_share_once()
    {
        var documents = Synced.Documents(3);
        var first = Synced.Backup(Monday, documents);
        await RunAsync();
        var second = Synced.Backup(Monday.AddDays(1), [.. documents, .. Synced.Documents(1)]);
        _files.Opened.Clear();

        var pass = await RunAsync();

        pass.Problems.ShouldBeEmpty();
        (pass.NewestBackupId, pass.VerifiedBackupId, pass.VaultSets).ShouldBe((second.Id, second.Id, 2));
        var objects = Directory.EnumerateFiles(Path.Combine(Settings.VaultDirectory!, BackupVault.ObjectsFolder), "*", SearchOption.AllDirectories).ToList();
        objects.Count.ShouldBe(12, "two manifests, two archives, two lists of documents, two document lists, and the four documents once each");
        pass.VaultBytes.ShouldBe(objects.Sum(o => new FileInfo(o).Length));
        pass.VaultBytes.ShouldBeLessThan(first.Bytes + second.Bytes);
        foreach (var shared in documents)
        {
            _files.Opened.ShouldNotContain(Synced.PathOf(shared), "a document the vault holds already is not read again");
        }
    }

    [Fact]
    public async Task A_backup_with_a_file_missing_cut_short_or_changed_is_not_whole_and_the_newest_whole_one_is_kept()
    {
        var older = Synced.Backup(Monday, Synced.Documents(2));
        await RunAsync();
        var documents = Synced.Documents(2);
        var newer = Synced.Backup(Monday.AddDays(1), documents);
        var document = Synced.PathOf(documents[0]);
        var bytes = File.ReadAllBytes(document);
        File.Delete(document);

        var missing = await RunAsync();
        missing.VerifiedBackupId.ShouldBe(older.Id, "the newest backup the vault holds whole");
        missing.NewestBackupId.ShouldBe(newer.Id);
        missing.Problems.ShouldHaveSingleItem().ShouldBe($"Backup {newer.Id} is not whole on this PC: 1 of its 6 files are not here yet (the first, {documents[0].Path}).");

        bytes[0] ^= 0xFF;
        File.WriteAllBytes(document, bytes);
        (await RunAsync()).Problems.ShouldHaveSingleItem().ShouldBe($"Backup {newer.Id} is not whole on this PC: 1 differ from what the server wrote (the first, {documents[0].Path}).");

        bytes[0] ^= 0xFF;
        File.WriteAllBytes(document, bytes);
        var archive = Synced.PathOf(newer.Archive);
        File.WriteAllBytes(archive, File.ReadAllBytes(archive)[..100]);
        var cut = await RunAsync();
        cut.Problems.ShouldHaveSingleItem().ShouldContain($"1 differ from what the server wrote (the first, {newer.Archive.Path})");
        (cut.VerifiedBackupId, cut.VaultSets).ShouldBe((older.Id, 1));
    }

    [Fact]
    public async Task An_online_only_file_is_never_read_and_is_reported_as_not_downloaded()
    {
        var documents = Synced.Documents(3);
        var backup = Synced.Backup(Monday, documents);
        _files.OnlineOnly.Add(Synced.PathOf(documents[0]));
        _files.OnlineOnly.Add(Synced.PathOf(documents[2]));

        var pass = await RunAsync();

        pass.NotDownloaded.ShouldBe(2);
        pass.VerifiedBackupId.ShouldBeNull("nothing is whole on this PC yet");
        pass.Problems.ShouldHaveSingleItem().ShouldBe($"Backup {backup.Id} is not whole on this PC: 2 are online-only (set the folder to \"Always keep on this device\").");
        _files.Opened.ShouldNotContain(Synced.PathOf(documents[0]));
        _files.Opened.ShouldNotContain(Synced.PathOf(documents[2]));

        _files.OnlineOnly.Add(Path.Combine(Synced.Root, "db", "latest.json"));
        (await RunAsync()).NotDownloaded.ShouldBe(3, "latest.json too, counted once with the two documents");
    }

    [Fact]
    public async Task Each_file_is_read_once_while_it_is_unchanged_and_again_once_it_changes()
    {
        var documents = Synced.Documents(3);
        var backup = Synced.Backup(Monday, documents);
        File.Delete(Synced.PathOf(documents[2]));

        (await RunAsync()).VerifiedBackupId.ShouldBeNull();
        _files.Opened.ShouldContain(Synced.PathOf(documents[0]));
        _files.Opened.ShouldContain(Synced.PathOf(backup.Archive));

        _files.Opened.Clear();
        (await RunAsync()).VerifiedBackupId.ShouldBeNull();
        _files.Opened.ShouldNotContain(Synced.PathOf(documents[0]), "its SHA-256 is known by its path, size and time of change");
        _files.Opened.ShouldNotContain(Synced.PathOf(backup.Archive));

        _files.Opened.Clear();
        File.SetLastWriteTimeUtc(Synced.PathOf(documents[0]), DateTime.UtcNow.AddMinutes(5));
        (await RunAsync()).VerifiedBackupId.ShouldBeNull();
        _files.Opened.Count(p => p == Synced.PathOf(documents[0])).ShouldBe(1, "OneDrive changed it: it is read again");
        _files.Opened.ShouldNotContain(Synced.PathOf(backup.Archive));
    }

    [Fact]
    public async Task A_pc_that_syncs_only_db_checks_and_keeps_the_backups_own_files()
    {
        var backup = Synced.Backup(Monday, Synced.Documents(2));
        Directory.Delete(Path.Combine(Synced.Root, "files"), recursive: true);
        Settings.DatabaseOnly = true;

        var pass = await RunAsync();

        pass.Problems.ShouldBeEmpty();
        (pass.DatabaseOnly, pass.VerifiedBackupId, pass.FilesVerified).ShouldBe((true, backup.Id, 3), "the manifest, the archive and its list of documents");
        pass.BytesVerified.ShouldBe(backup.OwnBytes);
    }

    [Fact]
    public async Task No_manifest_but_the_one_latest_json_names_is_trusted_nor_one_that_does_not_read()
    {
        var older = Synced.Backup(Monday, Synced.Documents(1));
        var newer = Synced.Backup(Monday.AddDays(1), Synced.Documents(1));
        Synced.Latest(newer.Id, new string('b', 64));
        File.WriteAllText(Path.Combine(Synced.Root, "db", "manifests", "hc360-20270113-013000-scheduled.manifest.json"), "encrypted by ransomware");

        var pass = await RunAsync();

        pass.VerifiedBackupId.ShouldBe(older.Id);
        pass.Problems.ShouldBe([
            "db/manifests/hc360-20270113-013000-scheduled.manifest.json is not a manifest this agent reads.",
            $"db/manifests/{newer.Id}.manifest.json is not the manifest db/latest.json names: it is not trusted.",
        ]);
    }

    [Fact]
    public void The_vault_keeps_the_newest_backups_within_its_quota_each_file_once_and_never_the_newest_it_holds()
    {
        var root = Settings.VaultDirectory!;
        VaultSet Set(int day, params VaultEntry[] files) =>
            new(1, $"hc360-202701{day:00}-013000-scheduled", Monday.AddDays(day - 11), new string('c', 64), false, Monday, files);
        VaultEntry Entry(string name, long size) => new($"files/blobs/{name}.blob", size, Sha(name));

        var shared = Entry("shared", 600);
        var sets = new[] { Set(11, shared, Entry("a", 100)), Set(12, shared, Entry("b", 100)), Set(13, shared, Entry("c", 300)) };
        BackupVault.Plan(sets, 1_000).Select(s => s.BackupId).ShouldBe([sets[2].BackupId, sets[1].BackupId], "600 + 300 + 100 fit, the 100 more of the oldest do not");
        BackupVault.Plan(sets, 1_100).Count.ShouldBe(3, "the shared file is counted once");
        BackupVault.Plan(sets, 10).ShouldHaveSingleItem().ShouldBe(sets[2], "the newest is kept even beyond the quota");

        foreach (var set in sets)
        {
            Hold(root, set);
        }

        var vault = BackupVault.Open(root);
        vault.Retain(1_000).Select(s => s.BackupId).ShouldBe([sets[2].BackupId, sets[1].BackupId]);
        vault.ReadSets().Count.ShouldBe(2);
        vault.Has(Sha("a"), 100).ShouldBeFalse("only the oldest needed it");
        File.Exists(vault.ObjectPath(Sha("a"))).ShouldBeFalse();
        vault.Has(Sha("shared"), 600).ShouldBeTrue();
        vault.Bytes.ShouldBe(1_000);

        // Room is made before a new backup is copied in, but the newest held stays until the new one is whole in the vault.
        var big = Set(14, Entry("d", 900));
        vault.MakeRoom(big, 1_000);
        vault.ReadSets().ShouldHaveSingleItem().BackupId.ShouldBe(sets[2].BackupId);
        Hold(root, big);
        vault = BackupVault.Open(root);
        vault.Retain(1_000).ShouldHaveSingleItem().BackupId.ShouldBe(big.BackupId);
        vault.Bytes.ShouldBe(900);
    }

    [Fact]
    public async Task The_vault_keeps_no_backup_made_longer_ago_than_the_server_keeps_its_own_but_the_newest_it_holds()
    {
        var root = Settings.VaultDirectory!;
        var now = _time.GetUtcNow();
        VaultSet Set(int daysAgo, string name) =>
            new(1, $"hc360-{now.AddDays(-daysAgo):yyyyMMdd}-013000-scheduled", now.AddDays(-daysAgo), new string('c', 64), true, now, [new VaultEntry($"db/{name}.hc360bak", 100, Sha(name))]);

        var sets = new[] { Set(400, "a"), Set(200, "b"), Set(10, "c") };
        BackupVault.Plan(sets, 1_000_000, now.AddDays(-342)).Select(s => s.BackupId).ShouldBe([sets[2].BackupId, sets[1].BackupId], "the one made 400 days ago is past 342");
        BackupVault.Plan(sets, 1_000_000, now).ShouldHaveSingleItem().ShouldBe(sets[2], "the newest is kept whatever its age");
        BackupVault.Plan(sets, 1_000_000).Count.ShouldBe(3, "the quota alone while the server has not said");

        // The server's answer to a report is recorded in the vault, and the next pass keeps to it.
        foreach (var set in sets)
        {
            Hold(root, set);
        }

        using var worker = new BackupWitnessWorker(new AgentPaths(Path.Combine(_folder, "agent.json")), _files, _time, NullLoggerFactory.Instance);
        worker.Keep(new BackupWitnessAnswer(null), Settings);
        BackupVault.Open(root).KeepDays().ShouldBeNull("a server that does not say");
        worker.Keep(new BackupWitnessAnswer(0), Settings);
        BackupVault.Open(root).KeepDays().ShouldBeNull("nor one that says nothing a vault can keep to");
        worker.Keep(new BackupWitnessAnswer(342), Settings);
        BackupVault.Open(root).KeepDays().ShouldBe(342);

        (await RunAsync()).VaultSets.ShouldBe(2);
        var vault = BackupVault.Open(root);
        vault.ReadSets().Select(s => s.BackupId).ShouldBe([sets[2].BackupId, sets[1].BackupId]);
        vault.Has(Sha("a"), 100).ShouldBeFalse("its files go with it");

        File.WriteAllText(Path.Combine(root, BackupVault.KeepFileName), "not json");
        vault.KeepDays().ShouldBeNull("a file that does not read is no limit");
    }

    [Fact]
    public async Task A_backup_written_out_of_the_vault_is_as_the_synced_folder_had_it_and_a_damaged_one_is_refused()
    {
        var backup = Synced.Backup(Monday, Synced.Documents(2));
        Synced.Sidecar(BackupVault.ErasureLedgerFileName, "erasure 1\nerasure 2\n");
        Synced.Sidecar(BackupVault.HighWaterMarkFileName, """{"format":1,"marks":[]}""");
        await RunAsync();
        Synced.Sidecar(BackupVault.ErasureLedgerFileName, "erasure 2\nerasure 3\n");
        Synced.Sidecar(BackupVault.HighWaterMarkFileName, "not json");
        (await RunAsync()).Problems.ShouldBe(["db/number-series-high-water-mark.json does not read as JSON: the vault keeps the copy it has."]);
        File.WriteAllBytes(Path.Combine(Synced.Root, "db", BackupVault.ErasureLedgerFileName), [0xC3, 0x28, 0xFF]);
        (await RunAsync()).Problems.ShouldBe([
            "db/erasure-ledger.log is not text: the vault keeps the copy it has.",
            "db/number-series-high-water-mark.json does not read as JSON: the vault keeps the copy it has.",
        ]);

        var target = Path.Combine(_folder, "restore");
        var (exit, output, error) = await RestoreAsync("--vault", Settings.VaultDirectory!, "--to", target);

        (exit, error).ShouldBe((0, string.Empty));
        backup.Files.Count.ShouldBe(6, "the manifest, the archive, its references, the list of documents and the 2 documents");
        output.ShouldContain($"Backup {backup.Id} is in {target}: 6 files");
        output.ShouldContain($"Restore-HC360.ps1 -BackupFile \"{Path.Combine(target, "db", backup.Id + ".hc360bak")}\"");
        foreach (var file in backup.Files)
        {
            File.ReadAllBytes(Path.Combine(target, file.Path)).ShouldBe(File.ReadAllBytes(Synced.PathOf(file)), file.Path);
        }

        File.ReadAllText(Path.Combine(target, "db", BackupVault.ErasureLedgerFileName)).ShouldBe("erasure 1\nerasure 2\nerasure 3\n", "lines are only ever added");
        File.ReadAllText(Path.Combine(target, "db", BackupVault.HighWaterMarkFileName)).ShouldBe("""{"format":1,"marks":[]}""");

        (await RestoreAsync("--vault", Settings.VaultDirectory!, "--to", target)).Error.ShouldContain("is not empty");
        (await RestoreAsync("--vault", Settings.VaultDirectory!, "--to", Path.Combine(_folder, "other"), "--backup", "hc360-20270101-013000-scheduled"))
            .Error.ShouldContain($"it holds {backup.Id}");

        var vault = BackupVault.Open(Settings.VaultDirectory!);
        var damaged = vault.ObjectPath(backup.Archive.Sha256);
        var content = File.ReadAllBytes(damaged);
        content[^1] ^= 0xFF;
        File.WriteAllBytes(damaged, content);
        var refused = await RestoreAsync("--vault", Settings.VaultDirectory!, "--to", Path.Combine(_folder, "again"));
        refused.Exit.ShouldBe(1);
        refused.Error.ShouldContain($"{backup.Archive.Path} does not hold what the vault took in: its SHA-256 differs.");
    }

    [Fact]
    public void The_witness_command_saves_its_settings_beside_agent_json_and_refuses_a_vault_onedrive_would_reach()
    {
        var config = Path.Combine(_folder, "ProgramData", "agent.json");
        var vault = Path.Combine(_folder, "HC360-Vault");

        var (exit, output, error) = Witness("--config", config, "--synced-folder", Synced.Root, "--vault", vault, "--quota-gb", "80", "--database-only");

        (exit, error).ShouldBe((0, string.Empty));
        output.ShouldContain($"checks {Synced.Root} every 60 minutes, and keeps the backups it finds whole in {vault}, within 80 GB");
        output.ShouldContain("sync only the backups' db folder");
        output.ShouldContain("OneDrive has not brought");
        Directory.Exists(vault).ShouldBeTrue();
        var saved = BackupWitnessSettings.Load(Path.Combine(_folder, "ProgramData", BackupWitnessSettings.FileName)).ShouldNotBeNull();
        (saved.SyncedFolder, saved.VaultDirectory, saved.VaultQuotaGb, saved.DatabaseOnly, saved.Problem()).ShouldBe((Synced.Root, vault, 80, true, null));

        Witness("--config", config, "--synced-folder", Synced.Root, "--vault", Path.Combine(Synced.Root, "vault")).Error.ShouldContain("must not be one inside the other");
        Witness("--config", config, "--synced-folder", Synced.Root, "--vault", Path.Combine(_folder, "OneDrive - Personal", "Vault")).Error.ShouldContain("is in a OneDrive folder");
        Witness("--config", config, "--synced-folder", Synced.Root, "--vault", vault, "--quota-gb", "0").Error.ShouldContain("from 1 to 100000");
        Witness("--config", config, "--synced-folder", Synced.Root, "--vault", vault, "--quota-gb", "lots").Error.ShouldContain("whole GB");
        Witness("--config", config, "--vault", vault).Error.ShouldContain("-BackupSyncedFolder");
        Witness("--config", config, "--synced-folder", "OneDrive\\HC360-Backups", "--vault", vault).Exit.ShouldBe(1);

        Witness("--config", config, "--off").Output.ShouldContain("The backup witness is off");
        File.Exists(Path.Combine(_folder, "ProgramData", BackupWitnessSettings.FileName)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_pass_that_cannot_look_says_why_and_the_report_stays_within_what_the_server_takes()
    {
        (await RunAsync(new BackupWitnessSettings { SyncedFolder = Synced.Root })).Problems.ShouldHaveSingleItem().ShouldContain("-BackupVaultDir");
        (await RunAsync()).Problems.ShouldHaveSingleItem().ShouldContain($"The synced folder {Synced.Root} is not on this PC");

        Directory.Delete(Settings.VaultDirectory!, recursive: true);
        File.WriteAllText(Settings.VaultDirectory!, "a file where the vault should be");
        using var worker = new BackupWitnessWorker(new AgentPaths(Path.Combine(_folder, "agent.json")), _files, _time, NullLoggerFactory.Instance);
        var failed = await worker.PassAsync(new BackupWitness(_files, _time, NullLogger.Instance), Settings, Ct);
        failed.Problems.ShouldHaveSingleItem().ShouldStartWith("The backup witness could not finish its check:");

        var report = (failed with { Problems = [.. Enumerable.Range(0, 60).Select(i => $"Problem {i} " + new string('x', 600)), "   "] }).ToReport(new string('9', 80));
        report.Problems.Count.ShouldBe(BackupWitnessProtocol.MaxProblems);
        report.Problems.ShouldAllBe(p => p.Length == BackupWitnessProtocol.MaxProblemLength && p.EndsWith('…'));
        var sent = JsonSerializer.Deserialize<BackupWitnessReportRequest>(JsonSerializer.Serialize(report, Web), Web)!;
        new BackupWitnessReportRequestValidator().Validate(sent).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Reports_to_the_path_the_server_serves_with_the_same_credential_headers_and_limits()
    {
        ("/" + AgentProtocol.BackupWitnessPath).ShouldBe(BackupWitnessProtocol.ReportPath);
        AgentProtocol.DeviceIdHeader.ShouldBe(BackupWitnessProtocol.DeviceIdHeader);
        AgentProtocol.DeviceKeyHeader.ShouldBe(BackupWitnessProtocol.DeviceKeyHeader);
        (BackupWitnessReport.MaxProblems, BackupWitnessReport.MaxProblemLength).ShouldBe((BackupWitnessProtocol.MaxProblems, BackupWitnessProtocol.MaxProblemLength));
        (WitnessFormat.Format, WitnessFormat.ManifestsFolder, WitnessFormat.ManifestExtension, WitnessFormat.LatestFileName)
            .ShouldBe((BackupSetManifests.Format, BackupSetManifests.FolderName, BackupSetManifests.Extension, BackupSetManifests.LatestFileName));
        (BackupVault.ErasureLedgerFileName, BackupVault.HighWaterMarkFileName)
            .ShouldBe((ErasureLedgerFiles.FileName, HyFib.HealthCare360.Platform.Numbering.NumberSeriesHighWaterMark.FileName));

        // The server's answer reads as the agent's, and gives no more days than the vault takes.
        JsonSerializer.Deserialize<BackupWitnessAnswer>(JsonSerializer.Serialize(new HyFib.HealthCare360.Platform.Jobs.BackupWitnessAnswer(342), Web), Web)
            .ShouldBe(new BackupWitnessAnswer(342));
        BackupVault.MaxKeepDays.ShouldBeGreaterThanOrEqualTo(HyFib.HealthCare360.Platform.Hosting.BackupRetentionOptions.MaxLongestDays);
    }

    private Task<WitnessPass> RunAsync(BackupWitnessSettings? settings = null) =>
        new BackupWitness(_files, _time, NullLogger.Instance).RunAsync(settings ?? Settings, Ct);

    private (int Exit, string Output, string Error) Witness(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = WitnessCommand.Run(args, output, error, _files);
        return (exit, output.ToString(), error.ToString());
    }

    private static async Task<(int Exit, string Output, string Error)> RestoreAsync(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await WitnessCommand.RestoreAsync(args, output, error, Ct);
        return (exit, output.ToString(), error.ToString());
    }

    /// <summary>Puts <paramref name="set"/> in the vault at <paramref name="root"/> as the witness leaves it: each object, then the set.</summary>
    private static void Hold(string root, VaultSet set)
    {
        var vault = BackupVault.Open(root);
        foreach (var file in set.Files)
        {
            var path = vault.ObjectPath(file.Sha256);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[file.Size]);
        }

        vault.Save(set);
    }

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>A backup as the server leaves it in the synced folder, and the files it needs.</summary>
    private sealed record Written(string Id, string ManifestSha256, BackupSetFile Archive, IReadOnlyList<BackupSetFile> Files, long OwnBytes)
    {
        public long Bytes => Files.DistinctBy(f => f.Sha256).Sum(f => f.Size);
    }

    /// <summary>The synced folder, written as the server writes it (<see cref="BackupSetManifests"/>).</summary>
    private sealed class SyncedFolder(string root)
    {
        public string Root { get; } = root;

        public string PathOf(BackupSetFile file) => Path.Combine(Root, file.Path.Replace('/', Path.DirectorySeparatorChar));

        public IReadOnlyList<BackupSetFile> Documents(int count) =>
            [.. Enumerable.Range(0, count).Select(_ =>
            {
                var content = RandomNumberGenerator.GetBytes(RandomNumberGenerator.GetInt32(200, 4_000));
                var sha = Convert.ToHexStringLower(SHA256.HashData(content));
                return Write($"files/blobs/{sha[..2]}/{sha[2..4]}/{sha}.blob", content);
            })];

        /// <summary>A backup made at <paramref name="at"/> needing <paramref name="documents"/>: its archive, its list of documents, one document list, its manifest and latest.json.</summary>
        public Written Backup(DateTimeOffset at, IReadOnlyList<BackupSetFile> documents)
        {
            var id = $"hc360-{at:yyyyMMdd-HHmmss}-scheduled";
            var archive = Write($"db/{id}.hc360bak", RandomNumberGenerator.GetBytes(20_000));
            var references = Write($"db/{id}.refs", RandomNumberGenerator.GetBytes(300));
            var listBytes = BackupSetManifests.Serialize(new BackupSetDocumentList(BackupSetManifests.Format, documents));
            var list = Write($"files/lists/{Convert.ToHexStringLower(SHA256.HashData(listBytes))}.json", listBytes);
            var manifest = new BackupSetManifest(BackupSetManifests.Format, id, "installation", "scheduled", at, at.AddMinutes(20), [archive, references], [list],
                documents.Count, documents.Sum(d => d.Size));
            var manifestFile = Write($"db/manifests/{id}.manifest.json", BackupSetManifests.Serialize(manifest));
            Latest(id, manifestFile.Sha256);
            return new Written(id, manifestFile.Sha256, archive, [manifestFile, archive, references, list, .. documents], manifestFile.Size + archive.Size + references.Size);
        }

        public void Latest(string id, string manifestSha256) =>
            File.WriteAllBytes(Path.Combine(Root, "db", "latest.json"), JsonSerializer.SerializeToUtf8Bytes(
                new BackupSetLatest(BackupSetManifests.Format, id, $"db/manifests/{id}.manifest.json", manifestSha256, DateTimeOffset.UtcNow), Web));

        public void Sidecar(string name, string content) => File.WriteAllText(Path.Combine(Root, "db", name), content);

        private BackupSetFile Write(string relative, byte[] content)
        {
            var path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, content);
            return new BackupSetFile(relative, content.Length, Convert.ToHexStringLower(SHA256.HashData(content)), "AAAAAAAAAAAAAAAAAAAAAAAAAAA=");
        }
    }

    /// <summary>This machine's disk, with the files the test says are online-only, and every file opened counted.</summary>
    private sealed class FakeFiles : IWitnessFiles
    {
        public HashSet<string> OnlineOnly { get; } = new(StringComparer.Ordinal);

        public List<string> Opened { get; } = [];

        public bool IsOnlineOnly(string path) => OnlineOnly.Contains(Path.GetFullPath(path));

        public Stream OpenRead(string path)
        {
            Opened.Add(Path.GetFullPath(path));
            return File.OpenRead(path);
        }

        public long FreeBytes(string directory) => 500L << 30;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
