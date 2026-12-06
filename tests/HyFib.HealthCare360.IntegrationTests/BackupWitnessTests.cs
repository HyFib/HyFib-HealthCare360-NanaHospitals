using System.Net;
using System.Net.Http.Json;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Jobs;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The lab PC's backup witness reports to the server (SRS BKS-04): only an enrolled, unrevoked lab agent is heard, what
/// it sends is checked and kept a month, the server answers how long its vault may keep a backup (SRS BKS-07), and
/// Administration › Backups shows each lab PC's newest report (SRS BKS-05). Over the run's shared server, whose second
/// copy is a disk: HC360 knows no backup the reports name here.
/// </summary>
public sealed class BackupWitnessTests(HospitalServer server)
{
    private const string SyncedPath = "/api/v1/admin/backups/synced";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_an_enrolled_lab_agent_may_report_and_anyone_else_is_told_nothing()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var (agent, secret) = await EnrolAsync(server, admin, DeviceKind.LabAgent);
        var (workstation, workstationSecret) = await EnrolAsync(server, admin, DeviceKind.Workstation);
        var (revoked, revokedSecret) = await EnrolAsync(server, admin, DeviceKind.LabAgent);
        await admin.PostAsync($"/api/v1/admin/devices/{revoked}/revoke");
        var report = Report();
        try
        {
            (await ReportAsync(server, null, null, report)).ShouldBe(HttpStatusCode.Unauthorized, "without a credential");
            (await ReportAsync(server, agent, "not-the-secret", report)).ShouldBe(HttpStatusCode.Unauthorized, "with a wrong secret");
            (await ReportAsync(server, Guid.NewGuid(), secret, report)).ShouldBe(HttpStatusCode.Unauthorized, "for a device that does not exist");
            (await ReportAsync(server, workstation, workstationSecret, report)).ShouldBe(HttpStatusCode.Unauthorized, "for a workstation");
            (await ReportAsync(server, revoked, revokedSecret, report)).ShouldBe(HttpStatusCode.Unauthorized, "for a revoked lab agent");

            // A signed-in member of staff is no lab agent either, and does not see the backups' state.
            var (staff, _) = await server.SignInNewSessionAsync(HospitalServer.Users.FrontOffice);
            using (var asked = await staff.SendRawAsync(HttpMethod.Post, BackupWitnessProtocol.ReportPath, report))
            {
                asked.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            }

            using (var state = await staff.SendRawAsync(HttpMethod.Get, SyncedPath))
            {
                state.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            }

            (await ReportsAsync(agent, workstation, revoked)).ShouldBeEmpty("nothing refused is kept");
            (await ReportAsync(server, agent, secret, report)).ShouldBe(HttpStatusCode.OK, "the enrolled lab agent");
            (await ReportsAsync(agent)).ShouldHaveSingleItem().DeviceId.ShouldBe(agent);
        }
        finally
        {
            await RemoveAsync(agent, workstation, revoked);
        }
    }

    [Fact]
    public async Task A_report_is_kept_as_sent_for_a_month_and_the_backups_screen_shows_each_lab_pcs_newest()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var (agent, secret) = await EnrolAsync(server, admin, DeviceKind.LabAgent);
        var now = DateTimeOffset.UtcNow;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            db.AddRange(
                new BackupWitnessReport { DeviceId = agent, DeviceName = "LAB-PC-1", ReceivedAt = now.AddDays(-31), NewestBackupId = "hc360-20261201-013000-scheduled" },
                new BackupWitnessReport { DeviceId = agent, DeviceName = "LAB-PC-1", ReceivedAt = now.AddDays(-29), NewestBackupId = "hc360-20261203-013000-scheduled" });
            await db.SaveChangesAsync(Ct);
        }

        try
        {
            var sha = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            var report = Report() with
            {
                VerifiedManifestSha256 = sha,
                Problems = ["  files/blobs/ab/cd/x.blob is missing.  ", "The vault is nearly full."],
                AgentVersion = "1.4.0",
            };

            var (status, answer) = await SendAsync(server, agent, secret, report);
            status.ShouldBe(HttpStatusCode.OK);
            answer.ShouldNotBeNull().KeepDays.ShouldBe(server.Services.GetRequiredService<IOptions<PlatformOptions>>().Value.Backup.RetentionDays,
                "the vault keeps no backup longer than the server keeps its own");

            var kept = await ReportsAsync(agent);
            kept.Select(r => r.NewestBackupId).ShouldBe(["hc360-20261203-013000-scheduled", report.NewestBackupId], "a month is kept; the report before it is removed");
            var stored = kept[^1];
            stored.DeviceName.ShouldStartWith("Witness test ", customMessage: "the name the device enrolled with, not one it sends");
            stored.ReceivedAt.ShouldBeGreaterThanOrEqualTo(now.AddMinutes(-1));
            (stored.VerifiedBackupId, stored.VerifiedManifestSha256, stored.VerifiedAt).ShouldBe((report.VerifiedBackupId, sha.ToLowerInvariant(), report.VerifiedAt));
            stored.VerifiedBackupStartedAt.ShouldBe(new DateTimeOffset(2026, 12, 4, 1, 30, 0, TimeSpan.Zero), "read from the backup's name");
            (stored.FilesVerified, stored.BytesVerified, stored.NotDownloaded, stored.DatabaseOnly).ShouldBe((6, 52_000L, 2, true));
            stored.Problems.ShouldBe("files/blobs/ab/cd/x.blob is missing.\nThe vault is nearly full.");
            (stored.VaultBytes, stored.VaultQuotaBytes, stored.VaultSets, stored.AgentVersion).ShouldBe((52_000L, 120L << 30, 1, "1.4.0"));

            var shown = (await (await server.SignInAsync(HospitalServer.Users.Admin)).GetAsync<SyncedBackupStatusDto>(SyncedPath)).Witnesses
                .Where(w => w.DeviceId == agent).ShouldHaveSingleItem();
            (shown.VerifiedBackupId, shown.ManifestMatches, shown.NotDownloaded).ShouldBe((report.VerifiedBackupId, null, 2), "HC360 has no record of that backup");
            shown.Problems.ShouldBe(["files/blobs/ab/cd/x.blob is missing.", "The vault is nearly full."]);
        }
        finally
        {
            await RemoveAsync(agent);
        }
    }

    [Fact]
    public async Task A_report_that_does_not_hold_together_is_refused_and_not_kept()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var (agent, secret) = await EnrolAsync(server, admin, DeviceKind.LabAgent);
        try
        {
            foreach (var (bad, why) in new (BackupWitnessReportRequest, string)[]
                     {
                         (Report() with { VerifiedBackupId = "../../keys" }, "a backup id that is no backup's name"),
                         (Report() with { NewestBackupId = "hc360-2026-latest" }, "a newest backup that is no backup's name"),
                         (Report() with { VerifiedManifestSha256 = null }, "a backup found whole against no manifest"),
                         (Report() with { VerifiedManifestSha256 = "not-hex" }, "a manifest that is no SHA-256"),
                         (Report() with { FilesVerified = -1 }, "a count below nothing"),
                         (Report() with { Problems = [.. Enumerable.Range(0, BackupWitnessProtocol.MaxProblems + 1).Select(i => $"Problem {i}.")] }, "too many problems"),
                         (Report() with { Problems = [new string('x', BackupWitnessProtocol.MaxProblemLength + 1)] }, "a problem too long"),
                     })
            {
                (await ReportAsync(server, agent, secret, bad)).ShouldBe(HttpStatusCode.BadRequest, why);
            }

            (await ReportsAsync(agent)).ShouldBeEmpty();
        }
        finally
        {
            await RemoveAsync(agent);
        }
    }

    /// <summary>
    /// What a lab PC that syncs only the backups' <c>db\</c> found: a backup whole, two files online-only; the time it checked
    /// it to the second, as PostgreSQL keeps it to the microsecond.
    /// </summary>
    internal static BackupWitnessReportRequest Report(string verified = "hc360-20261204-013000-scheduled", string? manifestSha256 = null) =>
        new(true, verified, verified, manifestSha256 ?? new string('a', 64), DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(-3).ToUnixTimeSeconds()),
            6, 52_000, 2, [], 52_000, 120L << 30, 1, "1.4.0");

    internal static async Task<(Guid DeviceId, string Secret)> EnrolAsync(HospitalServer hospital, ApiClient admin, DeviceKind kind)
    {
        var code = await hospital.EnrollmentCodeAsync(admin, new CreateEnrollmentCodeRequest(kind, null, "Backup witness test", 30));
        var enrolled = await hospital.Anonymous(ownAddress: true).PostAsync<EnrollDeviceResponse>("/api/v1/devices/enroll",
            new EnrollDeviceRequest(code.Code, "Witness test " + Guid.NewGuid().ToString("N")[..6], "LAB-PC-1", "Windows 11", "1.4.0"));
        return (enrolled.DeviceId, enrolled.DeviceSecret);
    }

    /// <summary>Sends <paramref name="report"/> as the lab agent's witness does, with the device's id and secret when given.</summary>
    internal static async Task<HttpStatusCode> ReportAsync(HospitalServer hospital, Guid? deviceId, string? secret, BackupWitnessReportRequest report) =>
        (await SendAsync(hospital, deviceId, secret, report)).Status;

    /// <summary>Sends <paramref name="report"/> as <see cref="ReportAsync"/> does: the status, and the server's answer when it took the report.</summary>
    private static async Task<(HttpStatusCode Status, BackupWitnessAnswer? Answer)> SendAsync(HospitalServer hospital, Guid? deviceId, string? secret,
        BackupWitnessReportRequest report)
    {
        using var http = hospital.Anonymous(ownAddress: true).Http;
        if (deviceId is { } id)
        {
            http.DefaultRequestHeaders.Add(BackupWitnessProtocol.DeviceIdHeader, id.ToString());
            http.DefaultRequestHeaders.Add(BackupWitnessProtocol.DeviceKeyHeader, secret);
        }

        using var response = await http.PostAsJsonAsync(BackupWitnessProtocol.ReportPath, report, ApiClient.Json, Ct);
        return (response.StatusCode, response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<BackupWitnessAnswer>(ApiClient.Json, Ct) : null);
    }

    private async Task<List<BackupWitnessReport>> ReportsAsync(params Guid[] devices)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<BackupWitnessReport>().AsNoTracking()
            .Where(r => devices.Contains(r.DeviceId)).OrderBy(r => r.ReceivedAt).ToListAsync(Ct);
    }

    private async Task RemoveAsync(params Guid[] devices)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<BackupWitnessReport>().Where(r => devices.Contains(r.DeviceId)).ExecuteDeleteAsync(Ct);
    }
}
