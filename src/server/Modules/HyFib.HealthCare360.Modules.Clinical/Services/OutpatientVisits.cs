using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>The out-patient visit a clinical record made without naming one belongs to (SRS OPW-02, OPW-04).</summary>
internal static class OutpatientVisits
{
    /// <summary>
    /// The patient's one open out-patient visit or teleconsultation of the hospital day at the signed-in facility, if they have
    /// exactly one; null with none, or with two (which of them is a guess the record does not make).
    /// </summary>
    public static async Task<Guid?> OpenTodayAsync(HospitalDbContext db, Guid patientId, TimeProvider time, CancellationToken ct)
    {
        var since = ClinicalClock.StartOfDayUtc(time.Today());
        var open = await db.Set<Visit>().AsNoTracking()
            .Where(v => v.PatientId == patientId && (v.Type == VisitType.OutPatient || v.Type == VisitType.Telehealth)
                        && (v.Status == VisitStatus.Open || v.Status == VisitStatus.InProgress) && v.VisitedAt >= since)
            .Select(v => v.Id)
            .Take(2)
            .ToListAsync(ct);
        return open.Count == 1 ? open[0] : null;
    }
}
