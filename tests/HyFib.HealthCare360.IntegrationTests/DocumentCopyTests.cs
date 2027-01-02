using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Platform.Files;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// DED-20, gap review D2 (the hospital's decision of 1 December 2026): every stored document is on a second machine, the
/// hospital's OneDrive folder, before its row commits, checked by the QuickXorHash Microsoft Graph gives back. While the
/// copy cannot be made (the internet down, OneDrive slow), the save goes on and the document is copied once it can be.
/// Over the real file store and database, with Microsoft Graph a fake one (<see cref="FakeGraph"/>).
/// </summary>
public sealed class DocumentCopyTests
{
    private const int UploadSeconds = 3;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_document_is_in_onedrive_checked_by_its_hash_before_its_row_commits()
    {
        var graph = new FakeGraph();
        await using var hospital = Hospital(graph);
        await hospital.InitializeAsync();
        long? rowsWhenCopied = null;
        graph.Interfere = request =>
        {
            if (request.Method == HttpMethod.Put)
            {
                // What the database holds as the copy is made: the document's row must not be there yet.
                var id = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(request.RequestUri!.AbsolutePath).Split(':')[1]);
                using var connection = new NpgsqlConnection(hospital.DatabaseConnectionString);
                connection.Open();
                using var count = new NpgsqlCommand("SELECT count(*) FROM platform.stored_files WHERE storage_path LIKE @id", connection);
                count.Parameters.AddWithValue("id", $"%{id}.bin");
                rowsWhenCopied = (long)count.ExecuteScalar()!;
            }

            return null;
        };

        var file = await SaveAsync(hospital);

