using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>
/// Which folder the OneDrive app syncs the documents' copies were made in (<see cref="SyncedDocumentFolder.IdAsync"/>), kept
/// beside HC360's data: when the copies go elsewhere from now on (another folder, another account's OneDrive, or the
/// hospital's Microsoft 365), the documents copied before are not there, so every one is copied again.
/// </summary>
internal sealed class DocumentCopyTarget(SyncedDocumentFolder synced, DataDirectories directories, ILogger<DocumentCopyTarget> logger)
{
    public string StateFile => Path.Combine(directories.Root, "documents-copy", "folder.txt");

    /// <summary>
    /// Marks every document as not copied when the copies go elsewhere than they did; true when it did. A document whose copy
    /// is there all the same is not written, nor uploaded, a second time (<see cref="SyncedDocumentFolder.PutAsync"/>).
    /// </summary>
    public async Task<bool> CopyAgainWhenItChangedAsync(HospitalDbContext db, CancellationToken ct)
    {
        var before = File.Exists(StateFile) ? (await File.ReadAllTextAsync(StateFile, ct)).Trim() : null;
        var now = synced.Enabled ? await synced.IdAsync(ct) : null;
        if (string.Equals(before, now, StringComparison.Ordinal))
        {
            return false;
        }

        var again = await db.Set<StoredFile>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter, HospitalDbContext.FacilityFilter])
            .Where(f => f.CopiedAt != null || f.CopyHash != null)
            .ExecuteUpdateAsync(set => set
                .SetProperty(f => f.CopiedAt, (DateTimeOffset?)null)
                .SetProperty(f => f.CopyHash, (string?)null)
                .SetProperty(f => f.CopyAttempts, 0)
                .SetProperty(f => f.CopyError, (string?)null), ct);

        // Kept last: a stop before this only looks at every document once more.
        if (now is null)
        {
            File.Delete(StateFile);
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
            await File.WriteAllTextAsync(StateFile, now, ct);
        }

        if (again > 0)
        {
            logger.LogInformation("The documents' copies go to another OneDrive folder from now on: {Count} documents are copied again", again);
        }

        return true;
    }
}
