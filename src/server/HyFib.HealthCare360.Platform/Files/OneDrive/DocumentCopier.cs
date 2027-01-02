using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>
/// What became of one copy: the QuickXorHash the copy holds, or why there is none. One in the folder the OneDrive app uploads
/// is not on a second machine until OneDrive holds it (<paramref name="AwaitsUpload"/>).
/// </summary>
internal sealed record DocumentCopyResult(string? Hash, string? Error, OneDriveFailure? Failure, bool AwaitsUpload = false)
{
    public bool Copied => Hash is not null && !AwaitsUpload;
}

/// <summary>
/// Copies stored documents to the OneDrive folder (gap review D2) and checks each copy by the QuickXorHash Microsoft
/// Graph gives back: a new document before its row commits (<see cref="EncryptedFileStore"/>), within
/// <see cref="DocumentCopyOptions.UploadSeconds"/>; those that could not be copied then, and those whose content changed
/// since (a key rotation re-encrypts them), in the background (<see cref="DocumentCopyJob"/>). A document's copy is at
/// <c>files/yyyy/MM/&lt;id&gt;.bin</c> in the folder, as in HC360's documents folder, encrypted with the hospital's keys,
/// which never leave the server: Microsoft holds only what it cannot read. Without Microsoft 365 the copy goes in the folder
/// the OneDrive app uploads instead (<see cref="SyncedDocumentFolder"/>), under the same path, and counts as made once
/// OneDrive holds it, which the background copy sees.
/// </summary>
internal sealed class DocumentCopier(
    OneDriveFolder folder, DocumentCopySignal signal, DocumentCopyHealth health, IOptions<PlatformOptions> options, ILogger<DocumentCopier> logger,
    SyncedDocumentFolder? synced = null)
{
    public const int ErrorLength = 500;

    /// <summary>How long a document that had to go may take to go from OneDrive too.</summary>
    private static readonly TimeSpan DeleteTimeout = TimeSpan.FromSeconds(30);

    public bool Enabled => folder.Enabled || IsSynced;

    /// <summary>The copies go through the OneDrive app's folder on this server.</summary>
    public bool IsSynced => synced is { Enabled: true };

    /// <summary>How long a save waits for its document's copy.</summary>
    public TimeSpan SaveBudget => TimeSpan.FromSeconds(options.Value.DocumentCopy.UploadSeconds);

    /// <summary>Where a document's copy is in the folder.</summary>
    public static string PathOf(string storagePath) => "files/" + storagePath.Replace('\\', '/');

    /// <summary>
    /// Copies <paramref name="encrypted"/>, a document's content as stored at <paramref name="storagePath"/>, and checks
    /// what OneDrive then holds against it. Within <paramref name="budget"/> when one is given: a save's copy, which is not
    /// tried at all while OneDrive was found out of reach moments ago (<see cref="DocumentCopyHealth.SaveMayCopy"/>).
    /// Throws only when <paramref name="ct"/> is cancelled: a copy that fails says why.
    /// </summary>
    public async Task<DocumentCopyResult> CopyAsync(string storagePath, ReadOnlyMemory<byte> encrypted, TimeSpan? budget, CancellationToken ct)
    {
        if (IsSynced)
        {
            return await PlaceAsync(storagePath, encrypted, ct);
        }

        if (budget is not null && !health.SaveMayCopy())
        {
            return new DocumentCopyResult(null,
                "OneDrive could not be reached moments ago, so the save went on without waiting for the copy: it is copied in the background.",
                OneDriveFailure.Unreachable);
        }

        var expected = QuickXorHash.Of(encrypted.Span);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (budget is { } wait)
        {
            limit.CancelAfter(wait);
        }

        try
        {
            var copy = await folder.PutAsync(PathOf(storagePath), encrypted, limit.Token);
            health.Reached();
            if (copy.Size == encrypted.Length && string.Equals(copy.QuickXorHash, expected, StringComparison.Ordinal))
            {
                return new DocumentCopyResult(expected, null, null);
            }

            logger.LogWarning("OneDrive holds {Size} bytes with QuickXorHash {Held} for {Path}, not the {Sent} bytes sent ({Expected})",
                copy.Size, copy.QuickXorHash, storagePath, encrypted.Length, expected);
            return new DocumentCopyResult(null,
                Clip($"OneDrive holds {copy.Size} bytes with QuickXorHash {copy.QuickXorHash ?? "none"}, not the {encrypted.Length} bytes sent ({expected}): it is copied again."),
                OneDriveFailure.Other);
        }
        catch (OneDriveException e)
        {
            // Graph asking HC360 to slow down is no outage: the saves after this one still try their copies.
            if (e.Failure is not OneDriveFailure.Other && !e.Throttled)
            {
                health.Failed(e.Failure, Clip(e.Message));
            }

            return new DocumentCopyResult(null, Clip(e.Message), e.Failure);
        }
        catch (OneDriveThrottledException) when (!ct.IsCancellationRequested)
        {
            return new DocumentCopyResult(null,
                Clip($"Microsoft Graph asked HC360 to slow down, longer than the save could wait ({budget?.TotalSeconds:0} seconds): it is copied in the background."),
                OneDriveFailure.Unreachable);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var error = Clip($"The copy took longer than {budget?.TotalSeconds:0} seconds, so the save went on without it: it is copied in the background.");
            health.Failed(OneDriveFailure.Unreachable, error);
            return new DocumentCopyResult(null, error, OneDriveFailure.Unreachable);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Whatever else went wrong, the save goes on: the document is copied in the background, and the log says why.
            logger.LogError(e, "The copy of {Path} to OneDrive failed for a reason HC360 does not know", storagePath);
            return new DocumentCopyResult(null, Clip($"The copy failed: {e.Message}"), OneDriveFailure.Other);
        }
    }

    /// <summary>
    /// Puts a document's copy in the folder the OneDrive app uploads: on this server's disk, so a save does not wait for the
    /// internet. Whether OneDrive holds it is seen later (<see cref="DocumentCopyJob"/>).
    /// </summary>
    private async Task<DocumentCopyResult> PlaceAsync(string storagePath, ReadOnlyMemory<byte> encrypted, CancellationToken ct)
    {
        try
        {
            await synced!.PutAsync(PathOf(storagePath), encrypted, ct);
            health.Reached();
            return new DocumentCopyResult(QuickXorHash.Of(encrypted.Span), null, null, AwaitsUpload: true);
        }
        catch (OneDriveException e)
        {
            if (e.Failure is not OneDriveFailure.Other)
            {
                health.Failed(e.Failure, Clip(e.Message));
            }

            return new DocumentCopyResult(null, Clip(e.Message), e.Failure);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "The copy of {Path} to the OneDrive folder failed for a reason HC360 does not know", storagePath);
            return new DocumentCopyResult(null, Clip($"The copy failed: {e.Message}"), OneDriveFailure.Other);
        }
    }

    /// <summary>
    /// Checks, with nothing to copy, that OneDrive still takes HC360's copies (the sign-in, the folder's access), so that a
    /// copy that would fail is put right before a document needs it (<see cref="DocumentCopyWarnings"/>).
    /// </summary>
    public async Task ProbeAsync(CancellationToken ct)
    {
        try
        {
            if (IsSynced)
            {
                synced!.Check();
            }
            else
            {
                await folder.GetAsync("files", ct);
            }

            health.Reached();
        }
        catch (OneDriveException e)
        {
            health.Failed(e.Failure, Clip(e.Message));
        }
    }

    /// <summary>A document's copy failed at its save: the background copy is told, to try again at once.</summary>
    public void CopyLater() => signal.Raise();

    /// <summary>
    /// Deletes, in the background, the copies of documents whose rows were rolled back (<see cref="IFileStore.Discard"/>):
    /// content that no row names is PHI that retention and deletion cannot find, in OneDrive as here. One that cannot be
    /// deleted now is named in the log, for IT.
    /// </summary>
    public void DeleteSoon(IReadOnlyList<string> storagePaths)
    {
        if (!Enabled || storagePaths.Count == 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            foreach (var storagePath in storagePaths)
            {
                using var limit = new CancellationTokenSource(DeleteTimeout);
                try
                {
                    if (IsSynced)
                    {
                        await synced!.DeleteAsync(PathOf(storagePath), limit.Token);
                    }
                    else
                    {
                        await folder.DeleteAsync(PathOf(storagePath), limit.Token);
                    }
                }
                catch (Exception e) when (e is OneDriveException or OperationCanceledException)
                {
                    logger.LogWarning(e, "The OneDrive copy of a document whose row was rolled back could not be deleted: {Path} in the folder", PathOf(storagePath));
                }
            }
        });
    }

    private static string Clip(string text) => text.Length <= ErrorLength ? text : text[..(ErrorLength - 1)] + "…";
}

/// <summary>Wakes the background copy at once (<see cref="DocumentCopyJob"/>), rather than at its next round.</summary>
internal sealed class DocumentCopySignal
{
    private readonly SemaphoreSlim _raised = new(0, 1);

    public void Raise()
    {
        try
        {
            _raised.Release();
        }
        catch (SemaphoreFullException)
        {
            // Raised already: the copy is coming.
        }
    }

    /// <summary>Waits for a raise or for <paramref name="timeout"/>, whichever comes first.</summary>
    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => _raised.WaitAsync(timeout, ct);
}
