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
    private OneDriveSpaceLook? _space;
    private DateTimeOffset? _spaceAt;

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

    /// <summary>When OneDrive last took a copy, or answered a check, since HC360 started; null before the first.</summary>
    public DateTimeOffset? ReachedAt
    {
        get
        {
            lock (_lock)
            {
                return _reached;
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

    /// <summary>The personal OneDrive's storage when last looked at; null before the first look.</summary>
    public OneDriveSpaceLook? Space
    {
        get
        {
            lock (_lock)
            {
                return _space;
            }
        }
    }

    /// <summary>
    /// The storage was looked at: <paramref name="look"/>, or null when OneDrive could not be asked, which leaves what was
    /// last seen.
    /// </summary>
    public void SawSpace(OneDriveSpaceLook? look)
    {
        lock (_lock)
        {
            (_space, _spaceAt) = (look ?? _space, time.GetUtcNow());
        }
    }

    /// <summary>Another account, or none: what was seen of the last one's storage no longer counts.</summary>
    public void ForgetSpace()
    {
        lock (_lock)
        {
            (_space, _spaceAt) = (null, null);
        }
    }

    public bool DueForSpaceLook()
    {
        lock (_lock)
        {
            return _spaceAt is not { } at || time.GetUtcNow() - at >= PersonalOneDriveSpace.LookEvery;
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
/// <item><c>documents.onedrive_disconnected</c>, in place of the certificate's when the copies go to a personal account's
/// OneDrive: critical once its connection has ended, so that an administrator makes it again; a warning before the first;</item>
/// <item><c>documents.onedrive_sign_in_due</c>: nobody has signed in to that account here for eleven months, and Microsoft
/// closes a OneDrive nobody has signed in to for a year;</item>
/// <item><c>documents.onedrive_space_low</c>: that account's storage fills (critical when it is full or nearly), and
/// <c>documents.onedrive_space_unknown</c>, when Microsoft does not say how much is left;</item>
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
    TimeProvider time,
    PersonalOneDriveConnection? personal = null) : IHealthWarningSource
{
    public const string FailingCode = "documents.copy_failing";
    public const string StuckCode = "documents.copy_stuck";
    public const string BacklogCode = "documents.copy_backlog";
    public const string CertificateCode = "documents.copy_certificate";
    public const string OffCode = "documents.copy_off";
    public const string DisconnectedCode = "documents.onedrive_disconnected";
    public const string SignInDueCode = "documents.onedrive_sign_in_due";
    public const string SpaceLowCode = "documents.onedrive_space_low";
    public const string SpaceUnknownCode = "documents.onedrive_space_unknown";
    public const string StandbyUnfilledCode = "documents.standby_unfilled";
    public const string StandbyBehindCode = "documents.standby_behind";

    /// <summary>How long a standby may go without filling its documents folder before System health says so.</summary>
    public static readonly TimeSpan StandbyBehindAfter = TimeSpan.FromMinutes(15);

    /// <summary>How long copies may fail, a document waiting, before IT on-call is paged.</summary>
    public static readonly TimeSpan FailingFor = TimeSpan.FromMinutes(10);

    /// <summary>How long before the certificate expires System health says so.</summary>
    public static readonly TimeSpan CertificateWarnsFor = TimeSpan.FromDays(30);

    /// <summary>
    /// How long after a personal account was last connected System health asks for a new sign-in. Microsoft closes a OneDrive
    /// nobody has signed in to for a year (Microsoft Services Agreement, section 4), and HC360's own copying may not count.
    /// </summary>
    public static readonly TimeSpan SignInDueAfter = TimeSpan.FromDays(330);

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

        var counts = await CountAsync(cancellationToken);
        if (options.Value.DocumentCopy.IsPersonal && personal is not null)
        {
            var (account, ended) = await personal.AccountAsync(cancellationToken);
            var at = time.GetUtcNow();
            return [.. PersonalWarnings(counts, health.Current, account, ended, at, health.Space), .. StandbyWarnings(health.Standbys, standbyMode.State?.Streaming == true, at, personal: true)];
        }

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
    /// standby streaming the database or not, at <paramref name="now"/>. A personal account's OneDrive fills no standby.
    /// </summary>
    internal static IReadOnlyList<HealthWarning> StandbyWarnings(
        IReadOnlyList<DocumentMirrorStatus>? statuses, bool standbyStreams, DateTimeOffset now, bool personal = false)
    {
        if (personal)
        {
            return standbyStreams
                ? [new HealthWarning(StandbyUnfilledCode, "warning",
                    "The standby streams the database, but a personal account's OneDrive does not fill its documents folder: after a failover, run " +
                    "\"HyFib.HealthCare360.Server.exe documents mirror\" on it before HC360 starts there, to fetch the documents from OneDrive.")]
                : [];
        }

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

    /// <summary>
    /// The warnings for copies to a personal account's OneDrive: not connected, or no longer (<paramref name="ended"/> says
    /// why), which says it all; else how the copies go, whether its storage fills (<paramref name="space"/>), and a sign-in
    /// due before Microsoft closes an account nobody uses.
    /// </summary>
    internal static IReadOnlyList<HealthWarning> PersonalWarnings(
        DocumentCopyCounts counts, DocumentCopyHealth.Failing? failing, PersonalOneDriveAccount? account, string? ended, DateTimeOffset now,
        OneDriveSpaceLook? space = null)
    {
        const string Where = "Administration › Backups › Documents in OneDrive";
        if (ended is not null || account is not { Connected: true })
        {
            var alone = counts.Waiting > 0 ? $"{counts.Waiting} document(s) are on this server alone" : "the next document saved would be on this server alone";
            return
            [
                ended is not null
                    ? new HealthWarning(DisconnectedCode, "critical",
                        $"HC360's connection to the personal OneDrive has ended, so {alone}. ({ended}) An administrator connects it again in {Where}. Saving goes on meanwhile.")
                    : new HealthWarning(DisconnectedCode, "warning",
                        $"HC360 is not connected to the personal OneDrive it is set up to copy documents to, so {alone}. An administrator connects it in {Where}. Saving goes on meanwhile."),
            ];
        }

        var warnings = new List<HealthWarning>(Warnings(counts, failing, certificate: null, certificateProblem: null, now, personal: true));
        var saidAlready = failing?.Failure is OneDriveFailure.Full && warnings.Exists(w => w.Code == FailingCode);
        if (!saidAlready && PersonalOneDriveSpace.Warning(space, failing) is { } fills)
        {
            warnings.Add(fills);
        }

        if (now - account.ConnectedAt >= SignInDueAfter)
        {
            warnings.Add(new HealthWarning(SignInDueCode, "warning",
                $"The personal OneDrive was last connected on {account.ConnectedAt.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}. Microsoft closes a OneDrive nobody has signed in to " +
                $"for a year, with what is in it: sign in to it at onedrive.com, then connect it again in {Where}."));
        }

        return warnings;
    }

    /// <summary>The warnings for what the database and this server know of the copy, at <paramref name="now"/>.</summary>
    internal static IReadOnlyList<HealthWarning> Warnings(
        DocumentCopyCounts counts, DocumentCopyHealth.Failing? failing, (DateTimeOffset NotAfter, string Thumbprint)? certificate, string? certificateProblem,
        DateTimeOffset now, bool personal = false)
    {
        var warnings = new List<HealthWarning>();
        if (failing is { } failed && now - failed.Since >= FailingFor && (counts.Waiting > 0 || failed.Failure is not OneDriveFailure.Unreachable))
        {
            var since = SystemHealthService.Since(failed.Since, now);
            var what = counts.Waiting > 0
                ? $"{counts.Waiting} document(s) are on this server alone: copying them to OneDrive has failed since {since}"
                : $"Copying documents to OneDrive has failed since {since}, so the next document saved would be on this server alone";
            warnings.Add(new HealthWarning(FailingCode, "critical", $"{what} ({failed.Error}) {(personal ? PersonalAdvice(failed.Failure) : Advice(failed.Failure))}"));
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

    private IQueryable<StoredFile> Documents() =>
        db.Set<StoredFile>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter, HospitalDbContext.FacilityFilter]).AsNoTracking();

    /// <summary>What an administrator does about a copy to a personal account's OneDrive that failed for <paramref name="failure"/>.</summary>
    internal static string PersonalAdvice(OneDriveFailure failure) => failure switch
    {
        OneDriveFailure.Unreachable =>
            "HC360 copies them once OneDrive can be reached: check the server's internet connection. Saving goes on meanwhile.",
        OneDriveFailure.Full =>
            "The personal OneDrive is full: free space in it, or give the account more storage. HC360 then copies what waits by itself, with nothing to connect again. " +
            "Microsoft may delete what is in an account left over its storage for months.",
        OneDriveFailure.Refused =>
            "Microsoft does not let HC360 into its own folder there. Newly made connections are refused at times by a fault of Microsoft's own: " +
            "DEPLOYMENT.md, \"Documents in a personal OneDrive\", says what to do. Saving goes on meanwhile.",
        OneDriveFailure.Credentials or OneDriveFailure.NotFound =>
            "Sign in to the account at onedrive.com to see whether it is open, then connect it again in Administration › Backups › Documents in OneDrive.",
        _ => Advice(failure),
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
