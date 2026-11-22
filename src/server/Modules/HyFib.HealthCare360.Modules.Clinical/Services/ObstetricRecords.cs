using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>
/// Where HC360 knows a woman is pregnant or recently delivered, for the early warning chart her vital signs are scored on
/// (<see cref="Obstetrics.StageAt"/>): the pregnancy flag a doctor or nurse puts on her (with the expected delivery date as
/// its end date, or the day she delivered), the births of the birth register recorded against her as the mother, at any of
/// the hospital's facilities, and her maternity stay (Inpatient's, <see cref="IAdmissionDirectory.MaternityStayAsync"/>).
/// </summary>
internal static class ObstetricRecords
{
    /// <summary>
    /// Her obstetric stage at <paramref name="at"/>, or null. A patient registered as male is never pregnant: a pregnancy
    /// flag put on his record by mistake, or a maternity admission, changes nothing.
    /// </summary>
    public static async Task<ObstetricStage?> StageAsync(
        HospitalDbContext db, IAdmissionDirectory admissions, Guid patientId, DateTimeOffset at, CancellationToken ct)
    {
        var gender = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == patientId).Select(p => (Gender?)p.Gender).FirstOrDefaultAsync(ct);
        if (gender == Gender.Male)
        {
            return null;
        }

        // The flags on her at that time, not now: observations entered late are scored on what was known when they were taken.
        // One taken off since still counts for a time before it was taken off; one put on after that day does not (StageOn).
        var flags = await db.Set<PatientAlert>().AsNoTracking()
            .Where(a => a.PatientId == patientId && a.Type == PatientAlertType.Pregnancy && (a.IsActive || a.DeactivatedAt > at))
            .Select(a => new PregnancyFlag(a.EffectiveFrom, a.ExpiresOn, a.DeliveredOn))
            .ToListAsync(ct);

        // A delivery at another of the hospital's facilities counts as much as one here.
        var births = await db.Set<BirthRecord>().AsNoTracking()
            .IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(b => b.MotherPatientId == patientId && b.Status != VitalReportStatus.EnteredInError)
            .Select(b => b.BornAt)
            .ToListAsync(ct);

        var stay = await admissions.MaternityStayAsync(patientId, EarlyWarning.HospitalDay(at), ct);
        return Obstetrics.StageAt(flags, births, stay?.AdmittedAt, at);
    }
}
