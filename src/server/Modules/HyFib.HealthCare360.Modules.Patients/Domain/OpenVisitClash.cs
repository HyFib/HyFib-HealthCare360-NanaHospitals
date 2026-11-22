namespace HyFib.HealthCare360.Modules.Patients.Domain;

/// <summary>An open out-patient visit (waiting or in consultation) as the one-open-visit rule reads it: where and on which hospital day.</summary>
public sealed record OpenVisit(Guid Id, string VisitNumber, Guid FacilityId, Guid? DepartmentId, DateOnly Day);

/// <summary>
/// An open out-patient visit of a duplicate record and one of the record it would merge into, on the same hospital day in
/// the same facility and department (a visit without a department matching another without one). Merged, they would give
/// one patient two open visits and two tokens there that day, which the patient may not have (PMS-03), so the merge waits
/// until one of the two is closed.
/// </summary>
public sealed record OpenVisitClash(OpenVisit Duplicate, OpenVisit Kept)
{
    /// <summary>Every clash between the <paramref name="duplicate"/>'s open visits and the <paramref name="kept"/> record's; none when the merge may move them all.</summary>
    public static IReadOnlyList<OpenVisitClash> Between(IEnumerable<OpenVisit> duplicate, IEnumerable<OpenVisit> kept)
    {
        var keptByDay = kept.ToLookup(v => (v.FacilityId, v.DepartmentId, v.Day));
        return [.. duplicate.SelectMany(d => keptByDay[(d.FacilityId, d.DepartmentId, d.Day)].Select(k => new OpenVisitClash(d, k)))];
    }
}
