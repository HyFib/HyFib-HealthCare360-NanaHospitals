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

/// <summary>
/// What a module does, when a duplicate patient record is merged into the record kept, with each of its records that names
/// a patient: moves it to the record kept (in a <c>PatientsMerged</c> handler), or keeps it where it is, for a reason. Every
/// patient column in the database is declared by some module, so a new one cannot be left out of merges without anyone
/// deciding so (an architecture test checks it, and that a handler said to move a record works on it). Found by
/// reflection: an implementation needs no registration, only a constructor without parameters.
/// </summary>
public interface IPatientMergeMap
{
    void Describe(PatientMergeMap map);
}

/// <summary>The decisions an <see cref="IPatientMergeMap"/> declares.</summary>
public sealed class PatientMergeMap
{
    private readonly List<PatientMergeRule> _rules = [];

    public IReadOnlyList<PatientMergeRule> Rules => _rules;

    /// <summary><typeparamref name="TEntity"/>'s <paramref name="property"/> is moved to the record kept by <paramref name="by"/>, a <c>PatientsMerged</c> handler.</summary>
    public PatientMergeMap Moves<TEntity>(string property, Type by)
    {
        ArgumentNullException.ThrowIfNull(by);
        _rules.Add(new PatientMergeRule(typeof(TEntity), property, by, null));
        return this;
    }

    /// <summary>
    /// <typeparamref name="TEntity"/>'s <paramref name="property"/> stays on the duplicate, <paramref name="because"/>: read
    /// across the merged records (<c>MergedRecords</c>), say, or a record of what happened to that UHID that must not change.
    /// </summary>
    public PatientMergeMap Keeps<TEntity>(string property, string because)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(because);
        _rules.Add(new PatientMergeRule(typeof(TEntity), property, null, because));
        return this;
    }
}

/// <summary>One decision of a <see cref="PatientMergeMap"/>: moved by <see cref="MovedBy"/>, or kept because <see cref="KeptBecause"/>.</summary>
public sealed record PatientMergeRule(Type Entity, string Property, Type? MovedBy, string? KeptBecause);
