using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.Inpatient.Services;

/// <summary>
/// The ward's own word on a discharge (<see cref="IDischargeHoldSource"/>): an early-warning escalation of the stay that
/// nobody has answered holds its planned discharge (<see cref="EarlyWarningDischargeHold"/>), until a clinician records the
/// response or a doctor discharges the patient anyway with the clinical reason. Whatever score raised the escalation. Read
/// in every facility, as the other hold sources read the stay.
/// </summary>
internal sealed class EarlyWarningDischargeHolds(HospitalDbContext db) : IDischargeHoldSource
{
    public async Task<IReadOnlyList<DischargeHold>> HoldsAsync(Guid admissionId, CancellationToken cancellationToken) =>
        EarlyWarningDischargeHold.For(await db.Set<EarlyWarningEscalation>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(e => e.AdmissionId == admissionId && e.Status == EscalationStatus.Open)
            .ToListAsync(cancellationToken));
}
