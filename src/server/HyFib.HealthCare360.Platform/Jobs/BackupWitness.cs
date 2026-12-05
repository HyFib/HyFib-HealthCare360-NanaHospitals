using FluentValidation;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Jobs;

/// <summary>
/// What the lab PC's backup witness (SRS BKS-04) last found, as it reported it: the lab PC's own copy of the synced folder,
/// through the same OneDrive account, checked file by file against the manifests HC360 wrote, and the backups it keeps in
/// its vault outside OneDrive. One row a report, kept <see cref="BackupWitnessEndpoints.KeepFor"/>.
/// </summary>
public sealed class BackupWitnessReport
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The lab agent that reported (<see cref="Device"/>, of kind LabAgent).</summary>
    public Guid DeviceId { get; set; }

    public string DeviceName { get; set; } = string.Empty;

    public DateTimeOffset ReceivedAt { get; set; }

    /// <summary>The lab PC syncs only the backups' <c>db\</c>: the documents are neither checked nor kept there.</summary>
    public bool DatabaseOnly { get; set; }

    /// <summary>The newest backup the lab PC's <c>latest.json</c> names.</summary>
    public string? NewestBackupId { get; set; }

    /// <summary>The newest backup the lab PC found whole: every file its manifest names there and unchanged.</summary>
    public string? VerifiedBackupId { get; set; }

    /// <summary>When that backup was made, by its name.</summary>
    public DateTimeOffset? VerifiedBackupStartedAt { get; set; }

    /// <summary>The SHA-256 of the manifest the lab PC checked that backup against.</summary>
    public string? VerifiedManifestSha256 { get; set; }

    /// <summary>When the lab PC finished checking it.</summary>
    public DateTimeOffset? VerifiedAt { get; set; }

    /// <summary>How many files of that backup it checked, and their bytes.</summary>
    public int FilesVerified { get; set; }

    public long BytesVerified { get; set; }

    /// <summary>Files OneDrive left online-only on the lab PC (Files On-Demand), which the witness never downloads.</summary>
    public int NotDownloaded { get; set; }

    /// <summary>What it found wrong, a sentence a line: a file missing, cut short or changed, or the vault too small.</summary>
    public string? Problems { get; set; }

    /// <summary>The bytes the vault holds, its quota, and how many whole backups it keeps.</summary>
    public long VaultBytes { get; set; }

    public long VaultQuotaBytes { get; set; }

    public int VaultSets { get; set; }

    public string? AgentVersion { get; set; }
}

internal sealed class BackupWitnessReportConfiguration : IEntityTypeConfiguration<BackupWitnessReport>
{
    public void Configure(EntityTypeBuilder<BackupWitnessReport> b)
    {
        b.ToTable("backup_witness_reports", "platform");
        b.HasKey(x => x.Id);
        b.Property(x => x.DeviceName).HasMaxLength(200);
        b.Property(x => x.NewestBackupId).HasMaxLength(100);
        b.Property(x => x.VerifiedBackupId).HasMaxLength(100);
        b.Property(x => x.VerifiedManifestSha256).HasMaxLength(64);
        b.Property(x => x.Problems).HasMaxLength(4000);
        b.Property(x => x.AgentVersion).HasMaxLength(50);
        b.HasIndex(x => new { x.DeviceId, x.ReceivedAt });
        b.HasIndex(x => x.ReceivedAt);
    }
}

/// <summary>
/// A report from the lab PC's backup witness: what its copy of the synced folder holds (<see cref="BackupWitnessReport"/>).
/// Backup ids are file names without the extension; <see cref="Problems"/> are sentences.
/// </summary>
public sealed record BackupWitnessReportRequest(
    bool DatabaseOnly,
    string? NewestBackupId,
    string? VerifiedBackupId,
    string? VerifiedManifestSha256,
    DateTimeOffset? VerifiedAt,
    int FilesVerified,
    long BytesVerified,
    int NotDownloaded,
    IReadOnlyList<string>? Problems,
    long VaultBytes,
    long VaultQuotaBytes,
    int VaultSets,
    string? AgentVersion);

