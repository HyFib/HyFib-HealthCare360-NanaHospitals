using System.Net;
using HyFib.HealthCare360.Platform;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Jobs;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What shows a backup copied to the folder the OneDrive client syncs left the server (SRS BKS-02, BKS-04, BKS-05), over a
/// real backup on a server of the test's own whose second copy is that folder, with Microsoft Graph a fake one
/// (<see cref="FakeGraph"/>): the cloud check records on the backup what OneDrive holds of it, a lab PC's report is
/// compared with the manifest HC360 wrote, and System health asks for one or the other.
/// </summary>
public sealed class SyncedBackupEvidenceTests : IDisposable
{
    private const string CloudFolder = "HC360-Backups";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-tests", "it-synced-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Synced => Path.Combine(_root, "OneDrive - Nana Hospitals", CloudFolder);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task The_cloud_check_and_the_lab_witness_show_the_backup_left_the_server_and_system_health_asks_for_one()
    {
        using var graph = new FakeGraph();
        await using var hospital = Hospital(graph);
        await hospital.InitializeAsync();
        var options = hospital.Services.GetRequiredService<IOptions<PlatformOptions>>().Value;
        var zone = PlatformServiceCollectionExtensions.ResolveTimeZone(options.TimeZone);

        BackupRunDto run;
        await using (var scope = hospital.Services.CreateAsyncScope())
        {
            run = await scope.ServiceProvider.GetRequiredService<BackupService>().RunAsync(BackupKind.Manual, null, Ct);
        }

        run.Status.ShouldBe(BackupStatus.Succeeded, run.Error);
        run.SecondaryCopied.ShouldBeTrue(run.Error);
        var manifestSha256 = run.SyncedManifestSha256.ShouldNotBeNull("the manifest is written into the synced folder after the backup's files");
        var id = BackupSetManifests.IdOf(run.FileName!);
        var now = DateTimeOffset.UtcNow;

        // Before the cloud check has asked: OneDrive is given the hours set, then System health says nothing shows a copy.
        var evidence = await EvidenceAsync(hospital, now);
        evidence.Newest.ShouldNotBeNull().BackupId.ShouldBe(id);
        evidence.Newest.ManifestSha256.ShouldBe(manifestSha256);
        SystemHealthSyncedBackups.Warnings(Live(options, cloud: true), evidence, now, zone).ShouldBeEmpty();
        var pending = SystemHealthSyncedBackups.Warnings(Live(options, cloud: true), evidence, now.AddHours(13), zone).ShouldHaveSingleItem();
        (pending.Code, pending.Severity).ShouldBe((SystemHealthSyncedBackups.CloudUnconfirmedCode, "critical"));
        SystemHealthSyncedBackups.Warnings(Live(options, cloud: false), evidence, now, zone).ShouldHaveSingleItem().Code
            .ShouldBe(SystemHealthSyncedBackups.NoEvidenceCode, "with neither the cloud check nor a lab PC's witness");

        // OneDrive has uploaded nothing yet: the check says so on the backup.
        var nothing = await CheckAsync(hospital);
        (nothing.BackupId, nothing.Confirmed).ShouldBe((id, false));
        var waiting = await RunAsync(hospital, run.Id);
        waiting.CloudCheckedAt.ShouldNotBeNull();
        waiting.CloudConfirmedAt.ShouldBeNull();
        waiting.CloudProblem.ShouldNotBeNull().ShouldContain("are not there yet");

        // Once it has: confirmed, and not asked about again.
        Upload(graph);
        (await CheckAsync(hospital)).Confirmed.ShouldBeTrue();
        var confirmed = await RunAsync(hospital, run.Id);
        confirmed.CloudConfirmedAt.ShouldNotBeNull();
        confirmed.CloudProblem.ShouldBeNull();
        var asked = graph.Requests.Count(r => r.Uri.AbsolutePath.Contains($"/root:/{CloudFolder}/", StringComparison.Ordinal));
        (await CheckAsync(hospital)).ShouldBe(new BackupCloudCheckRun(id, true, 0, null));
        graph.Requests.Count(r => r.Uri.AbsolutePath.Contains($"/root:/{CloudFolder}/", StringComparison.Ordinal)).ShouldBe(asked);
        SystemHealthSyncedBackups.Warnings(Live(options, cloud: true), await EvidenceAsync(hospital, now), now.AddHours(13), zone).ShouldBeEmpty();

        // A lab PC that found the backup whole against the manifest HC360 wrote, and one that checked another manifest.
        var admin = await hospital.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var (lab, labSecret) = await BackupWitnessTests.EnrolAsync(hospital, admin, DeviceKind.LabAgent);
        var (other, otherSecret) = await BackupWitnessTests.EnrolAsync(hospital, admin, DeviceKind.LabAgent);
        (await BackupWitnessTests.ReportAsync(hospital, lab, labSecret, BackupWitnessTests.Report(id, manifestSha256.ToUpperInvariant())))
            .ShouldBe(HttpStatusCode.NoContent);
        (await BackupWitnessTests.ReportAsync(hospital, other, otherSecret, BackupWitnessTests.Report(id, new string('b', 64))))
            .ShouldBe(HttpStatusCode.NoContent);

        var status = await (await hospital.SignInAsync(HospitalServer.Users.Admin)).GetAsync<SyncedBackupStatusDto>("/api/v1/admin/backups/synced");
        status.Folder.ShouldBe(Synced);
        status.LatestManifest.ShouldNotBeNull().BackupId.ShouldBe(id);
        status.LatestManifest.Sha256.ShouldBe(manifestSha256);
        status.LatestManifest.Files.ShouldBeGreaterThanOrEqualTo(2, "the backup's archive and its list of documents at least");
        (status.Cloud.Configured, status.Cloud.BackupId, status.Cloud.Problem).ShouldBe((true, id, null));
        status.Cloud.ConfirmedAt.ShouldNotBeNull();
        status.Witnesses.Single(w => w.DeviceId == lab).ManifestMatches.ShouldBe(true);
        status.Witnesses.Single(w => w.DeviceId == other).ManifestMatches.ShouldBe(false, "its copy may have been changed");

        // With the lab PC's witness alone: the backup it found whole is evidence for the hours set, then it is behind.
        var witnessed = await EvidenceAsync(hospital, now);
        SystemHealthSyncedBackups.Warnings(Live(options, cloud: false), witnessed, now, zone).ShouldBeEmpty();
        var stale = SystemHealthSyncedBackups.Warnings(Live(options, cloud: false), witnessed, now.AddHours(37), zone).ShouldHaveSingleItem();
        (stale.Code, stale.Severity).ShouldBe((SystemHealthSyncedBackups.LabCopyStaleCode, "critical"));
        stale.Message.ShouldContain($"last found {id} whole");
        stale.Message.ShouldContain("not the one HC360 wrote");
    }

