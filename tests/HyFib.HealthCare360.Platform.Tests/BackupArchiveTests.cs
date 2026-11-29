using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Jobs;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.AspNetCore.DataProtection;

namespace HyFib.HealthCare360.Platform.Tests;

public sealed class BackupArchiveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task An_archive_carries_the_database_the_key_and_the_documents()
    {
        var source = Machine("source");
        var key = RandomNumberGenerator.GetBytes(32);
        var dump = WriteDump(source);
        WriteDocument(source, "2026/09/a.bin", 10);
        WriteDocument(source, "2026/10/b.bin", 20);
        var documents = BackupArchive.ListDocuments(source.Files);

        var payload = new MemoryStream();
        await BackupArchive.WriteAsync(payload, Manifest(key, documents), key, [], null, dump, source.Files, documents, CancellationToken.None);
        payload.Position = 0;

        var target = Machine("target");
        var dumpOut = Path.Combine(target.Temp, "restored.dump");
        var contents = await BackupArchive.ReadAsync(payload, new BackupReadTargets(dumpOut, target.Files), CancellationToken.None);

        contents.MasterKey.ShouldBe(key);
        contents.DocumentCount.ShouldBe(2);
        contents.Manifest.Migrations.ShouldBe(["20260928102924_InitialCreate"]);
        File.ReadAllBytes(dumpOut).ShouldBe(File.ReadAllBytes(dump));
        File.ReadAllBytes(Path.Combine(target.Files, "2026", "10", "b.bin")).ShouldBe(File.ReadAllBytes(Path.Combine(source.Files, "2026", "10", "b.bin")));
    }

    [Fact]
    public void Documents_are_listed_with_forward_slashes_in_a_stable_order()
    {
        var machine = Machine("m");
        WriteDocument(machine, "2026/10/b.bin", 3);
        WriteDocument(machine, "2026/09/a.bin", 5);

        BackupArchive.ListDocuments(machine.Files).ShouldBe([new BackupDocument("2026/09/a.bin", 5), new BackupDocument("2026/10/b.bin", 3)]);
        BackupArchive.ListDocuments(Path.Combine(_root, "missing")).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_archive_missing_a_document_its_manifest_lists_is_refused()
    {
        var source = Machine("source");
        var key = RandomNumberGenerator.GetBytes(32);
        var dump = WriteDump(source);
        WriteDocument(source, "2026/09/a.bin", 10);
        var documents = BackupArchive.ListDocuments(source.Files);

        var payload = new MemoryStream();
        await BackupArchive.WriteAsync(payload, Manifest(key, documents) with { DocumentCount = 2 }, key, [], null, dump, source.Files, documents, CancellationToken.None);
        payload.Position = 0;

        var ex = await Should.ThrowAsync<InvalidDataException>(() => BackupArchive.ReadAsync(payload, new BackupReadTargets(), CancellationToken.None));
        ex.Message.ShouldContain("manifest lists 2");
    }

    [Fact]
    public async Task A_key_that_does_not_match_the_manifest_is_refused()
    {
        var source = Machine("source");
        var key = RandomNumberGenerator.GetBytes(32);
        var dump = WriteDump(source);

        var payload = new MemoryStream();
        await BackupArchive.WriteAsync(payload, Manifest(RandomNumberGenerator.GetBytes(32), []), key, [], null, dump, source.Files, [], CancellationToken.None);
        payload.Position = 0;

        var ex = await Should.ThrowAsync<InvalidDataException>(() => BackupArchive.ReadAsync(payload, new BackupReadTargets(), CancellationToken.None));
        ex.Message.ShouldContain("does not match its manifest");
    }

    [Fact]
    public async Task An_archive_escrows_the_audit_seal_key_and_refuses_one_missing_or_not_its_own()
    {
        var source = Machine("source");
        var key = RandomNumberGenerator.GetBytes(32);
        var sealKey = RandomNumberGenerator.GetBytes(32);
        var dump = WriteDump(source);
        var manifest = Manifest(key, []) with { AuditSealKey = FieldMasterKey.Fingerprint(sealKey) };

        var payload = new MemoryStream();
        await BackupArchive.WriteAsync(payload, manifest, key, [], sealKey, dump, source.Files, [], CancellationToken.None);
        payload.Position = 0;
        (await BackupArchive.ReadAsync(payload, new BackupReadTargets(), CancellationToken.None)).AuditSealKey.ShouldBe(sealKey);

        var missing = new MemoryStream();
        await BackupArchive.WriteAsync(missing, manifest, key, [], null, dump, source.Files, [], CancellationToken.None);
        missing.Position = 0;
        (await Should.ThrowAsync<InvalidDataException>(() => BackupArchive.ReadAsync(missing, new BackupReadTargets(), CancellationToken.None)))
            .Message.ShouldContain("audit seal key its manifest lists is missing");

        var other = new MemoryStream();
        await BackupArchive.WriteAsync(other, manifest, key, [], RandomNumberGenerator.GetBytes(32), dump, source.Files, [], CancellationToken.None);
        other.Position = 0;
        (await Should.ThrowAsync<InvalidDataException>(() => BackupArchive.ReadAsync(other, new BackupReadTargets(), CancellationToken.None)))
            .Message.ShouldContain("audit seal key in the backup does not match its manifest");
    }

    [Theory]
    [InlineData("files/../../keys/field-master.key")]
    [InlineData("files//2026/a.bin")]
    [InlineData("files/C:/Windows/a.bin")]
    [InlineData("config/hc360.settings.json")]
    public async Task An_entry_that_could_write_outside_the_restore_folders_is_refused(string name)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var payload = new MemoryStream();
        await using (var tar = new TarWriter(payload, TarEntryFormat.Pax, leaveOpen: true))
        {
            await WriteEntryAsync(tar, BackupArchive.ManifestEntry, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Manifest(key, []), new JsonSerializerOptions(JsonSerializerDefaults.Web))));
            await WriteEntryAsync(tar, BackupArchive.KeyEntry, key);
            await WriteEntryAsync(tar, BackupArchive.DatabaseEntry, "PGDMP"u8.ToArray());
            await WriteEntryAsync(tar, name, [1, 2, 3]);
        }

        payload.Position = 0;
        var target = Machine("target");

        await Should.ThrowAsync<InvalidDataException>(() => BackupArchive.ReadAsync(payload, new BackupReadTargets(null, target.Files), CancellationToken.None));
        Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("2026/09/0199b0c4d4b17c3e9d2f2a1b3c4d5e6f.bin", true)]
    [InlineData("a.bin", true)]
    [InlineData("../a.bin", false)]
    [InlineData("2026/./a.bin", false)]
    [InlineData("/2026/a.bin", false)]
    [InlineData("2026\\a.bin", false)]
    [InlineData("2026/a b.bin", false)]
    [InlineData("", false)]
    public void Only_the_file_stores_own_relative_paths_are_safe(string path, bool safe) =>
        BackupArchive.IsSafeRelativePath(path).ShouldBe(safe);

    [Fact]
    public async Task A_backup_restores_on_another_machine_and_its_encrypted_data_can_be_read_there()
    {
        // The old server: an encrypted identifier in the database and an encrypted document on disk.
        var oldServer = Machine("old");
        var oldProtector = new FieldProtector(oldServer, new EphemeralDataProtectionProvider());
        var abha = oldProtector.Protect("12-3456-7890-1234");
        var document = RandomNumberGenerator.GetBytes(64);
        Directory.CreateDirectory(Path.Combine(oldServer.Files, "2026", "09"));
        File.WriteAllBytes(Path.Combine(oldServer.Files, "2026", "09", "scan.bin"), oldProtector.ProtectBytes(document, "files"));
        var (backup, recoveryKey) = await BackupFileAsync(oldServer, oldProtector.ExportMasterKey());

        // Replacement hardware: its own Data Protection keys (machine DPAPI differs), nothing from the old keys folder.
        var newServer = Machine("new");
        var newProtection = new EphemeralDataProtectionProvider();
        var dumpOut = Path.Combine(newServer.Temp, "restore.dump");
        var result = await BackupRestore.RestoreAsync(backup, recoveryKey, dumpOut, newServer, newProtection, TimeProvider.System, CancellationToken.None);

        result.KeyInstalled.ShouldBeTrue();
        result.DocumentsRestored.ShouldBe(1);
        result.PreviousKeyKeptAs.ShouldBeNull();
        File.ReadAllBytes(dumpOut)[..5].ShouldBe("PGDMP"u8.ToArray());

        var newProtector = new FieldProtector(newServer, newProtection);
        newProtector.Unprotect(abha).ShouldBe("12-3456-7890-1234");
        newProtector.UnprotectBytes(File.ReadAllBytes(Path.Combine(newServer.Files, "2026", "09", "scan.bin")), "files").ShouldBe(document);
    }

    [Fact]
    public async Task A_different_key_already_on_the_machine_is_kept_under_a_new_name()
    {
        var oldServer = Machine("old");
        var (backup, recoveryKey) = await BackupFileAsync(oldServer, RandomNumberGenerator.GetBytes(32));
        var newServer = Machine("new");
        var protection = new EphemeralDataProtectionProvider();
        var keyFromInstall = new FieldProtector(newServer, protection).ExportMasterKey();

        var result = await BackupRestore.RestoreAsync(backup, recoveryKey, Path.Combine(newServer.Temp, "r.dump"), newServer, protection, TimeProvider.System, CancellationToken.None);

        result.PreviousKeyKeptAs.ShouldNotBeNull();
        FieldMasterKey.Load(Path.Combine(newServer.Keys, result.PreviousKeyKeptAs), FieldMasterKey.CreateProtector(protection)).ShouldBe(keyFromInstall);
    }

    [Fact]
    public async Task A_damaged_backup_changes_nothing()
    {
        var oldServer = Machine("old");
        WriteDocument(oldServer, "2026/09/a.bin", 50);
        var (backup, recoveryKey) = await BackupFileAsync(oldServer, RandomNumberGenerator.GetBytes(32));
        var bytes = File.ReadAllBytes(backup);
        bytes[^10] ^= 0x01;
        File.WriteAllBytes(backup, bytes);
        var newServer = Machine("new");

        await Should.ThrowAsync<CryptographicException>(() =>
            BackupRestore.RestoreAsync(backup, recoveryKey, Path.Combine(newServer.Temp, "r.dump"), newServer, new EphemeralDataProtectionProvider(), TimeProvider.System, CancellationToken.None));

        File.Exists(FieldMasterKey.PathIn(newServer)).ShouldBeFalse();
        Directory.EnumerateFiles(newServer.Files, "*", SearchOption.AllDirectories).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_key_that_does_not_belong_to_an_older_backups_recovery_key_is_not_installed()
    {
        // Backups that do not name their key were all made with the original recovery key, which comes from the key inside.
        var oldServer = Machine("old");
        var (backup, recoveryKey) = await BackupFileAsync(oldServer, masterKey: RandomNumberGenerator.GetBytes(32),
            recoveryKey: BackupRecoveryKey.Original(RandomNumberGenerator.GetBytes(32)), unnamed: true);
        var newServer = Machine("new");

        await Should.ThrowAsync<InvalidDataException>(() =>
            BackupRestore.RestoreAsync(backup, recoveryKey, Path.Combine(newServer.Temp, "r.dump"), newServer, new EphemeralDataProtectionProvider(), TimeProvider.System, CancellationToken.None));

        File.Exists(FieldMasterKey.PathIn(newServer)).ShouldBeFalse();
    }

    [Fact]
    public async Task An_older_backup_that_does_not_name_its_key_still_restores()
    {
        var oldServer = Machine("old");
        var masterKey = RandomNumberGenerator.GetBytes(32);
        var (backup, recoveryKey) = await BackupFileAsync(oldServer, masterKey, unnamed: true);
        var newServer = Machine("new");
        var protection = new EphemeralDataProtectionProvider();

        var result = await BackupRestore.RestoreAsync(backup, recoveryKey, null, newServer, protection, TimeProvider.System, TestContext.Current.CancellationToken);

        (result.Version, result.KeyInstalled, result.RecoveryKeyKept).ShouldBe((BackupEncryption.ArchiveVersion, true, false));
        FieldMasterKey.Load(FieldMasterKey.PathIn(newServer), FieldMasterKey.CreateProtector(protection)).ShouldBe(masterKey);
    }

    [Fact]
    public async Task New_hardware_goes_on_backing_up_with_the_recovery_key_it_was_restored_with()
    {
        var oldServer = Machine("old");
        var recoveryKey = BackupRecoveryKey.Create();
        var (backup, _) = await BackupFileAsync(oldServer, RandomNumberGenerator.GetBytes(32), recoveryKey);
        var newServer = Machine("new");
        var protection = new EphemeralDataProtectionProvider();

        var result = await BackupRestore.RestoreAsync(backup, recoveryKey, null, newServer, protection, TimeProvider.System, TestContext.Current.CancellationToken);

        result.RecoveryKeyKept.ShouldBeTrue();
        result.RecoveryKeyProblem.ShouldBeNull();
        var keys = new RecoveryKeyStore(newServer, protection, new FieldProtector(newServer, protection), TimeProvider.System);
        var current = keys.Current();
        (current.KeyId, current.Original).ShouldBe((BackupRecoveryKey.Id(recoveryKey), false));
        current.Key.ShouldBe(recoveryKey);
    }

    [Fact]
    public async Task A_machine_with_a_recovery_key_of_its_own_keeps_it_after_a_restore()
    {
        // An older backup may have been made with a key the hospital has replaced since.
        var machine = Machine("m");
        var protection = new EphemeralDataProtectionProvider();
        var keys = new RecoveryKeyStore(machine, protection, new FieldProtector(machine, protection), TimeProvider.System);
        var admin = Guid.NewGuid();
        var replacement = keys.Create(admin);
        keys.Confirm(replacement.KeyId, replacement.Key, admin).IsSuccess.ShouldBeTrue();
        var olderKey = BackupRecoveryKey.Create();
        var (backup, _) = await BackupFileAsync(Machine("old"), RandomNumberGenerator.GetBytes(32), olderKey);

        var result = await BackupRestore.RestoreAsync(backup, olderKey, null, machine, protection, TimeProvider.System, TestContext.Current.CancellationToken);

        result.RecoveryKeyKept.ShouldBeFalse();
        keys.Current().KeyId.ShouldBe(replacement.KeyId);
    }

    [Fact]
    public async Task A_backup_made_with_the_original_key_leaves_new_hardware_on_the_original_key()
    {
        var masterKey = RandomNumberGenerator.GetBytes(32);
        var (backup, recoveryKey) = await BackupFileAsync(Machine("old"), masterKey);
        var newServer = Machine("new");
        var protection = new EphemeralDataProtectionProvider();

        var result = await BackupRestore.RestoreAsync(backup, recoveryKey, null, newServer, protection, TimeProvider.System, TestContext.Current.CancellationToken);

        result.RecoveryKeyKept.ShouldBeFalse();
        var keys = new RecoveryKeyStore(newServer, protection, new FieldProtector(newServer, protection), TimeProvider.System);
        keys.IsOriginal.ShouldBeTrue();
        keys.Current().Key.ShouldBe(BackupRecoveryKey.Original(masterKey));
    }

    [Fact]
    public async Task Without_a_dump_path_a_restore_puts_back_the_documents_and_the_key_only()
    {
        var oldServer = Machine("old");
        WriteDocument(oldServer, "2026/09/a.bin", 30);
        var masterKey = RandomNumberGenerator.GetBytes(32);
        var (backup, recoveryKey) = await BackupFileAsync(oldServer, masterKey);
        var newServer = Machine("new");
        var protection = new EphemeralDataProtectionProvider();

        var result = await BackupRestore.RestoreAsync(backup, recoveryKey, null, newServer, protection, TimeProvider.System, TestContext.Current.CancellationToken);

        result.KeyInstalled.ShouldBeTrue();
        result.DocumentsRestored.ShouldBe(1);
        FieldMasterKey.Load(FieldMasterKey.PathIn(newServer), FieldMasterKey.CreateProtector(protection)).ShouldBe(masterKey);
        File.Exists(Path.Combine(newServer.Files, "2026", "09", "a.bin")).ShouldBeTrue();
        Directory.EnumerateFiles(newServer.Temp, "*", SearchOption.AllDirectories).ShouldBeEmpty();
    }

    [Fact]
    public async Task When_the_documents_cannot_be_put_back_the_machine_keeps_its_own_key()
    {
        var oldServer = Machine("old");
        WriteDocument(oldServer, "2026/09/a.bin", 30);
        var (backup, recoveryKey) = await BackupFileAsync(oldServer, RandomNumberGenerator.GetBytes(32));
        var newServer = Machine("new");
        var protection = new EphemeralDataProtectionProvider();
        var ownKey = new FieldProtector(newServer, protection).ExportMasterKey();
        File.WriteAllText(Path.Combine(newServer.Files, "2026"), "a file where the documents' folder should be");

        await Should.ThrowAsync<IOException>(() =>
            BackupRestore.RestoreAsync(backup, recoveryKey, null, newServer, protection, TimeProvider.System, TestContext.Current.CancellationToken));

        FieldMasterKey.Load(FieldMasterKey.PathIn(newServer), FieldMasterKey.CreateProtector(protection)).ShouldBe(ownKey);
        Directory.GetFiles(newServer.Keys, "field-master.key*").Length.ShouldBe(1);
    }

    /// <summary>
    /// A restore onto a machine that still has documents: one as the backup has it is left, one damaged on disk (the same
    /// size, other bytes) is replaced by the backup's, and one gone is put back. The damaged file is kept, never deleted.
    /// </summary>
    [Fact]
    public async Task A_restore_replaces_a_document_whose_bytes_are_not_the_backups_and_keeps_the_file_that_was_there()
    {
        var oldServer = Machine("old");
        WriteDocument(oldServer, "2026/09/same.bin", 40);
        WriteDocument(oldServer, "2026/09/damaged.bin", 40);
        WriteDocument(oldServer, "2026/10/missing.bin", 40);
        var (backup, recoveryKey) = await BackupFileAsync(oldServer, RandomNumberGenerator.GetBytes(32));
        var machine = Machine("machine");
        WriteDocument(machine, "2026/09/same.bin", File.ReadAllBytes(Path.Combine(oldServer.Files, "2026", "09", "same.bin")));
        var damaged = File.ReadAllBytes(Path.Combine(oldServer.Files, "2026", "09", "damaged.bin"));
        damaged[7] ^= 0xFF;
        WriteDocument(machine, "2026/09/damaged.bin", damaged);

        var result = await BackupRestore.RestoreAsync(backup, recoveryKey, null, machine, new EphemeralDataProtectionProvider(), TimeProvider.System,
            TestContext.Current.CancellationToken);

        (result.DocumentsRestored, result.DocumentsAlreadyPresent, result.DocumentsReplaced).ShouldBe((1, 1, 1));
        foreach (var document in new[] { "2026/09/same.bin", "2026/09/damaged.bin", "2026/10/missing.bin" })
        {
            File.ReadAllBytes(Path.Combine(machine.Files, document)).ShouldBe(File.ReadAllBytes(Path.Combine(oldServer.Files, document)), $"{document} is as the backup has it");
        }

        var keptIn = result.ReplacedDocumentsKeptIn.ShouldNotBeNull();
        Directory.EnumerateFiles(keptIn, "*", SearchOption.AllDirectories).ShouldHaveSingleItem();
        File.ReadAllBytes(Path.Combine(keptIn, "2026", "09", "damaged.bin")).ShouldBe(damaged, "the file that was there is kept");
        BackupArchive.ListDocuments(machine.Files).Count.ShouldBe(3, "the kept file is not taken for a document by the next backup");
    }

    /// <summary>
    /// An archive records the SHA-256 of each document, which a restore compares what is on disk with: a format 2 archive
    /// after its documents (<see cref="BackupArchive.DocumentHashesEntry"/>, as sha256sum writes them), read with them; a
    /// format 3 archive in its index, which names each document by it, with no second list beside it.
    /// </summary>
    [Fact]
    public async Task An_archive_records_the_hash_of_each_document()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var a = RandomNumberGenerator.GetBytes(10);
        var b = RandomNumberGenerator.GetBytes(70_000);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["2026/09/a.bin"] = Convert.ToHexStringLower(SHA256.HashData(a)),
            ["2026/10/b.bin"] = Convert.ToHexStringLower(SHA256.HashData(b)),
        };
        var manifest = Manifest(key, [new BackupDocument("2026/09/a.bin", a.Length), new BackupDocument("2026/10/b.bin", b.Length)]) with { DocumentHashes = true };
        var inline = await ArchiveAsync(manifest, key, ("files/2026/09/a.bin", a), ("files/2026/10/b.bin", b),
            (BackupArchive.DocumentHashesEntry, Encoding.UTF8.GetBytes(string.Concat(expected.Select(e => $"{e.Value}  files/{e.Key}\n")))));

        var contents = await BackupArchive.ReadAsync(inline, new BackupReadTargets(), CancellationToken.None);
        contents.Manifest.DocumentHashes.ShouldBeTrue();
        contents.DocumentHashes.OrderBy(e => e.Key, StringComparer.Ordinal).ShouldBe(expected.OrderBy(e => e.Key, StringComparer.Ordinal));

        var indexed = new MemoryStream();
        var written = await BackupArchive.WriteIndexedAsync(indexed, Manifest(key, []), key, [], null, WriteDump(Machine("source")),
            [new BackupIndexedDocument("2026/09/a.bin", expected["2026/09/a.bin"], a.Length), new BackupIndexedDocument("2026/10/b.bin", expected["2026/10/b.bin"], b.Length)],
            CancellationToken.None);
        written.DocumentHashes.ShouldBeFalse();
        (await EntriesAsync(indexed)).Keys.ShouldNotContain(BackupArchive.DocumentHashesEntry, "the index is the record");
        indexed.Position = 0;
        var read = await BackupArchive.ReadAsync(indexed, new BackupReadTargets(), CancellationToken.None);
        read.Index.ToDictionary(d => d.RelativePath, d => d.BlobId).OrderBy(e => e.Key, StringComparer.Ordinal).ShouldBe(expected.OrderBy(e => e.Key, StringComparer.Ordinal));
        read.DocumentHashes.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_archive_whose_document_does_not_match_its_recorded_hash_or_that_lost_its_hashes_is_refused()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        byte[] document = [1, 2, 3];
        var manifest = Manifest(key, [new BackupDocument("2026/09/a.bin", 3)]) with { DocumentHashes = true };

        var changed = await ArchiveAsync(manifest, key, ("files/2026/09/a.bin", document),
            (BackupArchive.DocumentHashesEntry, Encoding.UTF8.GetBytes($"{Convert.ToHexStringLower(SHA256.HashData([9, 9, 9]))}  files/2026/09/a.bin\n")));
        (await Should.ThrowAsync<InvalidDataException>(() => BackupArchive.ReadAsync(changed, new BackupReadTargets(), CancellationToken.None)))
            .Message.ShouldContain("does not match the hash the backup records");

        var lost = await ArchiveAsync(manifest, key, ("files/2026/09/a.bin", document));
        (await Should.ThrowAsync<InvalidDataException>(() => BackupArchive.ReadAsync(lost, new BackupReadTargets(), CancellationToken.None)))
            .Message.ShouldContain("hashes of the documents its manifest lists are missing");

        var older = await ArchiveAsync(manifest with { DocumentHashes = false }, key, ("files/2026/09/a.bin", document));
        (await BackupArchive.ReadAsync(older, new BackupReadTargets(), CancellationToken.None)).DocumentHashes["2026/09/a.bin"]
            .ShouldBe(Convert.ToHexStringLower(SHA256.HashData(document)), "a backup made before they were recorded is known by its copy's hash");
    }

    /// <summary>A backup made before the archive recorded its documents' hashes compares them by the hash of its own copy.</summary>
    [Fact]
    public async Task A_restore_of_an_older_backup_replaces_a_damaged_document_too()
    {
        var masterKey = RandomNumberGenerator.GetBytes(32);
        var recoveryKey = BackupRecoveryKey.Original(masterKey);
        var document = RandomNumberGenerator.GetBytes(30);
        var machine = Machine("machine");
        var backup = Path.Combine(machine.Backups, "older.hc360bak");
        await using (var output = File.Create(backup))
        await using (var encryptor = BackupEncryption.CreateEncryptor(output, recoveryKey))
        {
            var archive = await ArchiveAsync(Manifest(masterKey, [new BackupDocument("2026/09/a.bin", 30)]), masterKey, ("files/2026/09/a.bin", document));
            await archive.CopyToAsync(encryptor, TestContext.Current.CancellationToken);
            await encryptor.CompleteAsync(CancellationToken.None);
        }

        WriteDocument(machine, "2026/09/a.bin", [.. document.Select(b => (byte)~b)]);

        var result = await BackupRestore.RestoreAsync(backup, recoveryKey, null, machine, new EphemeralDataProtectionProvider(), TimeProvider.System,
            TestContext.Current.CancellationToken);

        result.DocumentsReplaced.ShouldBe(1);
        File.ReadAllBytes(Path.Combine(machine.Files, "2026", "09", "a.bin")).ShouldBe(document);
    }

    [Fact]
    public async Task An_archive_carries_the_erasure_ledger_and_refuses_one_that_is_not_the_one_its_manifest_names()
    {
        var source = Machine("source");
        var key = RandomNumberGenerator.GetBytes(32);
        var ledger = Encoding.UTF8.GetBytes("{\"id\":\"1\"}\n{\"id\":\"2\"}\n");
        var payload = new MemoryStream();

        await BackupArchive.WriteIndexedAsync(payload, Manifest(key, []), key, [], null, WriteDump(source), [], new BackupExtras(ledger), CancellationToken.None);

        payload.Position = 0;
        var contents = await BackupArchive.ReadAsync(payload, new BackupReadTargets(), CancellationToken.None);
        contents.ErasureLedger.ShouldBe(ledger);
        contents.Manifest.ErasureLedger.ShouldBe(Convert.ToHexStringLower(SHA256.HashData(ledger)));
        (await EntriesAsync(payload)).Keys.ShouldContain(BackupArchive.ErasureLedgerEntry);

        // A format 2 archive carrying it is read the same way.
        var manifest = contents.Manifest;
        var changed = await ArchiveAsync(manifest, key, (BackupArchive.ErasureLedgerEntry, Encoding.UTF8.GetBytes("{\"id\":\"1\"}\n")),
            (BackupArchive.DocumentHashesEntry, []));
        (await Should.ThrowAsync<InvalidDataException>(() => BackupArchive.ReadAsync(changed, new BackupReadTargets(), CancellationToken.None)))
            .Message.ShouldContain("erasure ledger in the backup does not match its manifest");

        var lost = await ArchiveAsync(manifest, key, (BackupArchive.DocumentHashesEntry, []));
        (await Should.ThrowAsync<InvalidDataException>(() => BackupArchive.ReadAsync(lost, new BackupReadTargets(), CancellationToken.None)))
            .Message.ShouldContain("erasure ledger its manifest lists is missing");
    }

    [Fact]
    public async Task An_empty_erasure_ledger_is_carried_as_one()
    {
        var source = Machine("source");
        var key = RandomNumberGenerator.GetBytes(32);
        var payload = new MemoryStream();

        await BackupArchive.WriteIndexedAsync(payload, Manifest(key, []), key, [], null, WriteDump(source), [], new BackupExtras([]), CancellationToken.None);

        payload.Position = 0;
        (await BackupArchive.ReadAsync(payload, new BackupReadTargets(), CancellationToken.None)).ErasureLedger.ShouldBe([], "nothing erased yet, which an older backup cannot say");
    }

    /// <summary>
    /// A restore makes the newest erasure ledger available this server's: it adds the lines of the ledger the backup carries,
    /// and of the ledger's copy beside the backup file (where the backups' second copy keeps it), that this server's ledger
    /// lacks. HC360's replay as it starts then carries out each erasure the restored database does not have.
    /// </summary>
    [Fact]
    public async Task A_restore_adds_the_erasures_of_the_backups_ledger_and_of_the_copy_beside_it_to_the_servers_ledger()
    {
        var oldServer = Machine("old");
        var masterKey = RandomNumberGenerator.GetBytes(32);
        var (backup, recoveryKey) = await IndexedBackupFileAsync(oldServer, masterKey, new BackupExtras(Encoding.UTF8.GetBytes("{\"id\":\"A\"}\n{\"id\":\"B\"}\n")));
        var secondCopy = Path.Combine(_root, "nas");
        Directory.CreateDirectory(secondCopy);
        var copied = Path.Combine(secondCopy, Path.GetFileName(backup));
        File.Copy(backup, copied);
        File.WriteAllText(Path.Combine(secondCopy, ErasureLedgerFiles.FileName), "{\"id\":\"A\"}\n{\"id\":\"B\"}\n{\"id\":\"D\"}\n");
        var machine = Machine("machine");
        var ledger = ErasureLedgerFiles.PathIn(machine);
        Directory.CreateDirectory(Path.GetDirectoryName(ledger)!);
        File.WriteAllText(ledger, "{\"id\":\"B\"}" + Environment.NewLine + "{\"id\":\"C\"}" + Environment.NewLine);

        var result = await BackupRestore.RestoreAsync(copied, recoveryKey, null, machine, new EphemeralDataProtectionProvider(), TimeProvider.System,
            TestContext.Current.CancellationToken);

        (result.ErasureLedgerCarried, result.ErasureLedgerCopy, result.ErasureLedgerLinesAdded).ShouldBe((true, Path.Combine(secondCopy, ErasureLedgerFiles.FileName), 2));
        File.ReadAllLines(ledger).ShouldBe(["{\"id\":\"B\"}", "{\"id\":\"C\"}", "{\"id\":\"A\"}", "{\"id\":\"D\"}"],
            "nothing this server had is lost, and the erasures it did not have are added once");
    }

    /// <summary>
    /// A format 3 backup records each document's SHA-256 in its index: the restore takes each document from the backup folder
    /// (checked against it), leaves one already here with those bytes, puts back one gone, and replaces one damaged here,
    /// keeping the file that was there.
    /// </summary>
    [Fact]
    public async Task A_restore_of_a_format_3_backup_replaces_a_damaged_document_by_the_hash_its_index_records()
    {
        var oldServer = Machine("old");
        WriteDocument(oldServer, "2026/09/same.bin", 40);
        WriteDocument(oldServer, "2026/09/damaged.bin", 40);
        WriteDocument(oldServer, "2026/10/missing.bin", 40);
        var (backup, recoveryKey) = await IndexedBackupFileAsync(oldServer, RandomNumberGenerator.GetBytes(32), new BackupExtras());
        var machine = Machine("machine");
        WriteDocument(machine, "2026/09/same.bin", File.ReadAllBytes(Path.Combine(oldServer.Files, "2026", "09", "same.bin")));
        var damaged = File.ReadAllBytes(Path.Combine(oldServer.Files, "2026", "09", "damaged.bin"));
        damaged[3] ^= 0xFF;
        WriteDocument(machine, "2026/09/damaged.bin", damaged);

        var result = await BackupRestore.RestoreAsync(backup, recoveryKey, null, machine, new EphemeralDataProtectionProvider(), TimeProvider.System,
            TestContext.Current.CancellationToken);

        result.Manifest.ShouldNotBeNull().Format.ShouldBe(BackupArchive.Format);
        (result.DocumentsRestored, result.DocumentsAlreadyPresent, result.DocumentsReplaced).ShouldBe((1, 1, 1));
        foreach (var document in new[] { "2026/09/same.bin", "2026/09/damaged.bin", "2026/10/missing.bin" })
        {
            File.ReadAllBytes(Path.Combine(machine.Files, document)).ShouldBe(File.ReadAllBytes(Path.Combine(oldServer.Files, document)), $"{document} is as the backup has it");
        }

        File.ReadAllBytes(Path.Combine(result.ReplacedDocumentsKeptIn.ShouldNotBeNull(), "2026", "09", "damaged.bin")).ShouldBe(damaged, "the file that was there is kept");
    }

    /// <summary>
    /// A step after the documents fails (here the erasures cannot be added to this server's ledger): the files the backup's
    /// documents replaced are put back, as Restore-HC360.ps1 puts the previous database back, and the restore fails.
    /// </summary>
    [Fact]
    public async Task A_restore_that_fails_after_the_documents_puts_back_the_files_it_replaced()
    {
        var oldServer = Machine("old");
        WriteDocument(oldServer, "2026/09/damaged.bin", 40);
        var (backup, recoveryKey) = await IndexedBackupFileAsync(oldServer, RandomNumberGenerator.GetBytes(32), new BackupExtras("{\"id\":\"A\"}\n"u8.ToArray()));
        var machine = Machine("machine");
        var damaged = File.ReadAllBytes(Path.Combine(oldServer.Files, "2026", "09", "damaged.bin"));
        damaged[3] ^= 0xFF;
        WriteDocument(machine, "2026/09/damaged.bin", damaged);
        Directory.CreateDirectory(ErasureLedgerFiles.PathIn(machine));

        await Should.ThrowAsync<UnauthorizedAccessException>(() => BackupRestore.RestoreAsync(backup, recoveryKey, null, machine,
            new EphemeralDataProtectionProvider(), TimeProvider.System, TestContext.Current.CancellationToken));

        File.ReadAllBytes(Path.Combine(machine.Files, "2026", "09", "damaged.bin")).ShouldBe(damaged, "the file that was there is back");
        Directory.GetDirectories(Path.GetDirectoryName(machine.Files)!, "files-replaced-*").ShouldBeEmpty("nothing is left set aside");
        File.Exists(FieldMasterKey.PathIn(machine)).ShouldBeFalse("the backup's key is not installed");
    }

    [Fact]
    public async Task A_restore_of_a_backup_older_than_the_ledger_takes_the_copy_beside_it()
    {
        var masterKey = RandomNumberGenerator.GetBytes(32);
        var (backup, recoveryKey) = await BackupFileAsync(Machine("old"), masterKey);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(backup)!, ErasureLedgerFiles.FileName), "{\"id\":\"A\"}\n");
        var machine = Machine("machine");

        var result = await BackupRestore.RestoreAsync(backup, recoveryKey, null, machine, new EphemeralDataProtectionProvider(), TimeProvider.System,
            TestContext.Current.CancellationToken);

        (result.ErasureLedgerCarried, result.ErasureLedgerLinesAdded).ShouldBe((false, 1));
        File.ReadAllLines(ErasureLedgerFiles.PathIn(machine)).ShouldBe(["{\"id\":\"A\"}"]);
    }

    [Fact]
    public async Task An_older_backup_restores_its_database()
    {
        var recoveryKey = RandomNumberGenerator.GetBytes(32);
        var machine = Machine("m");
        var backup = Path.Combine(machine.Backups, "old.hc360bak");
        await using (var output = File.Create(backup))
        {
            await BackupEncryption.EncryptLegacyAsync(new MemoryStream("PGDMP legacy"u8.ToArray()), output, recoveryKey, CancellationToken.None);
        }

        var dumpOut = Path.Combine(machine.Temp, "r.dump");
        var result = await BackupRestore.RestoreAsync(backup, recoveryKey, dumpOut, machine, new EphemeralDataProtectionProvider(), TimeProvider.System, CancellationToken.None);

        result.Version.ShouldBe(BackupEncryption.LegacyVersion);
        result.KeyInstalled.ShouldBeFalse();
        File.ReadAllText(dumpOut).ShouldBe("PGDMP legacy");
    }

    [Fact]
    public void A_key_fingerprint_identifies_a_key_without_revealing_it()
    {
        var key = RandomNumberGenerator.GetBytes(32);

        var fingerprint = FieldMasterKey.Fingerprint(key);

        fingerprint.Length.ShouldBe(16);
        FieldMasterKey.Fingerprint(key).ShouldBe(fingerprint);
        FieldMasterKey.Fingerprint(RandomNumberGenerator.GetBytes(32)).ShouldNotBe(fingerprint);
        Convert.ToHexString(key).ShouldNotContain(fingerprint);
    }

    [Fact]
    public void Installing_the_key_that_is_already_there_changes_nothing()
    {
        var machine = Machine("m");
        var protection = new EphemeralDataProtectionProvider();
        var key = new FieldProtector(machine, protection).ExportMasterKey();

        FieldMasterKey.Install(FieldMasterKey.PathIn(machine), FieldMasterKey.CreateProtector(protection), key, DateTimeOffset.UtcNow).ShouldBeNull();
        Directory.GetFiles(machine.Keys, "field-master.key*").Length.ShouldBe(1);
        Should.Throw<CryptographicException>(() => FieldMasterKey.Install(FieldMasterKey.PathIn(machine), FieldMasterKey.CreateProtector(protection), new byte[16], DateTimeOffset.UtcNow));
    }

    private DataDirectories Machine(string name)
    {
        var directories = new DataDirectories(new PlatformOptions { DataDirectory = Path.Combine(_root, name) });
        directories.EnsureCreated();
        return directories;
    }

    private static string WriteDump(DataDirectories machine)
    {
        var path = Path.Combine(machine.Temp, "database.dump");
        File.WriteAllBytes(path, [.. "PGDMP"u8, .. RandomNumberGenerator.GetBytes(100)]);
        return path;
    }

    /// <summary>
    /// A document of <paramref name="length"/> bytes as the file store keeps one under the original key: its first byte is 1.
    /// Random bytes alone start with 2 once in 256, which a restore reads as the id of a key the backup does not hold.
    /// </summary>
    private static void WriteDocument(DataDirectories machine, string relativePath, int length) =>
        WriteDocument(machine, relativePath, [1, .. RandomNumberGenerator.GetBytes(length - 1)]);

    private static void WriteDocument(DataDirectories machine, string relativePath, byte[] content)
    {
        var path = Path.Combine(machine.Files, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    /// <summary>
    /// An archive made by hand, in format 2 as earlier versions wrote it (documents inside): the manifest, the key, a database
    /// dump, then <paramref name="entries"/> in order.
    /// </summary>
    private static async Task<MemoryStream> ArchiveAsync(BackupManifest manifest, byte[] key, params (string Name, byte[] Content)[] entries)
    {
        var payload = new MemoryStream();
        var inline = manifest with { Format = BackupArchive.InlineDocumentsFormat, DocumentIndexSha256 = null };
        await using (var tar = new TarWriter(payload, TarEntryFormat.Pax, leaveOpen: true))
        {
            await WriteEntryAsync(tar, BackupArchive.ManifestEntry, JsonSerializer.SerializeToUtf8Bytes(inline, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            await WriteEntryAsync(tar, BackupArchive.KeyEntry, key);
            await WriteEntryAsync(tar, BackupArchive.DatabaseEntry, "PGDMP"u8.ToArray());
            foreach (var (name, content) in entries)
            {
                await WriteEntryAsync(tar, name, content);
            }
        }

        payload.Position = 0;
        return payload;
    }

    /// <summary>Every entry of an unencrypted archive, by name.</summary>
    private static async Task<Dictionary<string, byte[]>> EntriesAsync(MemoryStream payload)
    {
        payload.Position = 0;
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        await using var tar = new TarReader(payload, leaveOpen: true);
        while (await tar.GetNextEntryAsync(copyData: true) is { } entry)
        {
            using var content = new MemoryStream();
            if (entry.DataStream is not null)
            {
                await entry.DataStream.CopyToAsync(content);
            }

            entries[entry.Name] = content.ToArray();
        }

        return entries;
    }

    private static BackupManifest Manifest(byte[] key, IReadOnlyList<BackupDocument> documents) =>
        new(BackupArchive.Format, "Manual", DateTimeOffset.UtcNow, "1.0.0", "hc360", ["20260928102924_InitialCreate"], true,
            documents.Count, documents.Sum(d => d.Length), FieldMasterKey.Fingerprint(key));

    /// <summary>
    /// An encrypted archive of the machine's documents, as the backup service writes it: with the original recovery key
    /// unless another is given, and in a file that names its key unless <paramref name="unnamed"/> (as before version 3).
    /// </summary>
    /// <summary>
    /// A format 3 backup of the machine as the backup service writes it now: its documents copied into a backup folder
    /// (<see cref="BackupStore"/>), the archive beside them with their index, and <paramref name="extras"/>; encrypted with
    /// the original recovery key.
    /// </summary>
    private static async Task<(string File, byte[] RecoveryKey)> IndexedBackupFileAsync(DataDirectories machine, byte[] masterKey, BackupExtras extras)
    {
        var recoveryKey = BackupRecoveryKey.Original(masterKey);
        var references = FieldMasterKey.DeriveKey(masterKey, BackupStore.ReferencesKeyPurpose);
        var store = BackupStore.Open(machine.Backups, FieldMasterKey.Fingerprint(masterKey), references, TimeProvider.System);
        var indexed = new List<BackupIndexedDocument>();
        using (var held = store.Lock())
        {
            foreach (var document in BackupArchive.ListDocuments(machine.Files))
            {
                var path = Path.Combine(machine.Files, document.RelativePath);
                var id = await BackupStore.HashFileAsync(path, CancellationToken.None);
                await store.AddAsync(held, path, id, CancellationToken.None);
                indexed.Add(new BackupIndexedDocument(document.RelativePath, id, document.Length));
            }
        }

        var file = Path.Combine(machine.Backups, $"hc360-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-manual.hc360bak");
        await using (var output = File.Create(file))
        await using (var encryptor = BackupEncryption.CreateEncryptor(output, recoveryKey))
        {
            await BackupArchive.WriteIndexedAsync(encryptor, Manifest(masterKey, []), masterKey, [], null, WriteDump(machine), indexed, extras, CancellationToken.None);
            await encryptor.CompleteAsync(CancellationToken.None);
        }

        return (file, recoveryKey);
    }

    private static async Task<(string File, byte[] RecoveryKey)> BackupFileAsync(
        DataDirectories machine, byte[] masterKey, byte[]? recoveryKey = null, bool unnamed = false)
    {
        recoveryKey ??= BackupRecoveryKey.Original(masterKey);
        var documents = BackupArchive.ListDocuments(machine.Files);
        var file = Path.Combine(machine.Backups, "test.hc360bak");
        await using (var output = File.Create(file))
        await using (var encryptor = unnamed ? BackupEncryption.CreateUnnamedEncryptor(output, recoveryKey) : BackupEncryption.CreateEncryptor(output, recoveryKey))
        {
            await BackupArchive.WriteAsync(encryptor, Manifest(masterKey, documents), masterKey, [], null, WriteDump(machine), machine.Files, documents,
                CancellationToken.None);
            await encryptor.CompleteAsync(CancellationToken.None);
        }

        return (file, recoveryKey);
    }

    private static async Task WriteEntryAsync(TarWriter tar, string name, byte[] content)
    {
        var entry = new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(content) };
        await tar.WriteEntryAsync(entry);
    }
}
