using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>
/// The ward's blood on a discharge (<see cref="IDischargeHoldSource"/>): a unit being transfused is watched until it ends,
/// so the stay does not end while one runs. A unit issued but not started holds nothing: it goes back to the blood bank.
/// Any unit being transfused to the stay's patient in the stay's facility holds it, whatever stay (or none) its request
/// belongs to: a patient in a bed who is being transfused is the stay's patient, however the blood was asked for.
/// It holds whether or not the blood bank is on: turning the blood bank off does not end a unit, and the ward ends it
/// once the blood bank is back on (MODULE-ROLLOUT-PLAN.md, section 3.4).
/// </summary>
internal sealed class TransfusionDischargeHolds(HospitalDbContext db) : IDischargeHoldSource
{
    public const string Code = "discharge.transfusion_running";

    public async Task<IReadOnlyList<DischargeHold>> HoldsAsync(Guid admissionId, CancellationToken cancellationToken)
    {
        var stay = await db.Set<AdmissionRecord>().IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Id == admissionId).Select(a => new { a.PatientId, a.FacilityId }).FirstOrDefaultAsync(cancellationToken);
        var patientId = stay?.PatientId;
        var facilityId = stay?.FacilityId;
        var running = await (
                from t in db.Set<Transfusion>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                join r in db.Set<BloodRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on t.RequestId equals r.Id
                where t.Status == TransfusionStatus.InProgress
                      && (r.AdmissionId == admissionId || (patientId != null && t.PatientId == patientId && t.FacilityId == facilityId))
                orderby t.StartedAt
                select t.UnitNumber)
            .ToListAsync(cancellationToken);

        return
        [
            .. running.Select(unit => new DischargeHold(Code,
                $"Unit {unit} is being transfused: end it on the ward, completed or stopped, before the discharge.")),
        ];
    }
}
