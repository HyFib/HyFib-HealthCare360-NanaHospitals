namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>A diagnosis or procedure code of an episode with its title, as the medical records coder recorded it.</summary>
public sealed record CodedEntry(string Code, string Title, bool IsPrimary);

/// <summary>
/// The medical records coding of an admission or visit once a second coder has verified it (MRD-02, MB-03): ICD-10
/// diagnoses with the primary diagnosis first, and ICD-10-PCS procedures, each in the coder's order.
/// </summary>
public sealed record VerifiedEpisodeCoding(
    IReadOnlyList<CodedEntry> Diagnoses,
    IReadOnlyList<CodedEntry> Procedures,
    DateTimeOffset VerifiedAt)
{
    /// <summary>
    /// The entries as one line of text for a claim form, such as "L03.1 Cellulitis of other parts of limb; I10 Essential
    /// (primary) hypertension". When that is longer than <paramref name="maxLength"/>, the codes alone; when even those
    /// are longer, the codes that fit, from the first. Null when there are no entries.
    /// </summary>
    public static string? AsText(IReadOnlyList<CodedEntry> entries, int maxLength)
    {
        var titled = string.Join("; ", entries.Select(e => $"{e.Code} {e.Title}".Trim()));
        if (titled.Length <= maxLength)
        {
            return titled.Length == 0 ? null : titled;
        }

        var codes = new List<string>();
        var length = 0;
        foreach (var entry in entries)
        {
            length += (codes.Count == 0 ? 0 : 2) + entry.Code.Length;
            if (length > maxLength)
            {
                break;
            }

            codes.Add(entry.Code);
        }

        return codes.Count == 0 ? null : string.Join("; ", codes);
    }
}

/// <summary>
/// Implemented by the Clinical module, for insurance claims in the Billing module: the verified coding of a patient's
/// admission or, for a bill without an admission, of the visit. Null when no coding of that episode is verified.
/// </summary>
public interface IVerifiedCodingSource
{
    Task<VerifiedEpisodeCoding?> FindAsync(
        Guid patientId, Guid? admissionId, Guid? visitId, CancellationToken cancellationToken);
}

/// <summary>Fallback used until the Clinical module registers its implementation.</summary>
internal sealed class NullVerifiedCodingSource : IVerifiedCodingSource
{
    public Task<VerifiedEpisodeCoding?> FindAsync(
        Guid patientId, Guid? admissionId, Guid? visitId, CancellationToken cancellationToken) =>
        Task.FromResult<VerifiedEpisodeCoding?>(null);
}

/// <summary>A procedure of the hospital's catalogue, as Medical records keeps it.</summary>
public sealed record CataloguedProcedure(string Code, string Title, bool IsActive);

/// <summary>
/// Implemented by the Clinical module, for pre-authorisations and claims in the Billing module: the hospital's procedure
/// catalogue (ICD-10-PCS seeded, imported from the CMS order file, or added by Medical records, who may add codes of another
/// system too), looked up when the insurance desk codes a planned procedure (ICD-10-PCS only) or a claim's procedures.
/// </summary>
public interface IProcedureCatalogue
{
    /// <summary>Active codes whose code starts with, or whose title or keywords contain, the text; at most <paramref name="take"/>.</summary>
    Task<IReadOnlyList<CataloguedProcedure>> SearchAsync(string? search, int take, CancellationToken cancellationToken);

    /// <summary>The catalogue's ICD-10-PCS entries for these codes (active or not), by code; a code it does not list is absent.</summary>
    Task<IReadOnlyDictionary<string, CataloguedProcedure>> FindAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken);

    /// <summary>
    /// The catalogue's entries for these codes in any of its systems, as Medical records' coding takes them (MRD-02), active
    /// or not, by code; a code it does not list is absent. Where a code is in more than one system, the entry is one in use.
    /// </summary>
    Task<IReadOnlyDictionary<string, CataloguedProcedure>> FindInAnySystemAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken);
}

/// <summary>Fallback used until the Clinical module registers its implementation: an empty catalogue.</summary>
internal sealed class NullProcedureCatalogue : IProcedureCatalogue
{
    public Task<IReadOnlyList<CataloguedProcedure>> SearchAsync(string? search, int take, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CataloguedProcedure>>([]);

    public Task<IReadOnlyDictionary<string, CataloguedProcedure>> FindAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, CataloguedProcedure>>(new Dictionary<string, CataloguedProcedure>());

    public Task<IReadOnlyDictionary<string, CataloguedProcedure>> FindInAnySystemAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, CataloguedProcedure>>(new Dictionary<string, CataloguedProcedure>());
}

/// <summary>
/// A diagnosis code of the hospital's ICD catalogue, as Medical records keeps it: whether it is in use, whether it is a
/// specific code (not a category with subdivisions) and whether it is an asterisk code (a manifestation, never the primary
/// diagnosis).
/// </summary>
public sealed record CataloguedDiagnosis(string Code, string Title, bool IsActive, bool IsBillable, bool IsAsterisk);

/// <summary>
/// Implemented by the Clinical module, for pre-authorisations and claims in the Billing module: the hospital's ICD catalogue
/// (WHO ICD-10 seeded or imported, and codes Medical records added), looked up when the insurance desk saves diagnosis codes,
/// so a pre-authorisation or claim carries only codes Medical records can code (MRD-02).
/// </summary>
public interface IDiagnosisCatalogue
{
    /// <summary>
    /// The catalogue's entries for these codes (active or not), by code; a code it does not list is absent. Where a code is
    /// in more than one release, the entry is the one Medical records' coding takes: the one in use, then ICD-10's.
    /// </summary>
    Task<IReadOnlyDictionary<string, CataloguedDiagnosis>> FindAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken);
}

/// <summary>Fallback used until the Clinical module registers its implementation: an empty catalogue.</summary>
internal sealed class NullDiagnosisCatalogue : IDiagnosisCatalogue
{
    public Task<IReadOnlyDictionary<string, CataloguedDiagnosis>> FindAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, CataloguedDiagnosis>>(new Dictionary<string, CataloguedDiagnosis>());
}
