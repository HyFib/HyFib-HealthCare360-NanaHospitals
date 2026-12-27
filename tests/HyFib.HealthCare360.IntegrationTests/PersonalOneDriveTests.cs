using System.Net;
using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Platform.Files;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.Platform.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The document copy to a personal account's OneDrive, over the real server, file store and database, with Microsoft a fake
/// one (<see cref="FakeGraph"/>): documents are saved here before it is connected and while it cannot be used, and are
/// copied, encrypted, once it is; the sign-in is kept encrypted, and nobody writes or reads it through the settings.
/// </summary>
public sealed class PersonalOneDriveTests
{
    private const string Address = "/api/v1/admin/documents/onedrive";
    private const string InAppFolder = FakeGraph.AppFolder + "/HC360/files/";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Documents_saved_before_it_is_connected_are_copied_encrypted_once_it_is()
    {
        var graph = new FakeGraph();
        await using var hospital = Hospital(graph);
        await hospital.InitializeAsync();
        var admin = await hospital.SignInAsync(HospitalServer.Users.Admin);

        var before = await SaveAsync(hospital);
        (await RowAsync(hospital, before.Id)).CopiedAt.ShouldBeNull("saved here: nothing is connected yet");
        (await admin.GetAsync<PersonalOneDriveStatusDto>(Address)).State.ShouldBe(PersonalOneDriveStates.NotConnected);

        graph.CodeUsedBy = "owner@example.com";
        await admin.PostAsync<PersonalOneDriveStatusDto>($"{Address}/connect");
        await hospital.Services.GetRequiredService<PersonalOneDriveConnection>().Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var status = await admin.GetAsync<PersonalOneDriveStatusDto>(Address);
        (status.State, status.Account, status.Problem).ShouldBe((PersonalOneDriveStates.Connected, "owner@example.com", null));

        var job = ActivatorUtilities.CreateInstance<DocumentCopyJob>(hospital.Services);
        for (var round = 0; (await RowAsync(hospital, before.Id)).CopiedAt is null; round++)
        {
            round.ShouldBeLessThan(20, "the background copy copies it");
            await job.RunOnceAsync(Ct);
        }

        var stored = await File.ReadAllBytesAsync(
            Path.Combine(hospital.Services.GetRequiredService<DataDirectories>().Files, before.StoragePath), Ct);
        graph.Files[InAppFolder + before.StoragePath.Replace('\\', '/')].ShouldBe(stored, "the copy is the document as stored: encrypted with the hospital's keys");
        Encoding.ASCII.GetString(stored).ShouldNotContain("%PDF", customMessage: "whoever opens the OneDrive cannot read it");

        // How much storage is left is seen at once: the document's own size is what it was saved with.
        (await admin.GetAsync<PersonalOneDriveStatusDto>(Address)).SpaceLeft.ShouldBe(4L << 30);
        (await hospital.Services.GetRequiredService<IPersonalOneDriveStore>().SizesAsync(DateTimeOffset.UtcNow.AddDays(-7), Ct)).Copied
            .ShouldBeGreaterThanOrEqualTo(before.SizeBytes);

        // Full: the document is saved here and its copy waits; with more storage it is copied, and nothing is connected again.
        graph.Interfere = r => r.Method == HttpMethod.Put ? FakeGraph.Error(HttpStatusCode.InsufficientStorage, "quotaLimitReached", "Full.") : null;
        var whileFull = await SaveAsync(hospital);
        (await RowAsync(hospital, whileFull.Id)).CopiedAt.ShouldBeNull("saved all the same");
        graph.Interfere = null;
        for (var round = 0; (await RowAsync(hospital, whileFull.Id)).CopiedAt is null; round++)
        {
            round.ShouldBeLessThan(20, "copied once there is room");
            await job.RunOnceAsync(Ct);
        }

        var after = await SaveAsync(hospital);
        (await RowAsync(hospital, after.Id)).CopiedAt.ShouldNotBeNull("copied before its row commits, as to the hospital's own OneDrive");

        // Another account is connected while a save is under way, whose copy went to the first: it is made again, in the second.
        graph.CodeUsedBy = "another@example.com";
        await admin.PostAsync<PersonalOneDriveStatusDto>($"{Address}/connect");
        await hospital.Services.GetRequiredService<PersonalOneDriveConnection>().Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await using (var late = hospital.Services.CreateAsyncScope())
        {
            var db = late.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var sent = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.Set<StoredFile>().Where(f => f.Id == after.Id).ExecuteUpdateAsync(set => set.SetProperty(f => f.CopiedAt, sent), Ct);
        }

        var inSecond = InAppFolder + after.StoragePath.Replace('\\', '/');
        graph.Files.Remove(inSecond, out _);
        for (var round = 0; !graph.Files.ContainsKey(inSecond); round++)
        {
            round.ShouldBeLessThan(20, "the background copy finds it");
            await job.RunOnceAsync(Ct);
        }

        // The sign-in ends, as when the account's password changes: the save goes on, and System health says so.
        graph.RevokeTokens();
        graph.RefreshTokens.Clear();
        var alone = await SaveAsync(hospital);
        (await RowAsync(hospital, alone.Id)).CopiedAt.ShouldBeNull();
        (await admin.GetAsync<PersonalOneDriveStatusDto>(Address)).State.ShouldBe(PersonalOneDriveStates.Ended);
        await using var scope = hospital.Services.CreateAsyncScope();
        (await ActivatorUtilities.CreateInstance<DocumentCopyWarnings>(scope.ServiceProvider).WarningsAsync(Ct))
            .ShouldContain(w => w.Code == DocumentCopyWarnings.DisconnectedCode && w.Severity == "critical");
    }

