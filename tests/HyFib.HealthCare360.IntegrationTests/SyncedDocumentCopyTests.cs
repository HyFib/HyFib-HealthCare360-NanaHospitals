using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Platform.Files;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// DED-20, for a hospital without Microsoft 365: every stored document is put in a folder on the server that the OneDrive
/// app uploads to a personal account, and counts as copied once Windows says that OneDrive holds it. Over the real file store
/// and database, with the OneDrive app a test's own (<see cref="FakeOneDriveApp"/>).
/// </summary>
public sealed class SyncedDocumentCopyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_document_is_put_in_the_folder_as_it_is_saved_and_counts_as_copied_once_onedrive_holds_it()
    {
        using var app = new FakeOneDriveApp { Uploads = false };
        await using var hospital = Hospital(app);
        await hospital.InitializeAsync();

        var file = await SaveAsync(hospital);

        var path = $"files/{file.StoragePath.Replace('\\', '/')}";
        app.Copies.ShouldBe([path]);
        var stored = await File.ReadAllBytesAsync(Path.Combine(hospital.Services.GetRequiredService<DataDirectories>().Files, file.StoragePath), Ct);
        (await File.ReadAllBytesAsync(Path.Combine(app.Folder, path), Ct)).ShouldBe(stored, "the copy is the document as stored: encrypted with the hospital's keys");
        var waiting = await RowAsync(hospital, file.Id);
        (waiting.CopyHash, waiting.CopyAttempts, waiting.CopyError).ShouldBe((QuickXorHash.Of(stored), 0, null));
        waiting.CopiedAt.ShouldBeNull("it is on this server alone until OneDrive holds it");

        // Half an hour with nothing uploaded: System health pages IT on-call.
        await RoundAsync(hospital);
        (await RowAsync(hospital, file.Id)).CopiedAt.ShouldBeNull();
        (await WarningsAsync(hospital, TimeSpan.FromMinutes(20))).ShouldBeEmpty();
        var stopped = (await WarningsAsync(hospital, TimeSpan.FromMinutes(31))).ShouldHaveSingleItem();
        (stopped.Code, stopped.Severity).ShouldBe((DocumentCopyWarnings.NotUploadingCode, "critical"));
        stopped.Message.ShouldStartWith("1 document(s) are on this server alone");

        // OneDrive uploads again, by itself: HC360 sees it, and the alert clears.
        app.Uploads = true;
        await RoundAsync(hospital);
        (await RowAsync(hospital, file.Id)).CopiedAt.ShouldNotBeNull();
        (await WarningsAsync(hospital, TimeSpan.FromMinutes(31))).ShouldBeEmpty();
    }

    [Fact]
    public async Task While_onedrive_is_signed_out_a_document_is_saved_and_it_is_put_in_the_folder_afterwards()
    {
        using var app = new FakeOneDriveApp { SignedIn = false };
        await using var hospital = Hospital(app);
        await hospital.InitializeAsync();

        var file = await SaveAsync(hospital);

        app.Copies.ShouldBeEmpty();
        (await RowAsync(hospital, file.Id)).CopyError.ShouldNotBeNull().ShouldContain("No OneDrive app on this server looks after");
        var failing = (await WarningsAsync(hospital, TimeSpan.FromMinutes(11))).ShouldHaveSingleItem();
        (failing.Code, failing.Severity).ShouldBe((DocumentCopyWarnings.FailingCode, "critical"));

        app.SignedIn = true;
        await RoundAsync(hospital);
        app.Copies.Count.ShouldBe(1);
        (await RowAsync(hospital, file.Id)).CopiedAt.ShouldNotBeNull();
        (await WarningsAsync(hospital, TimeSpan.FromMinutes(11))).ShouldBeEmpty();
    }

    [Fact]
    public async Task With_another_folder_every_document_is_copied_again_and_one_taken_from_the_folder_too_early_is_put_back()
    {
        using var app = new FakeOneDriveApp();
        await using var hospital = Hospital(app);
        await hospital.InitializeAsync();
        var file = await SaveAsync(hospital);
        await RoundAsync(hospital);
        (await RowAsync(hospital, file.Id)).CopiedAt.ShouldNotBeNull();

        // Another account: its OneDrive has a folder of its own, with none of the copies.
        app.Uploads = false;
        app.SwitchAccount();
        await RoundAsync(hospital);
        app.Copies.Count.ShouldBe(1);
        (await RowAsync(hospital, file.Id)).CopiedAt.ShouldBeNull("the other account's OneDrive does not hold it yet");

        // Someone clears the folder before OneDrive has the copy.
        File.Delete(Path.Combine(app.Folder, app.Copies[0]));
        await RoundAsync(hospital);
        await RoundAsync(hospital);
        app.Copies.Count.ShouldBe(1);

        app.Uploads = true;
        await RoundAsync(hospital);
        (await RowAsync(hospital, file.Id)).CopiedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task The_copy_of_a_document_whose_row_was_rolled_back_goes_from_the_folder()
    {
        using var app = new FakeOneDriveApp { Uploads = false };
        await using var hospital = Hospital(app);
        await hospital.InitializeAsync();
        await using var scope = hospital.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        var file = (await store.SaveAsync(new MemoryStream(Pdf()), "consent.pdf", "document", null, "test", Ct)).Value;
        app.Copies.Count.ShouldBe(1);

        await transaction.RollbackAsync(Ct);
        store.Discard([file]);

        for (var i = 0; i < 100 && app.Copies.Count > 0; i++)
        {
            await Task.Delay(100, Ct);
        }

        app.Copies.ShouldBeEmpty("no row names it now, here or in OneDrive");
    }

    private static HospitalServer Hospital(FakeOneDriveApp app) => new(builder =>
    {
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [$"{DocumentCopyOptions.Section}:SyncedFolder"] = app.Folder });
        builder.Services.AddSingleton<ISyncedFileStates>(app);
        // Each round is the test's own (RoundAsync).
        builder.Services.Remove(builder.Services.Single(d => d.ImplementationType == typeof(DocumentCopyJob)));
    });

    private static Task RoundAsync(HospitalServer hospital) => ActivatorUtilities.CreateInstance<DocumentCopyJob>(hospital.Services).RunOnceAsync(Ct);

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
