using HyFib.HealthCare360.Modules.Billing.Domain;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// Billing's word on an out-patient visit's journey (<see cref="IOutpatientJourneySource"/>): the consultation bill (SRS
/// OPW-06). The consultation charged at check-in is settled once the bill holding it is paid: by the patient, by the payer's
/// cover, or by a credit note or write-off clearing what was due (the bill's own audited waivers). A consultation charge
/// cancelled with its reason needs no bill; a free follow-up, a consultation charged at nothing, and a visit with no
/// consultation charged need none either. Read across facilities: the visit names them.
/// </summary>
internal sealed class BillingJourneySource(HospitalDbContext db) : IOutpatientJourneySource
{
    public const string BillPending = "opd.consultation_bill_pending";

    public async Task<IReadOnlyList<OutpatientStepReport>> StepsAsync(OutpatientVisitFacts visit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(visit);
        var reference = visit.VisitId.ToString("N");
        var charge = await db.Set<Charge>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(c => c.SourceModule == ChargeService.ConsultationSource && c.SourceReference == reference)
            .Select(c => new ChargeFacts(c.NetAmount, c.Status, c.CancelReason, c.CancelledAt, c.UpdatedBy, c.BillId))
            .FirstOrDefaultAsync(cancellationToken);

        BillFacts? bill = null;
        if (charge?.BillId is { } billId)
        {
            bill = await db.Set<Bill>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(b => b.Id == billId)
                .Select(b => new BillFacts(b.BillNumber, b.Status, b.DueAmount, b.PayerAmount, b.PayerSettledAmount, b.FinalizedAt, b.UpdatedAt, b.UpdatedBy))
                .FirstOrDefaultAsync(cancellationToken);
        }

        return [ConsultationBill(visit.FreeFollowUp, charge, bill)];
    }

    /// <summary>The consultation bill from the consultation charged at check-in and the bill holding it.</summary>
    internal static OutpatientStepReport ConsultationBill(bool freeFollowUp, ChargeFacts? charge, BillFacts? bill)
    {
        if (freeFollowUp)
        {
            return OutpatientStepReport.NotApplicable(OutpatientStep.ConsultationBill, "A free follow-up: no consultation fee.");
        }

        if (charge is null)
        {
            return OutpatientStepReport.NotApplicable(OutpatientStep.ConsultationBill, "No consultation was charged for this visit.");
        }

        if (charge.Status == ChargeStatus.Cancelled)
        {
            return OutpatientStepReport.Done(OutpatientStep.ConsultationBill, $"Consultation charge waived: {charge.CancelReason ?? "cancelled"}",
                charge.UpdatedBy, charge.CancelledAt);
        }

        if (charge.Net <= 0)
        {
            return OutpatientStepReport.NotApplicable(OutpatientStep.ConsultationBill, "The consultation was charged at nothing.");
        }

        if (bill is null || bill.Status is BillStatus.Draft or BillStatus.Cancelled or BillStatus.Refunded)
        {
            return OutpatientStepReport.Pending(OutpatientStep.ConsultationBill, BillPending,
                "The consultation is not billed yet: the billing desk bills it and collects the fee.");
        }

        if (bill.Status != BillStatus.Paid)
        {
            return OutpatientStepReport.Pending(OutpatientStep.ConsultationBill, BillPending,
                $"Bill {bill.Number}: Rs.{Money.FormatInr(bill.Due)} due: the billing desk collects it.");
        }

        return OutpatientStepReport.Done(OutpatientStep.ConsultationBill,
            bill.PayerAmount > bill.PayerSettled ? $"Bill {bill.Number} settled, the payer's share on credit" : $"Bill {bill.Number} paid",
            bill.UpdatedBy, bill.UpdatedAt ?? bill.FinalizedAt);
    }

    internal sealed record ChargeFacts(decimal Net, ChargeStatus Status, string? CancelReason, DateTimeOffset? CancelledAt, Guid? UpdatedBy, Guid? BillId);

    internal sealed record BillFacts(
        string? Number, BillStatus Status, decimal Due, decimal PayerAmount, decimal PayerSettled, DateTimeOffset? FinalizedAt, DateTimeOffset? UpdatedAt,
        Guid? UpdatedBy);
}
