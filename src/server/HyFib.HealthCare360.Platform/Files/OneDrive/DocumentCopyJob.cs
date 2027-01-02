using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.WindowsInterop;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>One round of the background copy: the documents copied, and why it stopped early, if it did.</summary>
internal sealed record DocumentCopyRun(int Copied, int Failed, OneDriveFailure? StoppedBy);

/// <summary>
/// Copies to the OneDrive folder, in the background, the documents whose copy is not confirmed (gap review D2): those a
/// save could not copy in time (the internet down, OneDrive slow or refusing), those re-encrypted since their copy (a key
/// rotation), and, once the copy is first set up, every document saved before. The newest first: a document older than
/// the last nightly backup is in it too, and one saved since is on this server alone. Every 30 seconds, and at once when
/// a save could not copy its document; a round stops at the first failure that is not the document's own, as the rest
/// would fail the same way; the rounds after one that would pass by itself (the internet) wait longer each time, up to
/// five minutes, and those after one that needs IT, five minutes. On the node that runs the jobs. Its writes are bookkeeping (<see cref="HospitalDbContext.CommitLocally"/>):
/// documents are copied while saving is paused for the standby too, which is when the copy matters most.
/// With the copies going through the OneDrive app's folder (<see cref="SyncedDocumentFolder"/>), it puts there those a save
/// could not, and dates each copy once Windows says that OneDrive holds it (<see cref="ConfirmUploadsAsync"/>).
/// </summary>
internal sealed class DocumentCopyJob(
    IServiceScopeFactory scopes,
    DocumentCopier copier,
    DocumentCopySignal signal,
    DocumentCopyHealth health,
    DocumentMirror mirror,
    SyncedDocumentFolder synced,
    DocumentCopyTarget target,
    DataDirectories directories,
    IOptions<PlatformOptions> options,
    JobHeartbeats heartbeats,
    TimeProvider time,
    ILogger<DocumentCopyJob> logger) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(5);

    /// <summary>Documents read per round, newest first.</summary>
    internal const int Batch = 50;

    /// <summary>Documents waiting in the OneDrive app's folder that are looked at per round: a look reads no content.</summary>
    internal const int ConfirmBatch = 1000;

    /// <summary>The last document looked at in the OneDrive app's folder; the next round goes on after it, and round again.</summary>
    private Guid _lookedAt = Guid.Empty;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunsJobs || !copier.Enabled)
        {
            return;
        }

        heartbeats.Expect(nameof(DocumentCopyJob), LongestWait);
        var wait = Every;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var run = await RunOnceAsync(stoppingToken);
                wait = run.StoppedBy switch
                {
                    // The internet, or a busy Graph: longer each time, up to five minutes.
                    OneDriveFailure.Unreachable => TimeSpan.FromTicks(Math.Min(LongestWait.Ticks, Math.Max(Every.Ticks, wait.Ticks * 2))),
                    null when run.Copied == Batch => TimeSpan.Zero,
                    null => Every,
                    // Needs IT (the sign-in, the folder's access, a full drive): every five minutes until put right.
                    _ => LongestWait,
                };
                heartbeats.Beat(nameof(DocumentCopyJob));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "The background copy of documents to OneDrive failed; it is tried again");
                wait = Every;
            }

            if (wait > TimeSpan.Zero)
            {
                await signal.WaitAsync(wait, stoppingToken);
            }
        }
    }

    /// <summary>One round: up to <see cref="Batch"/> documents whose copy is not confirmed, newest first.</summary>
    internal async Task<DocumentCopyRun> RunOnceAsync(CancellationToken ct)
    {
        // Every five minutes, what the standbys say of their documents folders, for System health.
        if (!copier.IsSynced && health.DueForStandbyLook())
        {
            try
            {
                health.SawStandbys(await mirror.StatusesAsync(Environment.MachineName, ct));
            }
            catch (OneDriveException e)
            {
                logger.LogInformation("What the standbys say of their documents folders could not be read: {Error}", e.Message);
            }
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        using var bookkeeping = db.CommitLocally();
        try
        {
            await target.CopyAgainWhenItChangedAsync(db, ct);
        }
        catch (OneDriveException e)
        {
            health.Failed(e.Failure, e.Message);
            return new DocumentCopyRun(0, 0, e.Failure);
        }

        var run = await CopyDueAsync(db, ct);
        if (copier.IsSynced)
        {
            if (run.StoppedBy is null)
            {
                await ConfirmUploadsAsync(db, ct);
            }

            if (health.DueForSizes())
            {
                health.SawSizes(await SizesAsync(db, ct));
            }
        }

        return run;
    }

    /// <summary>Copies up to <see cref="Batch"/> of the documents that have no copy, newest first.</summary>
    private async Task<DocumentCopyRun> CopyDueAsync(HospitalDbContext db, CancellationToken ct)
    {
        // Every document, those of every facility and those deleted (kept for retention) too; the newest first. One tried
        // DocumentCopyWarnings.StuckAfter times and more without a copy (its file missing, say: a failure of its own does
        // not end the round) goes after all the others, the least tried first, so that a batch's worth of them, failing every
        // round, holds back none of the rest, and each is still tried in its turn.
        // Those in the OneDrive app's folder already (they have a hash) only wait for it to upload them.
        var inFolder = copier.IsSynced;
        var due = await Documents(db).AsNoTracking()
            .Where(f => f.CopiedAt == null && (!inFolder || f.CopyHash == null))
            .OrderBy(f => f.CopyAttempts < DocumentCopyWarnings.StuckAfter ? 0 : f.CopyAttempts)
            .ThenByDescending(f => f.CreatedAt)
            .Take(Batch)
            .Select(f => new { f.Id, f.StoragePath, f.EncryptionKeyId })
            .ToListAsync(ct);
        if (due.Count == 0)
        {
            // Nothing to copy: hourly, and while copies fail, a check that OneDrive still takes them.
            if (health.DueForProbe())
            {
                await copier.ProbeAsync(ct);
            }

            return new DocumentCopyRun(0, 0, health.Current?.Failure);
        }

        var (copied, failed) = (0, 0);
        foreach (var file in due)
        {
            // Each document is progress: a first round of large documents over a slow line is no stalled job.
            heartbeats.Beat(nameof(DocumentCopyJob));
            byte[] content;
            try
            {
                content = await File.ReadAllBytesAsync(Path.Combine(directories.Files, file.StoragePath), ct);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                await FailedAsync(db, file.Id, "The document's file is not in HC360's documents folder, so there is nothing to copy: restore it from a backup.", ct);
                failed++;
                continue;
            }

            var result = await copier.CopyAsync(file.StoragePath, content, budget: null, ct);
            if (result.Hash is not null)
            {
                // Only while the content is still what was read: one re-encrypted meanwhile is copied again. One in the OneDrive
                // app's folder is dated once OneDrive holds it.
                DateTimeOffset? copiedAt = result.Copied ? time.GetUtcNow() : null;
                await Documents(db)
                    .Where(f => f.Id == file.Id && f.CopiedAt == null && f.EncryptionKeyId == file.EncryptionKeyId)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(f => f.CopiedAt, copiedAt)
                        .SetProperty(f => f.CopyHash, result.Hash)
                        .SetProperty(f => f.CopyAttempts, 0)
                        .SetProperty(f => f.CopyError, (string?)null), ct);
                copied++;
                continue;
            }

            await FailedAsync(db, file.Id, result.Error!, ct);
            failed++;
            if (result.Failure is not OneDriveFailure.Other)
            {
                // Not this document's own: the rest would fail the same way.
                logger.LogWarning("Documents could not be copied to OneDrive: {Error}", result.Error);
                return new DocumentCopyRun(copied, failed, result.Failure);
            }
        }

        return new DocumentCopyRun(copied, failed, null);
    }

    /// <summary>
    /// Looks at the documents waiting in the OneDrive app's folder, up to <see cref="ConfirmBatch"/> a round: each that Windows
    /// says OneDrive holds is dated as copied, and one that is no longer in the folder is put there again.
    /// </summary>
    private async Task ConfirmUploadsAsync(HospitalDbContext db, CancellationToken ct)
    {
        var waiting = Documents(db).Where(f => f.CopiedAt == null && f.CopyHash != null);
        var look = await waiting.AsNoTracking().Where(f => f.Id > _lookedAt).OrderBy(f => f.Id).Take(ConfirmBatch)
            .Select(f => new { f.Id, f.StoragePath }).ToListAsync(ct);
        _lookedAt = look.Count == ConfirmBatch ? look[^1].Id : Guid.Empty;
        var (uploaded, gone) = (new List<Guid>(), new List<Guid>());
        foreach (var file in look)
        {
            try
            {
                switch (synced.StateOf(DocumentCopier.PathOf(file.StoragePath)))
                {
                    case CloudFileState.InSync:
                        uploaded.Add(file.Id);
                        break;
                    case CloudFileState.NotThere:
                        gone.Add(file.Id);
                        break;
                }
            }
            catch (IOException e)
            {
                logger.LogWarning("Whether OneDrive holds a document could not be seen: {Error}", e.Message);
            }
        }

        if (uploaded.Count > 0)
        {
            var now = time.GetUtcNow();
            await waiting.Where(f => uploaded.Contains(f.Id)).ExecuteUpdateAsync(set => set.SetProperty(f => f.CopiedAt, now), ct);
        }

        if (gone.Count > 0)
        {
            logger.LogWarning("{Count} documents are no longer in the OneDrive app's folder, and OneDrive had not been seen to hold them: they are put there again", gone.Count);
            await waiting.Where(f => gone.Contains(f.Id)).ExecuteUpdateAsync(set => set.SetProperty(f => f.CopyHash, (string?)null), ct);
        }

        health.SawUploads(uploaded.Count, await waiting.AnyAsync(ct));
    }

    /// <summary>What every document takes, deleted ones too, as their copies stay, and those saved in the last week.</summary>
    private async Task<DocumentSizes> SizesAsync(HospitalDbContext db, CancellationToken ct)
    {
        var week = time.GetUtcNow().AddDays(-7);
        var all = await Documents(db).SumAsync(f => (long?)f.SizeBytes, ct) ?? 0;
        var lastWeek = await Documents(db).Where(f => f.CreatedAt >= week).SumAsync(f => (long?)f.SizeBytes, ct) ?? 0;
        return new DocumentSizes(all, lastWeek);
    }

    private static IQueryable<StoredFile> Documents(HospitalDbContext db) =>
        db.Set<StoredFile>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter, HospitalDbContext.FacilityFilter]);

    private static Task FailedAsync(HospitalDbContext db, Guid id, string error, CancellationToken ct) =>
        Documents(db)
            .Where(f => f.Id == id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(f => f.CopyAttempts, f => f.CopyAttempts + 1)
                .SetProperty(f => f.CopyError, error), ct);
}
