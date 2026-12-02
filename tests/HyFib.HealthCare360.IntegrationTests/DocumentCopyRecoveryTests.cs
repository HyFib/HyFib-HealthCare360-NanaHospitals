using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Platform.Files;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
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
/// Code review 2026-12-02, DL-2 and DL-11, on the copy of every document to OneDrive (gap review D2). A key rotation whose
/// move of a document did not commit, after the document's file was already on the new key, still gets the document
/// copied again: else OneDrive, and the standby filled from it, keep the earlier key's bytes marked as current, unreadable
/// once that key is retired. And a batch's worth of documents that can never be copied (their files gone) no longer holds
/// back the older ones behind them. Over the real file store and database, with Microsoft Graph a fake one.
/// </summary>
public sealed class DocumentCopyRecoveryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_document_whose_move_to_the_new_key_did_not_commit_is_copied_again_once_it_is_moved()
    {
        var graph = new FakeGraph();
        await using var hospital = Hospital(graph);
        await hospital.InitializeAsync();
        var file = await SaveAsync(hospital);
        var copied = await RowAsync(hospital, file.Id);
        copied.CopiedAt.ShouldNotBeNull();
        var path = Path.Combine(hospital.Services.GetRequiredService<DataDirectories>().Files, file.StoragePath);
        var ring = hospital.Services.GetRequiredService<IFieldKeyRing>();

        // The move's rows do not commit, as when the service stops, the server fails, saving is paused for the standby, or a
        // copy is recorded meanwhile: by then the document's file is on the new key.
        await ExecuteAsync(hospital, RefuseKeyMoveSql);
        string newKey;
        try
        {
            var admin = await hospital.SignInAsync(HospitalServer.Users.Admin);
            newKey = (await admin.PostAsync<EncryptionKeysStatus>("/api/v1/admin/system/keys/data/rotate")).DataKey.KeyId;
            for (var pass = 0; ring.KeyIdOf(await File.ReadAllBytesAsync(path, Ct)) != newKey; pass++)
            {
                pass.ShouldBeLessThan(40, "the document's file is put on the new key");
                await MoveAsync(hospital, failing: true);
            }

            (await RowAsync(hospital, file.Id)).EncryptionKeyId.ShouldNotBe(newKey, "its row did not commit");
        }
        finally
        {
            await ExecuteAsync(hospital, "DROP TRIGGER IF EXISTS hc360_test_refuse_key_move ON platform.stored_files; DROP FUNCTION IF EXISTS public.hc360_test_refuse_key_move()");
        }

        // A pass after it finds the file on the new key already.
        for (var pass = 0; (await RowAsync(hospital, file.Id)).EncryptionKeyId != newKey; pass++)
        {
            pass.ShouldBeLessThan(40, "the document's row is moved to the new key");
            await MoveAsync(hospital, failing: false);
        }

        await ActivatorUtilities.CreateInstance<DocumentCopyJob>(hospital.Services).RunOnceAsync(Ct);

        var stored = await File.ReadAllBytesAsync(path, Ct);
        var row = await RowAsync(hospital, file.Id);
        row.CopyHash.ShouldBe(QuickXorHash.Of(stored), "the copy holds the document as it is now, on the new key");
        row.CopiedAt.ShouldNotBeNull();
        graph.Files[$"HC360/files/{file.StoragePath.Replace('\\', '/')}"].ShouldBe(stored, "OneDrive no longer holds the earlier key's bytes");
    }

    [Fact]
    public async Task Documents_that_can_never_be_copied_hold_back_none_of_the_older_ones()
    {
        var graph = new FakeGraph();
        await using var hospital = Hospital(graph);
        await hospital.InitializeAsync();
        var directories = hospital.Services.GetRequiredService<DataDirectories>();

        // An older document still to copy, and a batch's worth of newer ones whose files are gone, made in one transaction so
        // that the background copy finds them together, in that order.
        var older = new StoredFile { FileName = "older.pdf", ContentType = "application/pdf", SizeBytes = 64, Sha256 = new string('0', 64) };
        older.StoragePath = Path.Combine("2026", "11", $"{older.Id:N}.bin");
        var olderPath = Path.Combine(directories.Files, older.StoragePath);
        Directory.CreateDirectory(Path.GetDirectoryName(olderPath)!);
        await File.WriteAllBytesAsync(olderPath, RandomNumberGenerator.GetBytes(64), Ct);
        await using (var scope = hospital.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            db.Add(older);
            for (var i = 0; i < DocumentCopyJob.Batch; i++)
            {
                var gone = new StoredFile { FileName = "gone.pdf", ContentType = "application/pdf", SizeBytes = 64, Sha256 = new string('0', 64) };
                gone.StoragePath = Path.Combine("2026", "12", $"{gone.Id:N}.bin");
                db.Add(gone);
            }

            await db.SaveChangesAsync(Ct);
            await db.Database.ExecuteSqlAsync($"UPDATE platform.stored_files SET created_at = created_at - interval '1 hour' WHERE id = {older.Id}", Ct);
            await transaction.CommitAsync(Ct);
        }

        var job = ActivatorUtilities.CreateInstance<DocumentCopyJob>(hospital.Services);
        for (var round = 0; (await RowAsync(hospital, older.Id)).CopiedAt is null; round++)
        {
            round.ShouldBeLessThan(DocumentCopyWarnings.StuckAfter + 3, "the older document is copied once the newer ones have failed their tries");
            await job.RunOnceAsync(Ct);
        }

        graph.Files.Keys.ShouldContain($"HC360/files/{older.StoragePath.Replace('\\', '/')}");
        await using (var scope = hospital.Services.CreateAsyncScope())
        {
            var stuck = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<StoredFile>().AsNoTracking()
                .CountAsync(f => f.FileName == "gone.pdf" && f.CopiedAt == null && f.CopyAttempts >= DocumentCopyWarnings.StuckAfter, Ct);
            stuck.ShouldBe(DocumentCopyJob.Batch, "each was still tried, and System health names them");
        }
    }

    /// <summary>A trigger that refuses the commit of a key move's rows, as a crash or a stop would leave it: the move's files are on the new key.</summary>
    private const string RefuseKeyMoveSql = """
        CREATE FUNCTION public.hc360_test_refuse_key_move() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'the rows of the key move do not commit (test)';
        END
        $$;
        CREATE TRIGGER hc360_test_refuse_key_move BEFORE UPDATE ON platform.stored_files FOR EACH ROW
            WHEN (OLD.encryption_key_id IS DISTINCT FROM NEW.encryption_key_id) EXECUTE FUNCTION public.hc360_test_refuse_key_move();
        """;

    /// <summary>One pass of the key mover; one whose rows are refused (<paramref name="failing"/>) fails, as the trigger makes it.</summary>
    private static async Task MoveAsync(HospitalServer hospital, bool failing)
    {
        await using var scope = hospital.Services.CreateAsyncScope();
        try
        {
            await scope.ServiceProvider.GetRequiredService<FieldKeyMover>().MoveAsync(Ct);
        }
        catch (DbUpdateException) when (failing)
        {
            // The trigger refused the rows: the files of the pass are on the new key all the same.
        }

        // The background mover may hold the documents' lock meanwhile: the next pass takes its turn.
        await Task.Delay(250, Ct);
    }

    private static HospitalServer Hospital(FakeGraph graph) => new(builder =>
    {
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{DocumentCopyOptions.Section}:TenantId"] = FakeGraph.Tenant,
            [$"{DocumentCopyOptions.Section}:ClientId"] = FakeGraph.ClientId,
            [$"{DocumentCopyOptions.Section}:CertificateThumbprint"] = new string('A', 40),
            [$"{DocumentCopyOptions.Section}:DriveId"] = FakeGraph.DriveId,
        });
        builder.Services.AddSingleton(graph.Store());
        builder.Services.AddHttpClient(OneDriveFolder.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => graph);
    });

    private static async Task<StoredFile> SaveAsync(HospitalServer hospital)
    {
        await using var scope = hospital.Services.CreateAsyncScope();
        var pdf = (byte[])[.. Encoding.ASCII.GetBytes("%PDF-1.4\n%HC360 test\n"), .. RandomNumberGenerator.GetBytes(2048), .. Encoding.ASCII.GetBytes("\n%%EOF\n")];
        return (await scope.ServiceProvider.GetRequiredService<IFileStore>().SaveAsync(new MemoryStream(pdf), "scan.pdf", "document", null, "test", Ct)).Value;
    }

    private static async Task<StoredFile> RowAsync(HospitalServer hospital, Guid id)
    {
        await using var scope = hospital.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<StoredFile>()
            .IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter, HospitalDbContext.FacilityFilter]).AsNoTracking().SingleAsync(f => f.Id == id, Ct);
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The test's own statements, run as the test database's superuser.")]
    private static async Task ExecuteAsync(HospitalServer hospital, string sql)
    {
        await using var connection = new NpgsqlConnection(hospital.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