    [Fact]
    public async Task The_sign_in_is_kept_encrypted_and_only_a_system_administrator_connects_it()
    {
        var graph = new FakeGraph { CodeUsedBy = "owner@example.com" };
        await using var hospital = Hospital(graph);
        await hospital.InitializeAsync();
        var admin = await hospital.SignInAsync(HospitalServer.Users.Admin);
        var doctor = await hospital.SignInAsync(HospitalServer.Users.Doctor);

        using (var refused = await doctor.SendRawAsync(HttpMethod.Post, $"{Address}/connect", null))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        await admin.PostAsync<PersonalOneDriveStatusDto>($"{Address}/connect");
        await hospital.Services.GetRequiredService<PersonalOneDriveConnection>().Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        await using (var scope = hospital.Services.CreateAsyncScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<SystemSetting>().AsNoTracking()
                .SingleAsync(s => s.Key == PersonalOneDrive.SettingKey, Ct);
            row.IsSecret.ShouldBeTrue();
            row.Value.ShouldNotContain("refresh");
            row.Value.ShouldNotContain("owner@example.com");
        }

        using var written = await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/admin/settings/{PersonalOneDrive.SettingKey}", new { value = "x", secret = true });
        written.StatusCode.ShouldBe(HttpStatusCode.BadRequest, "HC360 keeps it itself");

        (await admin.PostAsync<PersonalOneDriveStatusDto>($"{Address}/disconnect")).State.ShouldBe(PersonalOneDriveStates.NotConnected);
    }

    private static HospitalServer Hospital(FakeGraph graph) => new(builder =>
    {
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{DocumentCopyOptions.Section}:Account"] = nameof(DocumentCopyAccount.Personal),
            [$"{DocumentCopyOptions.Section}:ClientId"] = FakeGraph.ClientId,
        });
        builder.Services.AddHttpClient(OneDriveFolder.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => graph);
    });

    private static async Task<StoredFile> SaveAsync(HospitalServer hospital)
    {
        await using var scope = hospital.Services.CreateAsyncScope();
        byte[] pdf = [.. Encoding.ASCII.GetBytes("%PDF-1.4\n%HC360 test\n"), .. RandomNumberGenerator.GetBytes(2048), .. Encoding.ASCII.GetBytes("\n%%EOF\n")];
        return (await scope.ServiceProvider.GetRequiredService<IFileStore>().SaveAsync(new MemoryStream(pdf), "made-up.pdf", "document", null, "test", Ct)).Value;
    }

    private static async Task<StoredFile> RowAsync(HospitalServer hospital, Guid id)
    {
        await using var scope = hospital.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<StoredFile>().AsNoTracking().SingleAsync(f => f.Id == id, Ct);
    }
}