public sealed class BackupWitnessReportRequestValidator : AbstractValidator<BackupWitnessReportRequest>
{
    public BackupWitnessReportRequestValidator()
    {
        RuleFor(r => r.NewestBackupId).Must(BeABackupId).WithMessage("A backup id is a backup's file name without its extension.");
        RuleFor(r => r.VerifiedBackupId).Must(BeABackupId).WithMessage("A backup id is a backup's file name without its extension.");
        RuleFor(r => r.VerifiedManifestSha256).Matches("^[0-9a-fA-F]{64}$").When(r => r.VerifiedManifestSha256 is not null);
        RuleFor(r => r.VerifiedManifestSha256).NotEmpty().When(r => r.VerifiedBackupId is not null).WithMessage("Name the manifest the backup was checked against.");
        RuleFor(r => r.FilesVerified).GreaterThanOrEqualTo(0);
        RuleFor(r => r.BytesVerified).GreaterThanOrEqualTo(0);
        RuleFor(r => r.NotDownloaded).GreaterThanOrEqualTo(0);
        RuleFor(r => r.VaultBytes).GreaterThanOrEqualTo(0);
        RuleFor(r => r.VaultQuotaBytes).GreaterThanOrEqualTo(0);
        RuleFor(r => r.VaultSets).GreaterThanOrEqualTo(0);
        RuleFor(r => r.Problems).Must(p => p is null || p.Count <= BackupWitnessProtocol.MaxProblems)
            .WithMessage($"Report at most {BackupWitnessProtocol.MaxProblems} problems.");
        RuleForEach(r => r.Problems).NotEmpty().MaximumLength(BackupWitnessProtocol.MaxProblemLength);
        RuleFor(r => r.AgentVersion).MaximumLength(50);
    }

    private static bool BeABackupId(string? id) => id is null || (id.Length <= 100 && BackupFile.From(id + BackupService.FileExtension) is not null);
}

/// <summary>
/// The server's answer to a report: the most days the lab PC's vault may keep a backup, counted from when it was made, the
/// days the server keeps its own (<see cref="BackupOptions.RetentionDays"/>). The vault then keeps no backup longer than
/// the privacy notice counts (<see cref="BackupRetention.DaysAsync"/>, SRS BKS-07), the newest it holds aside.
/// </summary>
public sealed record BackupWitnessAnswer(int KeepDays);

/// <summary>A lab PC's witness as Administration › Backups shows it: its newest report.</summary>
/// <param name="ManifestMatches">Whether the manifest it checked is the one HC360 wrote for that backup; null when HC360 no longer knows the backup.</param>
public sealed record BackupWitnessDto(
    Guid DeviceId,
    string DeviceName,
    DateTimeOffset ReceivedAt,
    bool DatabaseOnly,
    string? NewestBackupId,
    string? VerifiedBackupId,
    DateTimeOffset? VerifiedBackupStartedAt,
    bool? ManifestMatches,
    DateTimeOffset? VerifiedAt,
    int FilesVerified,
    long BytesVerified,
    int NotDownloaded,
    IReadOnlyList<string> Problems,
    long VaultBytes,
    long VaultQuotaBytes,
    int VaultSets);

/// <summary>The newest manifest in the synced folder (<see cref="BackupSetManifests"/>), as the server that writes it reads it.</summary>
public sealed record SyncedManifestDto(string BackupId, DateTimeOffset WrittenAt, string Sha256, int Files, long Bytes, int Documents);

/// <summary>Whether OneDrive holds the newest backup's files (<see cref="BackupCloudCheck"/>).</summary>
/// <param name="Configured">The cloud check is set up: a path in the OneDrive and the document copy's app registration.</param>
public sealed record SyncedCloudDto(bool Configured, string? Path, string? BackupId, DateTimeOffset? ConfirmedAt, DateTimeOffset? CheckedAt, string? Problem);

/// <summary>
/// The backups' second copy in a folder the OneDrive client syncs, for Administration › Backups (SRS BKS-05): the folder,
/// its staging folder and retention, the newest manifest, the cloud check, each lab PC's witness and what System health
/// says of them. <see cref="Folder"/> is null when the second copy is no synced folder.
/// </summary>
/// <param name="RetentionDaily">The backups it keeps, as counts in use (<see cref="BackupRetentionOptions.DailyKept"/>: at least the newest day's).</param>
public sealed record SyncedBackupStatusDto(
    string? Folder,
    string? StagingFolder,
    int RetentionDaily,
    int RetentionWeekly,
    int RetentionMonthly,
    SyncedManifestDto? LatestManifest,
    SyncedCloudDto Cloud,
    IReadOnlyList<BackupWitnessDto> Witnesses,
    IReadOnlyList<HealthWarning> Findings);

/// <summary>
/// Where the lab PC's backup witness reports and how it proves itself: the lab agent keeps its own copy of these, which its
/// tests check against this one.
/// </summary>
public static class BackupWitnessProtocol
{
    public const string ReportPath = "/api/v1/devices/backup-witness";
    public const string DeviceIdHeader = "X-Device-Id";
    public const string DeviceKeyHeader = "X-Device-Key";

    /// <summary>The most problems one report lists, each at most <see cref="MaxProblemLength"/> characters.</summary>
    public const int MaxProblems = 50;

