using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Persistence;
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
/// </summary>
internal sealed class DocumentCopyJob(
    IServiceScopeFactory scopes,
    DocumentCopier copier,
    DocumentCopySignal signal,
    DocumentCopyHealth health,
    DocumentMirror mirror,
    DataDirectories directories,
    IOptions<PlatformOptions> options,
    JobHeartbeats heartbeats,
    TimeProvider time,
    ILogger<DocumentCopyJob> logger,
    PersonalOneDriveConnection? personal = null) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(5);

    /// <summary>Documents read per round, newest first.</summary>
    internal const int Batch = 50;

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
        if (personal is not null)
        {
            await personal.CopyAgainWhatIsElsewhereAsync(ct);
        }

        // Every five minutes, what the standbys say of their documents folders, for System health.
        if (health.DueForStandbyLook())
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

        // Every quarter of an hour, how much of a personal account's storage is left.
        if (personal is not null && options.Value.DocumentCopy.IsPersonal && health.DueForSpaceLook())
        {
            await personal.LookAtSpaceAsync(ct);
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        using var bookkeeping = db.CommitLocally();

        // Every document, those of every facility and those deleted (kept for retention) too; the newest first. One tried
        // DocumentCopyWarnings.StuckAfter times and more without a copy (its file missing, say: a failure of its own does
        // not end the round) goes after all the others, the least tried first, so that a batch's worth of them, failing every
        // round, holds back none of the rest, and each is still tried in its turn.
        var due = await Documents(db).AsNoTracking()
            .Where(f => f.CopiedAt == null)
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

            // Dated from before it was sent: one that was under way while the copies' OneDrive changed is then made again.
            var copying = time.GetUtcNow();
            var result = await copier.CopyAsync(file.StoragePath, content, budget: null, ct);
            if (result.Copied)
            {
                // Only while the content is still what was read: one re-encrypted meanwhile is copied again.
                await Documents(db)
                    .Where(f => f.Id == file.Id && f.CopiedAt == null && f.EncryptionKeyId == file.EncryptionKeyId)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(f => f.CopiedAt, copying)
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

    private static IQueryable<StoredFile> Documents(HospitalDbContext db) =>
        db.Set<StoredFile>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter, HospitalDbContext.FacilityFilter]);

    private static Task FailedAsync(HospitalDbContext db, Guid id, string error, CancellationToken ct) =>
        Documents(db)
            .Where(f => f.Id == id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(f => f.CopyAttempts, f => f.CopyAttempts + 1)
                .SetProperty(f => f.CopyError, error), ct);
}
