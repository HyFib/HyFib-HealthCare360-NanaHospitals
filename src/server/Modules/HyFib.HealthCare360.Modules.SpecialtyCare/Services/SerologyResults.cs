using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>A verified lab result as dialysis serology reads it: <see cref="TestedOn"/> is the clinical test date.</summary>
internal sealed record SerologyResult(
    Guid Id, string TestCode, string TestName, string? ValueText, decimal? NumericValue, ResultFlag? Flag, DateOnly TestedOn, DateOnly VerifiedOn,
    bool Collected);

/// <summary>
/// The verified results a dialysis patient's infection status may rest on. A screen is as old as its specimen: the test date
/// is when the sample was collected (India date), so an old stored specimen verified today does not count as a current
/// screen. A result with no sample on record (an outside laboratory's report entered as a result) falls back to the day it
/// was verified, the only date the system has for it.
/// </summary>
internal static class SerologyResults
{
    /// <summary>
    /// The verified infection screens (HBsAg, anti-HCV or HCV RNA, HIV) of <paramref name="records"/> verified since
    /// <paramref name="since"/>, the most recently tested first.
    /// </summary>
    public static async Task<List<SerologyResult>> ListAsync(HospitalDbContext db, IReadOnlyCollection<Guid> records, DateTimeOffset since, CancellationToken ct)
    {
        var rows = await (
                from r in db.Set<LabResult>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                join s in db.Set<LabSample>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on r.SampleId equals s.Id into samples
                from s in samples.DefaultIfEmpty()
                where records.Contains(r.PatientId) && r.Status == LabResultStatus.Verified && r.VerifiedAt >= since
                      // Only what could be an infection screen is read (InfectionStatusChange.TestsFor decides below), so a
                      // patient's other results, however many, never push a current screen out.
                      && (EF.Functions.ILike(r.TestCode + " " + r.TestName, "%HBS%", QueryExtensions.LikeEscape)
                          || EF.Functions.ILike(r.TestCode + " " + r.TestName, "%SURFACE%", QueryExtensions.LikeEscape)
                          || EF.Functions.ILike(r.TestCode + " " + r.TestName, "%HEP%B%", QueryExtensions.LikeEscape)
                          || EF.Functions.ILike(r.TestCode + " " + r.TestName, "%HCV%", QueryExtensions.LikeEscape)
                          || EF.Functions.ILike(r.TestCode + " " + r.TestName, "%HEPATITIS C%", QueryExtensions.LikeEscape)
                          || EF.Functions.ILike(r.TestCode + " " + r.TestName, "%HIV%", QueryExtensions.LikeEscape))
                orderby r.VerifiedAt descending
                select new { r.Id, r.TestCode, r.TestName, r.ValueText, r.NumericValue, r.Flag, r.VerifiedAt, CollectedAt = s == null ? null : s.CollectedAt })
            .ToListAsync(ct);
        return
        [
            .. rows.Where(r => InfectionStatusChange.TestsForAny(r.TestCode, r.TestName)).Select(r => new SerologyResult(r.Id, r.TestCode, r.TestName, r.ValueText, r.NumericValue, r.Flag,
                    HospitalClock.ToLocalDate(r.CollectedAt ?? r.VerifiedAt!.Value), HospitalClock.ToLocalDate(r.VerifiedAt!.Value), r.CollectedAt is not null))
                .OrderByDescending(r => r.TestedOn).ThenByDescending(r => r.VerifiedOn),
        ];
    }

    /// <summary>"taken 12 Nov 2026" (when the sample was collected), or "verified 12 Nov 2026" for a result with no sample.</summary>
    public static string DateWords(DateOnly testedOn, bool collected) =>
        $"{(collected ? "taken" : "verified")} {testedOn:dd MMM yyyy}";
}
