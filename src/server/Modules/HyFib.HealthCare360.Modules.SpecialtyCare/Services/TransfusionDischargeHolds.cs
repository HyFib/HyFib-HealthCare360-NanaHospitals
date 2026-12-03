using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>
/// The ward's blood on a discharge (<see cref="IDischargeHoldSource"/>): a unit being transfused is watched until it ends,
/// so the stay does not end while one runs. A unit issued but not started holds nothing: it goes back to the blood bank.
/// The unit is the stay's when its request is (asked for during the stay, or before it and brought into it at admission),
/// and also when its request belongs to no stay at all: a patient in a bed who is being transfused is the stay's patient,
/// however the blood was asked for.
/// </summary>
internal sealed class TransfusionDischargeHolds(HospitalDbContext db) : IDischargeHoldSource
{
    public const string Code = "discharge.transfusion_running";

    public async Task<IReadOnlyList<DischargeHold>> HoldsAsync(Guid admissionId, CancellationToken cancellationToken)
    {
        var patientId = await db.Set<AdmissionRecord>().IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Id == admissionId).Select(a => (Guid?)a.PatientId).FirstOrDefaultAsync(cancellationToken);
        var running = await (
                from t in db.Set<Transfusion>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                join r in db.Set<BloodRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on t.RequestId equals r.Id
                where t.Status == TransfusionStatus.InProgress
                      && (r.AdmissionId == admissionId || (r.AdmissionId == null && patientId != null && t.PatientId == patientId))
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
