using HyFib.HealthCare360.Modules.Patients.Domain;

namespace HyFib.HealthCare360.Modules.Patients.Services;

/// <summary>
/// The records whose work a patient's record shows: its own, and those of every duplicate merged into it, following the
/// merge links back from the record kept (a duplicate merged into a record that was itself merged later too), at most
/// <see cref="MaxMerges"/> merges back and never round a loop. A record deleted in the application is not followed.
/// <para>
/// A module that keeps its records under the record they were made for when two records are merged reads them across these
/// ids. Diagnostics does: a tube, a DICOM image and a report carry the UHID they were issued under, which the analyser's
/// identity check, the PACS link and the statutory registers rely on, so the record kept shows them as its own and nothing
/// is rewritten (the ABDM export follows the same links forward, from a record to the one kept).
/// </para>
/// <para>
/// What is shown depends on who asks (<see cref="ShownWithAsync"/>). Staff see a duplicate's records only where they may open
/// its clinical record (the chart's rule, <see cref="PatientAccessGuard.WithheldChartsAsync"/>): a restricted or
/// sensitive-category duplicate stays hidden from a user who may open the record kept but not it, as the ABDM export refuses
/// it. The patient portal shows them as it shows the patient, except that a duplicate in a protected category is shown only
/// where the account would be shown a record in that category (<see cref="PortalPatientScope.MergedShownAsync"/>).
/// </para>
/// </summary>
public sealed class MergedRecords(HospitalDbContext db, PatientAccessGuard guard, PortalPatientScope portal, ICurrentUser currentUser)
{
    /// <summary>More merges back than any real chain of duplicates has: a longer one is a loop in the data, and is not followed.</summary>
    public const int MaxMerges = 10;

    /// <summary>
    /// The patient, first, and the records merged into it whose records are shown with it to whoever asks (see the class).
    /// Whether the user may open the patient itself is the caller's to check, as it was before any merge.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ShownWithAsync(Guid patientId, CancellationToken ct)
    {
        var all = await AllAsync(db, patientId, ct);
        if (all.Count == 1)
        {
            return all;
        }

        var merged = all.Skip(1).ToList();
        var shown = currentUser.IsPatient
            ? (await portal.MergedShownAsync(patientId, merged, ct)).ToHashSet()
            : merged.Except((await guard.WithheldChartsAsync(merged, ct)).Keys).ToHashSet();
        return [patientId, .. merged.Where(shown.Contains)];
    }

    /// <summary>The patient, first, and every record merged into it, whoever asks.</summary>
    public static Task<IReadOnlyList<Guid>> AllAsync(DbContext db, Guid patientId, CancellationToken ct) =>
        WalkAsync(patientId, (heads, token) => db.Set<Patient>().AsNoTracking()
            .Where(p => p.MergedIntoPatientId != null && heads.Contains(p.MergedIntoPatientId.Value))
            .Select(p => p.Id)
            .ToListAsync(token), ct);

    /// <summary>
    /// The walk back along the merge links, breadth first: <paramref name="mergedInto"/> answers the records merged directly
    /// into any of the ones it is given. Each record is taken once, the patient first, in at most <see cref="MaxMerges"/> steps.
    /// </summary>
    internal static async Task<IReadOnlyList<Guid>> WalkAsync(
        Guid patientId, Func<List<Guid>, CancellationToken, Task<List<Guid>>> mergedInto, CancellationToken ct)
    {
        List<Guid> found = [patientId];
        var seen = new HashSet<Guid> { patientId };
        List<Guid> heads = [patientId];
        for (var merge = 0; merge < MaxMerges && heads.Count > 0; merge++)
        {
            heads = [.. (await mergedInto(heads, ct)).Where(seen.Add)];
            found.AddRange(heads);
        }

        return found;
    }
}