        rowsWhenCopied.ShouldBe(0, "the copy is made before the row commits");
        var stored = await File.ReadAllBytesAsync(Path.Combine(hospital.Services.GetRequiredService<DataDirectories>().Files, file.StoragePath), Ct);
        graph.Files[$"HC360/files/{file.StoragePath.Replace('\\', '/')}"].ShouldBe(stored, "the copy is the document as stored: encrypted with the hospital's keys");
        var row = await RowAsync(hospital, file.Id);
        row.CopiedAt.ShouldNotBeNull();
        (row.CopyHash, row.CopyAttempts, row.CopyError).ShouldBe((QuickXorHash.Of(stored), 0, null));
    }

    [Fact]
    public async Task While_onedrive_cannot_be_reached_a_document_is_saved_here_and_copied_once_it_can_be()
    {
        var graph = new FakeGraph { Offline = true };
        await using var hospital = Hospital(graph);
        await hospital.InitializeAsync();

        var file = await SaveAsync(hospital);

        var waiting = await RowAsync(hospital, file.Id);
        waiting.CopiedAt.ShouldBeNull();
        waiting.CopyAttempts.ShouldBeGreaterThanOrEqualTo(1, "the save's, and the background copy's, woken by it");
        waiting.CopyError.ShouldNotBeNull().ShouldContain("could not be reached");
        File.Exists(Path.Combine(hospital.Services.GetRequiredService<DataDirectories>().Files, file.StoragePath)).ShouldBeTrue("saved here");
        graph.Files.ShouldBeEmpty();

        // Ten minutes on, System health pages IT on-call: the document is on this server alone.
        var later = await WarningsAsync(hospital, TimeSpan.FromMinutes(11));
        var failing = later.ShouldHaveSingleItem();
        (failing.Code, failing.Severity).ShouldBe((DocumentCopyWarnings.FailingCode, "critical"));
        failing.Message.ShouldStartWith("1 document(s) are on this server alone");

        // The internet is back: the background copy, every 30 seconds and at once after a save that could not copy, copies it.
        // It is the server's own that does, woken as such a save wakes it: a second one of the test's beside it, which no
        // hospital has (JobLeadership), could copy the document while the server's own was still failing to, and the late
        // failure would then be counted on the copied document.
        graph.Offline = false;
        hospital.Services.GetRequiredService<DocumentCopier>().CopyLater();
        var copied = await RowAsync(hospital, file.Id);
        for (var i = 0; i < 600 && copied.CopiedAt is null; i++)
        {
            await Task.Delay(100, Ct);
            copied = await RowAsync(hospital, file.Id);
        }

        copied.CopiedAt.ShouldNotBeNull();
        (copied.CopyAttempts, copied.CopyError).ShouldBe((0, null));
        graph.Files.Keys.ShouldContain($"HC360/files/{file.StoragePath.Replace('\\', '/')}");
        (await WarningsAsync(hospital, TimeSpan.FromMinutes(11))).ShouldBeEmpty("the alert clears with the copy");
    }

    /// <summary>System health's warnings for the copy, as they would be <paramref name="ahead"/> from now.</summary>
    private static async Task<IReadOnlyList<HealthWarning>> WarningsAsync(HospitalServer hospital, TimeSpan ahead)
    {
        await using var scope = hospital.Services.CreateAsyncScope();
        return await ActivatorUtilities.CreateInstance<DocumentCopyWarnings>(scope.ServiceProvider, (TimeProvider)new AheadClock(ahead)).WarningsAsync(Ct);
    }

    private sealed class AheadClock(TimeSpan ahead) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + ahead;
    }

    [Fact]
    public async Task A_save_waits_for_its_copy_no_longer_than_the_copy_may_take()
    {
        var graph = new FakeGraph { PutDelay = TimeSpan.FromSeconds(30) };
        await using var hospital = Hospital(graph);
        await hospital.InitializeAsync();
        var started = DateTimeOffset.UtcNow;

        var file = await SaveAsync(hospital);

        (DateTimeOffset.UtcNow - started).ShouldBeLessThan(TimeSpan.FromSeconds(UploadSeconds + 10), "the save goes on after HealthCare360:DocumentCopy:UploadSeconds");
        var row = await RowAsync(hospital, file.Id);
        row.CopiedAt.ShouldBeNull();
        row.CopyError.ShouldNotBeNull().ShouldContain($"took longer than {UploadSeconds} seconds");
    }

    [Fact]
    public async Task A_document_re_encrypted_by_a_key_rotation_is_copied_again()
    {
        var graph = new FakeGraph();
        await using var hospital = Hospital(graph);
        await hospital.InitializeAsync();
        var file = await SaveAsync(hospital);
        var before = (await RowAsync(hospital, file.Id)).CopyHash;
        var admin = await hospital.SignInAsync(HospitalServer.Users.Admin);

        var rotated = await admin.PostAsync<EncryptionKeysStatus>("/api/v1/admin/system/keys/data/rotate");
        await using (var scope = hospital.Services.CreateAsyncScope())
        {
            // The background mover may be at work too: keep going until the document is on the new key.
            var mover = scope.ServiceProvider.GetRequiredService<FieldKeyMover>();
            for (var pass = 0; pass < 40 && (await RowAsync(hospital, file.Id)).EncryptionKeyId != rotated.DataKey.KeyId; pass++)
            {
                await mover.MoveAsync(Ct);
                await Task.Delay(250, Ct);
            }
        }

        await ActivatorUtilities.CreateInstance<DocumentCopyJob>(hospital.Services).RunOnceAsync(Ct);

        var stored = await File.ReadAllBytesAsync(Path.Combine(hospital.Services.GetRequiredService<DataDirectories>().Files, file.StoragePath), Ct);
        var row = await RowAsync(hospital, file.Id);
        row.EncryptionKeyId.ShouldBe(rotated.DataKey.KeyId);
        row.CopyHash.ShouldBe(QuickXorHash.Of(stored), "the copy holds the document as it is now, on the new key");
        row.CopyHash.ShouldNotBe(before);
        graph.Files[$"HC360/files/{file.StoragePath.Replace('\\', '/')}"].ShouldBe(stored);
    }

    [Fact]
    public async Task The_copy_of_a_document_whose_row_was_rolled_back_goes_too()
    {
        var graph = new FakeGraph();
        await using var hospital = Hospital(graph);
        await hospital.InitializeAsync();
        await using var scope = hospital.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        var file = (await store.SaveAsync(new MemoryStream(Pdf()), "consent.pdf", "document", null, "test", Ct)).Value;
        graph.Files.Count.ShouldBe(1, "copied before the row");

        await transaction.RollbackAsync(Ct);
        store.Discard([file]);

        for (var i = 0; i < 100 && graph.Files.Count > 0; i++)
        {
            await Task.Delay(100, Ct);
        }

        graph.Files.ShouldBeEmpty("no row names it now, here or in OneDrive");
    }

    private static HospitalServer Hospital(FakeGraph graph) => new(builder =>
    {
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{DocumentCopyOptions.Section}:TenantId"] = FakeGraph.Tenant,
            [$"{DocumentCopyOptions.Section}:ClientId"] = FakeGraph.ClientId,
            [$"{DocumentCopyOptions.Section}:CertificateThumbprint"] = new string('A', 40),
            [$"{DocumentCopyOptions.Section}:DriveId"] = FakeGraph.DriveId,
            [$"{DocumentCopyOptions.Section}:UploadSeconds"] = UploadSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
        builder.Services.AddSingleton(graph.Store());
        builder.Services.AddHttpClient(OneDriveFolder.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => graph);
    });

    private static async Task<StoredFile> SaveAsync(HospitalServer hospital)
    {
        await using var scope = hospital.Services.CreateAsyncScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IFileStore>().SaveAsync(new MemoryStream(Pdf()), "scan.pdf", "document", null, "test", Ct);
        return saved.Value;
    }

    private static async Task<StoredFile> RowAsync(HospitalServer hospital, Guid id)
    {
        await using var scope = hospital.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<StoredFile>().AsNoTracking().SingleAsync(f => f.Id == id, Ct);
    }

    /// <summary>A small PDF, as a scanner gives one: the file store takes PDFs by their signature.</summary>
    private static byte[] Pdf() => [.. Encoding.ASCII.GetBytes("%PDF-1.4\n%HC360 test\n"), .. RandomNumberGenerator.GetBytes(2048), .. Encoding.ASCII.GetBytes("\n%%EOF\n")];
}