    /// <summary>A server whose second copy is the synced folder, with the cloud check set up on the fake Graph's drive.</summary>
    private HospitalServer Hospital(FakeGraph graph) => new(builder =>
    {
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{DocumentCopyOptions.Section}:TenantId"] = FakeGraph.Tenant,
            [$"{DocumentCopyOptions.Section}:ClientId"] = FakeGraph.ClientId,
            [$"{DocumentCopyOptions.Section}:CertificateThumbprint"] = new string('A', 40),
            [$"{DocumentCopyOptions.Section}:DriveId"] = FakeGraph.DriveId,
            ["HealthCare360:Backup:SecondaryKind"] = nameof(BackupSecondaryKind.SyncedFolder),
            ["HealthCare360:Backup:SecondaryDirectory"] = Synced,
            [$"{SyncedFolderOptions.Section}:StagingDirectory"] = Path.Combine(_root, "staging"),
            [$"{SyncedFolderOptions.Section}:CloudPath"] = CloudFolder,
        });
        builder.Services.AddSingleton(graph.Store());
        builder.Services.AddHttpClient(OneDriveFolder.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => graph);
    });

    /// <summary>
    /// The server's backup settings as a live server's: backups on and no simulators, so System health judges them (the test
    /// server is a training one, which it does not); the cloud check set up when <paramref name="cloud"/>.
    /// </summary>
    private static PlatformOptions Live(PlatformOptions server, bool cloud)
    {
        var live = new PlatformOptions { DocumentCopy = server.DocumentCopy, TimeZone = server.TimeZone };
        live.Backup.SecondaryKind = server.Backup.SecondaryKind;
        live.Backup.SecondaryDirectory = server.Backup.SecondaryDirectory;
        live.Backup.SyncedFolder.CloudPath = cloud ? server.Backup.SyncedFolder.CloudPath : null;
        return live;
    }

    /// <summary>What the OneDrive client would have uploaded by now: the whole synced folder.</summary>
    private void Upload(FakeGraph graph)
    {
        foreach (var file in Directory.EnumerateFiles(Synced, "*", SearchOption.AllDirectories))
        {
            graph.Put($"{CloudFolder}/{Path.GetRelativePath(Synced, file).Replace(Path.DirectorySeparatorChar, '/')}", File.ReadAllBytes(file));
        }
    }

    private static async Task<BackupCloudCheckRun> CheckAsync(HospitalServer hospital)
    {
        await using var scope = hospital.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BackupCloudCheck>().RunAsync(Ct);
    }

    private static async Task<SyncedEvidence> EvidenceAsync(HospitalServer hospital, DateTimeOffset now)
    {
        await using var scope = hospital.Services.CreateAsyncScope();
        return await SystemHealthSyncedBackups.EvidenceAsync(scope.ServiceProvider.GetRequiredService<HospitalDbContext>(), now, Ct);
    }

    private static async Task<BackupRun> RunAsync(HospitalServer hospital, Guid id)
    {
        await using var scope = hospital.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<BackupRun>().AsNoTracking().SingleAsync(r => r.Id == id, Ct);
    }
}
