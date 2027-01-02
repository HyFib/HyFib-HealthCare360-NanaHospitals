using System.Globalization;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>
/// How the copy to OneDrive has gone on this server (<see cref="DocumentCopier"/>): since when it fails and why, and when
/// OneDrive was last reached. A copy that fails for the document's own sake (its file missing) is not a failure of the
/// copy: the document says so itself.
/// </summary>
internal sealed class DocumentCopyHealth(TimeProvider time)
{
    /// <summary>How often the background copy, with nothing to copy, checks that OneDrive still takes HC360's copies.</summary>
    public static readonly TimeSpan ProbeEvery = TimeSpan.FromHours(1);

    /// <summary>How often the background copy reads what the standbys say of their documents folders.</summary>
    public static readonly TimeSpan StandbyLookEvery = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long after a copy found OneDrive out of reach the saves leave their documents to the background copy rather
    /// than wait for them (<see cref="SaveMayCopy"/>); the first save after that tries again.
    /// </summary>
    public static readonly TimeSpan SavesWaitAgainAfter = TimeSpan.FromSeconds(30);

    private readonly Lock _lock = new();
    private Failing? _failing;
    private DateTimeOffset? _reached;
    private DateTimeOffset? _lastTried;
    private IReadOnlyList<DocumentMirrorStatus>? _standbys;
    private DateTimeOffset? _standbysAt;
    private DateTimeOffset? _noUploadSince;
    private DocumentSizes? _sizes;
    private DateTimeOffset? _sizesAt;

    /// <summary>Copies fail since <see cref="Since"/>, the last for <see cref="Error"/>.</summary>
    internal sealed record Failing(DateTimeOffset Since, OneDriveFailure Failure, string Error);

    public Failing? Current
    {
        get
        {
            lock (_lock)
            {
                return _failing;
            }
        }
    }

    /// <summary>OneDrive took a copy, or answered a check: the copy works.</summary>
    public void Reached()
    {
        lock (_lock)
        {
            _reached = time.GetUtcNow();
            _failing = null;
            _lastTried = null;
        }
    }

    /// <summary>A copy, or a check, failed for <paramref name="failure"/>: failing since the first such, until one goes.</summary>
    public void Failed(OneDriveFailure failure, string error)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            _failing = new Failing(_failing?.Since ?? now, failure, error);
            _lastTried = now;
        }
    }

    /// <summary>
    /// Whether a save should copy its document now, and wait for it, rather than leave it to the background copy at once.
    /// Not while the last copy or check found OneDrive out of reach (the internet down, Microsoft Graph not answering) less
    /// than <see cref="SavesWaitAgainAfter"/> ago: each save would wait out its whole budget for nothing, and a save of
    /// several documents as many times over, inside its transaction. Once that long has passed, one save tries again, and
    /// the others leave theirs to the background copy for as long again, until it is known how that one went.
    /// </summary>
    public bool SaveMayCopy()
    {
        lock (_lock)
        {
            if (_failing is not { Failure: OneDriveFailure.Unreachable } || _lastTried is not { } tried)
            {
                return true;
            }

            var now = time.GetUtcNow();
            if (now - tried < SavesWaitAgainAfter)
            {
                return false;
            }

            _lastTried = now;
            return true;
        }
    }

    /// <summary>What the standbys said of their documents folders when last read; null before the first read.</summary>
    public IReadOnlyList<DocumentMirrorStatus>? Standbys
    {
        get
        {
            lock (_lock)
            {
                return _standbys;
            }
        }
    }

    public void SawStandbys(IReadOnlyList<DocumentMirrorStatus> statuses)
    {
        lock (_lock)
        {
            (_standbys, _standbysAt) = (statuses, time.GetUtcNow());
        }
    }

    /// <summary>
    /// Since when the OneDrive app has uploaded none of the documents that wait for it, as far as this server saw: since the
    /// last it did, or since they were first seen to wait. Null while none wait.
    /// </summary>
    public DateTimeOffset? NoUploadSince
    {
        get
        {
            lock (_lock)
            {
                return _noUploadSince;
            }
        }
    }

    /// <summary>A look at the OneDrive app's folder: how many documents it had uploaded since the last, and whether any still wait.</summary>
    public void SawUploads(int uploaded, bool anyWait)
    {
        lock (_lock)
        {
            if (!anyWait)
            {
                _noUploadSince = null;
            }
            else if (uploaded > 0 || _noUploadSince is null)
            {
                _noUploadSince = time.GetUtcNow();
            }
        }
    }

    /// <summary>What HC360's documents take, when last added up; null before.</summary>
    public DocumentSizes? Sizes
    {
        get
        {
            lock (_lock)
            {
                return _sizes;
            }
        }
    }

    public void SawSizes(DocumentSizes sizes)
    {
        lock (_lock)
        {
            (_sizes, _sizesAt) = (sizes, time.GetUtcNow());
        }
    }

    public bool DueForSizes()
    {
        lock (_lock)
        {
            return _sizesAt is not { } at || time.GetUtcNow() - at >= SyncedFolderStorage.LookEvery;
        }
    }

    public bool DueForStandbyLook()
    {
        lock (_lock)
        {
            return _standbysAt is not { } at || time.GetUtcNow() - at >= StandbyLookEvery;
        }
    }

    /// <summary>Whether to check OneDrive now, with nothing to copy: while copies fail, and hourly while they go.</summary>
    public bool DueForProbe()
    {
        lock (_lock)
        {
            return _failing is not null || _reached is not { } reached || time.GetUtcNow() - reached >= ProbeEvery;
        }
    }
}

