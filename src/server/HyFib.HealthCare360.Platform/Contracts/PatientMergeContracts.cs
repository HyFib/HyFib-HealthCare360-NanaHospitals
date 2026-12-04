namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>
/// Records of another module that would clash once a duplicate patient record is merged into the record kept, and that the
/// merge cannot settle by itself (two dialysis sessions held in one shift, say): the merge waits, still asked for, until
/// someone corrects one of them. Patients asks every implementation before anything is moved, in the approval's
/// transaction. What a module can settle (a duplicate booking it can cancel) it settles in its merge handler instead.
/// </summary>
public interface IPatientMergeClashes
{
    /// <summary>What clashes between the duplicate's and the kept record's, each in words for the person approving; empty when nothing does.</summary>
    Task<IReadOnlyList<string>> ClashesAsync(Guid duplicateId, Guid keptId, CancellationToken ct);
}
