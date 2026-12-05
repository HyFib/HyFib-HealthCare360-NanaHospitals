using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Billing.Services.EventHandlers;

/// <summary>
/// A bill settled in full that holds an out-patient visit's consultation, charged at its check-in, settles that step of the
/// visit's journey (SRS OPW-06): <see cref="VisitBillSettled"/> is raised in the bill's own transaction, on credit to the payer
/// when the payer's share is still to come, paid otherwise (a payment, an advance, a credit note or a write-off).
/// </summary>
internal sealed class ConsultationBillSettledHandler(HospitalDbContext db, ICurrentUser currentUser, TimeProvider time) : IDomainEventHandler<BillPaid>
{
    public async Task HandleAsync(BillPaid domainEvent, CancellationToken cancellationToken)
    {
        var bill = db.Set<Bill>().Local.FirstOrDefault(b => b.Id == domainEvent.BillId)
            ?? await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(b => b.Id == domainEvent.BillId, cancellationToken);
        if (bill is not { Status: BillStatus.Paid, VisitId: not null })
        {
            return;
        }

        var lines = db.Entry(bill).Collection(b => b.Lines);
        if (!lines.IsLoaded && db.Entry(bill).State != EntityState.Added)
        {
            await lines.LoadAsync(cancellationToken);
        }

        var chargeIds = bill.Lines.Select(l => l.ChargeId).ToList();
        if (chargeIds.Count == 0)
        {
            return;
        }

        var consultations = db.Set<Charge>().Local.Where(c => chargeIds.Contains(c.Id)).ToList();
        var known = consultations.Select(c => c.Id).ToList();
        consultations.AddRange(await db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(c => chargeIds.Contains(c.Id) && !known.Contains(c.Id))
            .ToListAsync(cancellationToken));

        var settlement = bill.PayerAmount > bill.PayerSettledAmount ? VisitBillSettlement.OnPayerCredit : VisitBillSettlement.Paid;
        var now = time.GetUtcNow();
        foreach (var charge in consultations.Where(c => c.SourceModule == ChargeService.ConsultationSource && c.VisitId is not null))
        {
            charge.SettleConsultationForVisit(bill.Id, bill.BillNumber ?? string.Empty, bill.NetAmount, settlement, currentUser.UserId, now);
        }
    }
}
