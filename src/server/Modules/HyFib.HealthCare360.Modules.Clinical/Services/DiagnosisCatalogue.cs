using HyFib.HealthCare360.Modules.Clinical.Domain;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>
/// The hospital's ICD catalogue for the insurance desk's pre-authorisations and claims: the entries of the codes it saves,
/// read as Medical records' coding reads them (<see cref="CodingService"/>), so the desk is refused what a coder would be.
/// </summary>
internal sealed class DiagnosisCatalogue(HospitalDbContext db) : IDiagnosisCatalogue
{
    public async Task<IReadOnlyDictionary<string, CataloguedDiagnosis>> FindAsync(IReadOnlyCollection<string> codes, CancellationToken cancellationToken)
    {
        if (codes.Count == 0)
        {
            return new Dictionary<string, CataloguedDiagnosis>();
        }

        var wanted = codes.Select(c => c.Trim().ToUpperInvariant()).Distinct().ToList();
        var rows = await db.Set<IcdCode>().AsNoTracking().Where(c => wanted.Contains(c.Code))
            .Select(c => new { c.Code, c.Title, c.Release, c.IsActive, c.IsBillable, c.Usage })
            .ToListAsync(cancellationToken);

        // The row coding takes when a code is in more than one release: the one in use, then ICD-10's.
        return rows.GroupBy(c => c.Code, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(c => c.IsActive).ThenBy(c => c.Release == CodeReleases.Icd10 ? 0 : 1).First())
            .ToDictionary(
                c => c.Code,
                c => new CataloguedDiagnosis(c.Code, c.Title, c.IsActive, c.IsBillable, c.Usage == IcdUsage.Asterisk),
                StringComparer.Ordinal);
    }
}