    public const int MaxProblemLength = 500;
}

/// <summary>
/// The backup witness's endpoints (SRS BKS-04, BKS-05).
/// <list type="bullet">
/// <item><c>POST /api/v1/devices/backup-witness</c>: an enrolled, unrevoked lab agent reports what its copy of the synced
/// folder holds, presenting its device id (<c>X-Device-Id</c>) and secret (<c>X-Device-Key</c>), as it does for its
/// heartbeat, and is told how long its vault may keep a backup (<see cref="BackupWitnessAnswer"/>); anyone else gets 401
/// and nothing more.</item>
/// <item><c>GET /api/v1/admin/backups/synced</c>: the synced folder's state for Administration › Backups.</item>
/// </list>
/// </summary>
internal static class BackupWitnessEndpoints
{
    public const string ReportPath = BackupWitnessProtocol.ReportPath;
    public const string DeviceIdHeader = BackupWitnessProtocol.DeviceIdHeader;
    public const string DeviceKeyHeader = BackupWitnessProtocol.DeviceKeyHeader;

    /// <summary>How long reports are kept: the newest of each lab PC is what counts, the rest is its recent history.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

    private static readonly string NoDevice = SecretTokens.Hash("no such device");

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost(ReportPath, ReportAsync)
            .WithTags("Devices")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Device)
            .WithValidation<BackupWitnessReportRequest>();

        app.MapGet("/api/v1/admin/backups/synced", async (HospitalDbContext db, IOptions<PlatformOptions> options, DataDirectories directories, TimeProvider time,
                CancellationToken ct) => TypedResults.Ok(await StatusAsync(db, options.Value, directories, time.GetUtcNow(), ct)))
            .WithTags("Administration")
            .RequirePermission(PlatformPermissions.BackupsManage);
    }

    /// <summary>
    /// The enrolled lab agent presenting its credential, or null. The secret is compared in constant time, also when the
    /// device does not exist; other kinds of device and revoked ones are refused like a wrong secret.
    /// </summary>
    internal static async Task<Device?> AuthenticateAsync(HttpContext http, HospitalDbContext db, CancellationToken ct)
    {
        var key = http.Request.Headers[DeviceKeyHeader].ToString();
        if (!Guid.TryParse(http.Request.Headers[DeviceIdHeader].ToString(), out var deviceId) || key.Length is 0 or > 256)
        {
            return null;
        }

        var device = await db.Set<Device>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == deviceId, ct);
        var matches = SecretTokens.FixedTimeEquals(device?.SecretHash ?? NoDevice, SecretTokens.Hash(key));
        return device is not null && matches && !device.IsRevoked && device.Kind == DeviceKind.LabAgent ? device : null;
    }

    private static async Task<IResult> ReportAsync(BackupWitnessReportRequest request, HttpContext http, HospitalDbContext db, IOptions<PlatformOptions> options,
        TimeProvider time, ILoggerFactory loggers, CancellationToken ct)
    {
        if (await AuthenticateAsync(http, db, ct) is not { } device)
        {
            loggers.CreateLogger(typeof(BackupWitnessEndpoints)).LogWarning("A backup witness report was refused: not an enrolled, unrevoked lab agent, or a wrong key");
            return TypedResults.Problem(title: "This device is not an enrolled lab agent.", statusCode: StatusCodes.Status401Unauthorized);
        }

        // A report is the record of what the lab PC found, written once; the history is kept a month.
        var now = time.GetUtcNow();
        var problems = (request.Problems ?? []).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        var joined = string.Join('\n', problems);
        db.Add(new BackupWitnessReport
        {
            DeviceId = device.Id,
            DeviceName = device.Name.Length > 200 ? device.Name[..200] : device.Name,
            ReceivedAt = now,
            DatabaseOnly = request.DatabaseOnly,
            NewestBackupId = request.NewestBackupId,
            VerifiedBackupId = request.VerifiedBackupId,
            VerifiedBackupStartedAt = request.VerifiedBackupId is { } id ? BackupFile.From(id + BackupService.FileExtension)?.StartedAt : null,
            VerifiedManifestSha256 = request.VerifiedManifestSha256 is { } sha ? Convert.ToHexStringLower(Convert.FromHexString(sha)) : null,
            VerifiedAt = request.VerifiedAt,
            FilesVerified = request.FilesVerified,
            BytesVerified = request.BytesVerified,
            NotDownloaded = request.NotDownloaded,
            Problems = joined.Length == 0 ? null : joined.Length > 4000 ? joined[..4000] : joined,
            VaultBytes = request.VaultBytes,
            VaultQuotaBytes = request.VaultQuotaBytes,
            VaultSets = request.VaultSets,
            AgentVersion = request.AgentVersion?.Trim() is { Length: > 0 } version ? version : device.AppVersion,
        });
        await db.SaveChangesAsync(ct);
        var before = now - KeepFor;
        await db.Set<BackupWitnessReport>().Where(r => r.ReceivedAt < before).ExecuteDeleteAsync(ct);
        return TypedResults.Ok(new BackupWitnessAnswer(Math.Max(options.Value.Backup.RetentionDays, 1)));
    }

    /// <summary>The newest report of each lab PC within <see cref="KeepFor"/>, each with whether the manifest it checked is the one HC360 wrote.</summary>
    internal static async Task<IReadOnlyList<BackupWitnessDto>> WitnessesAsync(HospitalDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - KeepFor;
        var reports = await db.Set<BackupWitnessReport>().AsNoTracking().Where(r => r.ReceivedAt >= since).ToListAsync(ct);
        var newest = reports.GroupBy(r => r.DeviceId).Select(g => g.MaxBy(r => r.ReceivedAt)!).OrderByDescending(r => r.ReceivedAt).ToList();
        var files = newest.Where(r => r.VerifiedBackupId is not null).Select(r => r.VerifiedBackupId + BackupService.FileExtension).Distinct().ToList();
        var manifests = (await db.Set<BackupRun>().AsNoTracking()
                .Where(r => r.FileName != null && files.Contains(r.FileName) && r.SyncedManifestSha256 != null)
                .Select(r => new { r.FileName, r.SyncedManifestSha256 })
                .ToListAsync(ct))
            .GroupBy(r => r.FileName!).ToDictionary(g => g.Key, g => g.Select(r => r.SyncedManifestSha256!).ToHashSet(StringComparer.OrdinalIgnoreCase), StringComparer.Ordinal);
        return newest.Select(r => new BackupWitnessDto(
                r.DeviceId, r.DeviceName, r.ReceivedAt, r.DatabaseOnly, r.NewestBackupId, r.VerifiedBackupId, r.VerifiedBackupStartedAt,
                r.VerifiedBackupId is null || !manifests.TryGetValue(r.VerifiedBackupId + BackupService.FileExtension, out var written)
                    ? null
                    : written.Contains(r.VerifiedManifestSha256 ?? string.Empty),
                r.VerifiedAt, r.FilesVerified, r.BytesVerified, r.NotDownloaded,
                r.Problems?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [], r.VaultBytes, r.VaultQuotaBytes, r.VaultSets))
            .ToList();
    }

    /// <summary>The synced folder's state, as Administration › Backups shows it.</summary>
    internal static async Task<SyncedBackupStatusDto> StatusAsync(HospitalDbContext db, PlatformOptions options, DataDirectories directories, DateTimeOffset now,
        CancellationToken ct)
    {
        var target = BackupSecondary.Of(options.Backup, directories);
        var retention = BackupSecondary.RetentionOf(options.Backup);
        var evidence = await SystemHealthSyncedBackups.EvidenceAsync(db, now, ct);
        var cloud = new SyncedCloudDto(BackupCloudCheck.IsConfigured(options), options.Backup.SyncedFolder.CloudPath, evidence.Newest?.BackupId,
            evidence.Newest?.CloudConfirmedAt, evidence.Newest?.CloudCheckedAt, evidence.Newest?.CloudProblem);
        if (target is not { IsSynced: true })
        {
            return new SyncedBackupStatusDto(null, null, retention.DailyKept, retention.WeeklyKept, retention.MonthlyKept, null, cloud, evidence.Witnesses, []);
        }

        // The manifest as the server that writes it has it; another server of the hospital (SCAL-01) shows none.
        SyncedManifestDto? latest = null;
        if (BackupSetManifests.ReadLatest(BackupSetManifests.LatestPath(target)) is { } pointer
            && BackupSetManifests.FullPath(target.Root, pointer.Manifest) is { } path && BackupSetManifests.Read(path) is { } manifest)
        {
            latest = new SyncedManifestDto(manifest.BackupId, manifest.WrittenAt, pointer.ManifestSha256, manifest.FileCount, manifest.Bytes, manifest.Documents);
        }

        var zone = PlatformServiceCollectionExtensions.ResolveTimeZone(options.TimeZone);
        return new SyncedBackupStatusDto(target.Root, target.StagingDirectory, retention.DailyKept, retention.WeeklyKept, retention.MonthlyKept, latest, cloud, evidence.Witnesses,
            SystemHealthSyncedBackups.Warnings(options, evidence, now, zone));
    }
}