/// <summary>The documents whose copy is not confirmed: all of them, those never tried, and those tried three times and more.</summary>
internal sealed record DocumentCopyCounts(int Waiting, int NotYetTried, int Stuck, string? StuckError)
{
    public static readonly DocumentCopyCounts None = new(0, 0, 0, null);
}

/// <summary>
/// The documents OneDrive does not hold, with the copies going through the OneDrive app's folder: all of them, those saved
/// more than half an hour ago, and those HC360 could not put in the folder in three tries and more.
/// </summary>
internal sealed record SyncedCopyCounts(int Waiting, int Late, int Stuck, string? StuckError)
{
    public static readonly SyncedCopyCounts None = new(0, 0, 0, null);
}

/// <summary>
/// System health's warnings for the copy of every document to OneDrive (gap review D2):
/// <list type="bullet">
/// <item><c>documents.copy_failing</c>, critical, which pages IT on-call: copies have failed for ten minutes with
/// documents waiting (the internet down, the hospital's decision of 1 December 2026: saving goes on, with a critical
/// alert), or for a reason that needs IT even with none waiting (the sign-in, the folder's access, a full drive), so that
/// it is put right before a document needs the copy;</item>
/// <item><c>documents.copy_stuck</c>: documents tried three times and more for their own reason;</item>
/// <item><c>documents.copy_backlog</c>: documents saved before the copy was set up, still being copied;</item>
/// <item><c>documents.copy_certificate</c>: the certificate HC360 signs in with expires within 30 days (critical once
/// expired, or missing);</item>
/// <item><c>documents.onedrive_not_uploading</c>, critical, with the copies going through the OneDrive app's folder
/// (<see cref="SyncedDocumentFolder"/>): documents wait there, and the app has uploaded none for half an hour;</item>
/// <item><c>documents.onedrive_storage_low</c>: HC360's documents fill the account's storage (critical when full or nearly);</item>
/// <item><c>documents.copy_off</c>: a live server whose documents are not copied at all;</item>
/// <item><c>documents.standby_unfilled</c> and <c>documents.standby_behind</c>: the standby streams the database but
/// does not fill its documents folder from OneDrive, or has not for 15 minutes, or could not fetch some.</item>
/// </list>
/// </summary>
internal sealed class DocumentCopyWarnings(
    HospitalDbContext db,
    DocumentCopier copier,
    DocumentCopyHealth health,
    IDocumentCopyCertificate certificate,
    IOptions<PlatformOptions> options,
    StandbyMode standbyMode,
    TimeProvider time) : IHealthWarningSource
{
    public const string FailingCode = "documents.copy_failing";
    public const string StuckCode = "documents.copy_stuck";
    public const string BacklogCode = "documents.copy_backlog";
    public const string CertificateCode = "documents.copy_certificate";
    public const string OffCode = "documents.copy_off";
    public const string NotUploadingCode = "documents.onedrive_not_uploading";
    public const string StorageLowCode = "documents.onedrive_storage_low";
    public const string StandbyUnfilledCode = "documents.standby_unfilled";
    public const string StandbyBehindCode = "documents.standby_behind";

    /// <summary>How long a standby may go without filling its documents folder before System health says so.</summary>
    public static readonly TimeSpan StandbyBehindAfter = TimeSpan.FromMinutes(15);

    /// <summary>How long copies may fail, a document waiting, before IT on-call is paged.</summary>
    public static readonly TimeSpan FailingFor = TimeSpan.FromMinutes(10);

    /// <summary>How long before the certificate expires System health says so.</summary>
    public static readonly TimeSpan CertificateWarnsFor = TimeSpan.FromDays(30);

    /// <summary>How long the OneDrive app may upload none of the documents that wait for it before IT on-call is paged.</summary>
    public static readonly TimeSpan NotUploadingFor = TimeSpan.FromMinutes(30);

    /// <summary>The tries after which a document that still has no copy is named.</summary>
    public const int StuckAfter = 3;

    public async Task<IReadOnlyList<HealthWarning>> WarningsAsync(CancellationToken cancellationToken)
    {
        if (!copier.Enabled)
        {
            return options.Value.AllowsSimulators
                ? []
                : [new HealthWarning(OffCode, "warning",
                    "Documents saved since the last nightly backup are on this server alone: copying each to the hospital's OneDrive folder " +
                    "(HealthCare360:DocumentCopy) is not set up, and the standby has no documents. Run Enable-HC360DocumentCopy.ps1 " +
                    "(DEPLOYMENT.md, \"Documents in OneDrive\").")];
        }

        if (copier.IsSynced)
        {
            var copy = options.Value.DocumentCopy;
            var at = time.GetUtcNow();
            var warnings = new List<HealthWarning>(
                SyncedWarnings(await CountSyncedAsync(at, cancellationToken), health.Current, health.NoUploadSince, copy.SyncedFolder!.Trim(), at));
            if (SyncedFolderStorage.Warning(health.Sizes, copy.SyncedStorageGb) is { } fills)
            {
                warnings.Add(fills);
            }

            if (standbyMode.State?.Streaming == true)
            {
                warnings.Add(SyncedStandbyWarning);
            }

            return warnings;
        }

        var counts = await CountAsync(cancellationToken);
        (DateTimeOffset NotAfter, string Thumbprint)? held = null;
        string? missing = null;
        try
        {
            var signer = certificate.Get();
            held = (new DateTimeOffset(signer.NotAfter.ToUniversalTime(), TimeSpan.Zero), signer.Thumbprint);
        }
        catch (Exception e) when (e is InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            missing = e.Message;
        }

        var now = time.GetUtcNow();
        return [.. Warnings(counts, health.Current, held, missing, now), .. StandbyWarnings(health.Standbys, standbyMode.State?.Streaming == true, now)];
    }

    /// <summary>
    /// What the standbys say of their documents folders (<paramref name="statuses"/>, null before the first read), with a
    /// standby streaming the database or not, at <paramref name="now"/>.
    /// </summary>
    internal static IReadOnlyList<HealthWarning> StandbyWarnings(IReadOnlyList<DocumentMirrorStatus>? statuses, bool standbyStreams, DateTimeOffset now)
    {
        if (statuses is null)
        {
            return [];
        }

        if (statuses.Count == 0)
        {
            return standbyStreams
                ? [new HealthWarning(StandbyUnfilledCode, "warning",
                    "The standby streams the database, but does not fill its documents folder from OneDrive: a failover would find the documents " +
                    "saved since the last backup in OneDrive, not on it. Run Enable-HC360DocumentCopy.ps1 -Standby on the standby.")]
                : [];
        }

        var warnings = new List<HealthWarning>();
        foreach (var status in statuses.OrderBy(s => s.Server, StringComparer.OrdinalIgnoreCase))
        {
            if (now - status.At > StandbyBehindAfter)
            {
                warnings.Add(new HealthWarning(StandbyBehindCode, "warning",
                    $"The standby {status.Server} last filled its documents folder from OneDrive {SystemHealthService.Since(status.At, now)}: a failover now " +
                    "would find the documents saved since in OneDrive, not on it. Check its scheduled task \"HC360 documents from OneDrive\" " +
                    $"(Task Scheduler › HyFib). If {status.Server} is no longer the standby, delete {DocumentMirror.StatusPath(status.Server)} in the OneDrive folder."));
            }
            else if (status.Failed > 0)
            {
                warnings.Add(new HealthWarning(StandbyBehindCode, "warning",
                    $"The standby {status.Server} could not fetch {status.Failed} document(s) from OneDrive ({status.Error}): it tries again every minute."));
            }
        }

        return warnings;
    }

    /// <summary>A standby is not filled from the OneDrive app's folder, which is on the primary.</summary>
    private static HealthWarning SyncedStandbyWarning => new(StandbyUnfilledCode, "warning",
        "The standby streams the database, but nothing fills its documents folder while the copies go through the OneDrive app's folder: after a failover, " +
        "put the documents on it from OneDrive before HC360 starts there (DEPLOYMENT.md, \"Documents in a personal OneDrive\").");

    /// <summary>
    /// The warnings for copies through the OneDrive app's folder (<paramref name="folder"/>): HC360 cannot put them there
    /// (<paramref name="failing"/>), or can, and the app uploads none (<paramref name="noUploadSince"/>), or is behind.
    /// </summary>
    internal static IReadOnlyList<HealthWarning> SyncedWarnings(
        SyncedCopyCounts counts, DocumentCopyHealth.Failing? failing, DateTimeOffset? noUploadSince, string folder, DateTimeOffset now)
    {
        var warnings = new List<HealthWarning>();
        if (failing is { } failed && now - failed.Since >= FailingFor)
        {
            var alone = counts.Waiting > 0 ? $"{counts.Waiting} document(s) are on this server alone" : "The next document saved would be on this server alone";
            warnings.Add(new HealthWarning(FailingCode, "critical",
                $"{alone}: HC360 has not been able to use the OneDrive app's folder since {SystemHealthService.Since(failed.Since, now)}. ({failed.Error}) {SyncedAdvice(failed.Failure)} Saving goes on meanwhile."));
            return warnings;
        }

        if (counts.Waiting > 0 && noUploadSince is { } since && now - since >= NotUploadingFor)
        {
            warnings.Add(new HealthWarning(NotUploadingCode, "critical",
                $"{counts.Waiting} document(s) are on this server alone: the OneDrive app has uploaded none of them since {SystemHealthService.Since(since, now)}. They are in {folder}. " +
                "On this server, sign in to the Windows account OneDrive is set up in and look at OneDrive's icon beside the clock: it says whether it is signed out, paused, " +
                "full or without internet. OneDrive uploads only while that Windows account is signed in. Saving goes on meanwhile, and OneDrive uploads what waits once it can."));
        }
        else if (counts.Late > 0)
        {
            warnings.Add(new HealthWarning(BacklogCode, "warning",
                $"{counts.Late} document(s) saved more than half an hour ago are not in OneDrive yet: the OneDrive app is still uploading. Meanwhile they are on this server and in its backups alone."));
        }

        if (counts.Stuck > 0)
        {
            warnings.Add(new HealthWarning(StuckCode, "warning",
                string.Create(CultureInfo.InvariantCulture,
                    $"{counts.Stuck} document(s) are on this server alone: each could not be put in the OneDrive app's folder in {StuckAfter} tries or more, the latest because: {counts.StuckError} HC360 keeps trying.")));
        }

        return warnings;
    }

    /// <summary>The warnings for what the database and this server know of the copy, at <paramref name="now"/>.</summary>
    internal static IReadOnlyList<HealthWarning> Warnings(
        DocumentCopyCounts counts, DocumentCopyHealth.Failing? failing, (DateTimeOffset NotAfter, string Thumbprint)? certificate, string? certificateProblem,
        DateTimeOffset now)
    {
        var warnings = new List<HealthWarning>();
        if (failing is { } failed && now - failed.Since >= FailingFor && (counts.Waiting > 0 || failed.Failure is not OneDriveFailure.Unreachable))
        {
            var since = SystemHealthService.Since(failed.Since, now);
            var what = counts.Waiting > 0
                ? $"{counts.Waiting} document(s) are on this server alone: copying them to OneDrive has failed since {since}"
                : $"Copying documents to OneDrive has failed since {since}, so the next document saved would be on this server alone";
            warnings.Add(new HealthWarning(FailingCode, "critical", $"{what} ({failed.Error}) {Advice(failed.Failure)}"));
        }
        else if (counts.Stuck > 0)
        {
            warnings.Add(new HealthWarning(StuckCode, "warning",
                string.Create(CultureInfo.InvariantCulture,
                    $"{counts.Stuck} document(s) are on this server alone: each could not be copied to OneDrive in {StuckAfter} tries or more, the latest because: {counts.StuckError} HC360 keeps trying.")));
        }

        if (counts.NotYetTried > 0 && failing is null)
        {
            warnings.Add(new HealthWarning(BacklogCode, "warning",
                $"{counts.NotYetTried} document(s) saved before the copy to OneDrive was set up are not copied yet: HC360 copies them in the background, " +
                "the newest first. Meanwhile they are in the nightly backups alone."));
        }

        if (certificateProblem is not null)
        {
            warnings.Add(new HealthWarning(CertificateCode, "critical", $"HC360 cannot sign in to Microsoft 365 to copy documents: {certificateProblem}"));
        }
        else if (certificate is { } held && held.NotAfter - now <= CertificateWarnsFor)
        {
            var expired = held.NotAfter <= now;
            var on = held.NotAfter.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
            warnings.Add(new HealthWarning(CertificateCode, expired ? "critical" : "warning",
                $"The certificate HC360 signs in to Microsoft 365 with ({held.Thumbprint}) {(expired ? "expired" : "expires")} on {on}: " +
                $"{(expired ? "documents are no longer copied to OneDrive. " : string.Empty)}Run Enable-HC360DocumentCopy.ps1 -NewCertificate on this server, " +
                "and upload the certificate it writes to the app registration."));
        }

        return warnings;
    }

    private async Task<DocumentCopyCounts> CountAsync(CancellationToken ct)
    {
        var waiting = Documents().Where(f => f.CopiedAt == null);
        var all = await waiting.CountAsync(ct);
        if (all == 0)
        {
            return DocumentCopyCounts.None;
        }

        var notYetTried = await waiting.CountAsync(f => f.CopyAttempts == 0, ct);
        var stuck = waiting.Where(f => f.CopyAttempts >= StuckAfter);
        var stuckCount = await stuck.CountAsync(ct);
        var stuckError = stuckCount == 0
            ? null
            : await stuck.OrderByDescending(f => f.CreatedAt).Select(f => f.CopyError).FirstOrDefaultAsync(ct);
        return new DocumentCopyCounts(all, notYetTried, stuckCount, stuckError);
    }

    private async Task<SyncedCopyCounts> CountSyncedAsync(DateTimeOffset now, CancellationToken ct)
    {
        var waiting = Documents().Where(f => f.CopiedAt == null);
        var all = await waiting.CountAsync(ct);
        if (all == 0)
        {
            return SyncedCopyCounts.None;
        }

        var late = now - NotUploadingFor;
        var stuck = waiting.Where(f => f.CopyHash == null && f.CopyAttempts >= StuckAfter);
        return new SyncedCopyCounts(
            all,
            await waiting.CountAsync(f => f.CreatedAt < late && f.CopyAttempts < StuckAfter, ct),
            await stuck.CountAsync(ct),
            await stuck.OrderByDescending(f => f.CreatedAt).Select(f => f.CopyError).FirstOrDefaultAsync(ct));
    }

    private IQueryable<StoredFile> Documents() =>
        db.Set<StoredFile>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter, HospitalDbContext.FacilityFilter]).AsNoTracking();

    /// <summary>What to do about the OneDrive app's folder when HC360 cannot use it for <paramref name="failure"/>.</summary>
    private static string SyncedAdvice(OneDriveFailure failure) => failure switch
    {
        OneDriveFailure.NotFound =>
            "Sign in to the Windows account OneDrive is set up in, see that the folder is there, or run Enable-HC360DocumentCopy.ps1 -SyncedFolder with the one to use.",
        OneDriveFailure.Credentials =>
            "OneDrive was signed out, or its folder was moved: sign in to the Windows account it was set up in, sign in to OneDrive there again with the same folder, " +
            "or run Enable-HC360DocumentCopy.ps1 -SyncedFolder with the one to use.",
        OneDriveFailure.Refused =>
            "HC360's Windows account may not write there: run Enable-HC360DocumentCopy.ps1 again on this server, which lets it.",
        OneDriveFailure.Full => "The disk the folder is on is full: free space on it.",
        _ => "HC360's log says more.",
    };

    private static string Advice(OneDriveFailure failure) => failure switch
    {
        OneDriveFailure.Unreachable =>
            "HC360 copies them once Microsoft 365 can be reached: check the server's internet connection. Saving goes on meanwhile.",
        OneDriveFailure.Credentials =>
            "HC360 cannot sign in to Microsoft 365 with this server's certificate: run Enable-HC360DocumentCopy.ps1 again on this server, and check that the app registration still has its certificate.",
        OneDriveFailure.Refused =>
            "Microsoft 365 does not let the app registration into the OneDrive: have the Microsoft 365 administrator give it the OneDrive again (DEPLOYMENT.md, \"Documents in OneDrive\").",
        OneDriveFailure.Full =>
            "The OneDrive is full: have the Microsoft 365 administrator give the account more storage.",
        OneDriveFailure.NotFound =>
            "The OneDrive (HealthCare360:DocumentCopy:DriveId) is not there: run Enable-HC360DocumentCopy.ps1 again, naming the account's drive.",
        _ => "HC360's log names each document.",
    };
}
