using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.Inpatient.Services;

/// <summary>
/// The admissions as the modules below Inpatient see them (<see cref="IAdmissionDirectory"/>): Clinical asks whether a
/// stay goes on before it takes an order for it, and whether a woman is in a maternity stay when her vital signs are taken;
/// the pharmacy whose stay it is and where. Read in every facility: the stay is what it is, whoever asks.
/// </summary>
internal sealed class AdmissionDirectory(HospitalDbContext db) : IAdmissionDirectory
{
    public async Task<StaySummary?> FindAsync(Guid admissionId, CancellationToken cancellationToken)
    {
        var admission = await db.Set<Admission>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(a => a.Id == admissionId)
            .Select(a => new { a.AdmissionNumber, a.PatientId, a.Status, a.FacilityId, a.VisitId })
            .FirstOrDefaultAsync(cancellationToken);
        return admission is null
            ? null
            : new StaySummary(admissionId, admission.AdmissionNumber, admission.PatientId, StatusOf(admission.Status))
            {
                FacilityId = admission.FacilityId,
                VisitId = admission.VisitId,
            };
    }

    public Task<MaternityStay?> MaternityStayAsync(Guid patientId, DateOnly day, CancellationToken cancellationToken) =>
        MaternityStays(patientId, day).FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// The patient's maternity admissions (<see cref="AdmissionType.Maternity"/>) begun by the end of <paramref name="day"/>
    /// and not discharged before its start, and the stays that had her in a bed of a maternity ward
    /// (<see cref="WardType.Maternity"/>) at some time that day, from the stay's bed history (<see cref="BedAssignment"/>),
    /// not the ward it is in now: observations entered late, from before a transfer into maternity or after one out of it, are
    /// read against the ward she was in when they were taken. Stays and bed spells are half-open: one that ended at the very
    /// start of the day (a transfer out or a discharge at midnight) had no part of it. In every facility, latest begun first;
    /// a cancelled admission never counts.
    /// </summary>
    internal IQueryable<MaternityStay> MaternityStays(Guid patientId, DateOnly day)
    {
        var start = IndiaClock.StartOfDayUtc(day);
        var end = IndiaClock.StartOfDayUtc(day.AddDays(1));
        var maternityWards = db.Set<Ward>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(w => w.Type == WardType.Maternity)
            .Select(w => w.Id);
        var beds = db.Set<BedAssignment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]);
        return db.Set<Admission>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(a => a.PatientId == patientId && a.Status != AdmissionStatus.Cancelled && a.AdmittedAt < end
                        && (a.DischargedAt == null || a.DischargedAt > start)
                        && (a.Type == AdmissionType.Maternity
                            || beds.Any(b => b.AdmissionId == a.Id && maternityWards.Contains(b.WardId) && b.FromAt < end && (b.ToAt == null || b.ToAt > start))))
            .OrderByDescending(a => a.AdmittedAt)
            .Select(a => new MaternityStay(a.Id, a.AdmittedAt));
    }

    /// <summary>A stay goes on while the patient is in a bed; every other status but a cancellation is a discharge of some kind.</summary>
    internal static StayStatus StatusOf(AdmissionStatus status) => status switch
    {
        AdmissionStatus.Admitted or AdmissionStatus.DischargeInitiated => StayStatus.Open,
        AdmissionStatus.Cancelled => StayStatus.Cancelled,
        _ => StayStatus.Discharged,
    };
}
