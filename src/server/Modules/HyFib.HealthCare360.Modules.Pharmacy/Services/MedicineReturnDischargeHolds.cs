using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Platform.Approvals;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// The pharmacy's word on a discharge (<see cref="IDischargeHoldSource"/>): nothing is returned after the patient has left,
/// so the patient leaves once the stay's returns and refunds are complete (Nana Hospitals, 22 Dec 2026). A return from the
/// ward waiting for approval, and a paid return whose cash is not handed back yet, hold a planned discharge. A death, or a
/// patient who left against advice or absconded, is not held; a return still waiting then is refused when it is approved.
/// </summary>
internal sealed class MedicineReturnDischargeHolds(HospitalDbContext db, IpReturnRefundService refunds, TimeProvider time) : IDischargeHoldSource
{
    public const string ReturnOpenCode = "discharge.medicine_return_open";
    public const string RefundOpenCode = "discharge.medicine_refund_open";

    public async Task<IReadOnlyList<DischargeHold>> HoldsAsync(Guid admissionId, CancellationToken cancellationToken)
    {
        string[] facility = [HospitalDbContext.FacilityFilter];
        var now = time.GetUtcNow();
        var issues = db.Set<IpIssue>().IgnoreQueryFilters(facility).AsNoTracking().Where(i => i.AdmissionId == admissionId);
        var waiting = await db.Set<ApprovalRequest>().IgnoreQueryFilters(facility).AsNoTracking()
            .Where(r => r.Kind == InpatientPharmacyService.WardReturnKind && r.Status == ApprovalStatus.Pending && r.ExpiresAt > now)
            .Join(issues, r => r.SubjectId, i => i.Id, (r, i) => i.Number)
            .OrderBy(number => number)
            .ToListAsync(cancellationToken);
        var holds = new List<DischargeHold>();
        if (waiting.Count > 0)
        {
            holds.Add(new DischargeHold(ReturnOpenCode,
                $"Medicine returned from the ward waits for another pharmacist's approval (issue {string.Join(", ", waiting)}). Nothing is returned after the discharge: decide it in Approvals first.")
            {
                PlannedDischargeOnly = true,
            });
        }

        var returns = await db.Set<WardReturn>().IgnoreQueryFilters(facility).AsNoTracking().Include(r => r.Lines)
            .Where(r => r.AdmissionId == admissionId).OrderBy(r => r.Number).ToListAsync(cancellationToken);
        var standings = await refunds.StandingsAsync(returns, cancellationToken);
        var owed = returns.Where(r => standings[r.Id].State == ReturnRefundState.Refundable).ToList();
        if (owed.Count > 0)
        {
            var named = string.Join(", ", owed.Select(r => $"{r.Number} ₹{Money.FormatInr(standings[r.Id].Amount)}"));
            holds.Add(new DischargeHold(RefundOpenCode,
                $"The patient paid for medicine the ward returned, and the money is not handed back yet ({named}). Refund it at the IP pharmacy counter, or bill the returns at the billing desk, first.")
            {
                PlannedDischargeOnly = true,
            });
        }

        return holds;
    }
}
