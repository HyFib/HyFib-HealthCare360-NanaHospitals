using HyFib.HealthCare360.Modules.Pharmacy.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// Pharmacy's word on an out-patient visit's journey (<see cref="IOutpatientJourneySource"/>): the pharmacy (SRS OPW-05) and
/// the pharmacy bill (OPW-06). The pharmacy is done once every prescription of the visit that reached the queue (not a refill)
/// is dispensed, or closed with what was left declined, bought outside or not in stock; with none, it is not needed. The bill
/// is settled once no invoice of those medicines leaves the patient anything to pay, or what is left is on credit to the payer
/// the visit is on. Read across facilities: the visit names them.
/// </summary>
internal sealed class PharmacyJourneySource(HospitalDbContext db) : IOutpatientJourneySource
{
    public const string PharmacyPending = "opd.pharmacy_pending";
    public const string BillPending = "opd.pharmacy_bill_pending";

    public async Task<IReadOnlyList<OutpatientStepReport>> StepsAsync(OutpatientVisitFacts visit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(visit);
        Guid? visitId = visit.VisitId;
        var entries = await db.Set<PharmacyQueueEntry>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(e => e.VisitId == visitId && !e.IsInpatient && e.RefillOfEntryId == null)
            .Select(e => new EntryFacts(e.Id, e.PrescriptionNumber, e.Status, e.Remainder, e.CloseReason, e.PaperSaleNumber,
                e.ClosedAt ?? e.LastDispensedAt, e.UpdatedBy ?? e.CreatedBy,
                e.Lines.Count(l => l.Status == QueueLineStatus.Pending || l.Status == QueueLineStatus.PartiallyDispensed)))
            .ToListAsync(cancellationToken);

        var entryIds = entries.Select(e => (Guid?)e.Id).ToList();
        var paperNumbers = entries.Where(e => e.PaperSaleNumber != null).Select(e => e.PaperSaleNumber!).ToList();
        var sales = await db.Set<PharmacySale>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(s => s.Status != SaleStatus.Cancelled
                        && (s.VisitId == visitId || entryIds.Contains(s.QueueEntryId) || paperNumbers.Contains(s.InvoiceNumber)))
            .Select(s => new SaleFacts(s.InvoiceNumber, s.Status, s.NetAmount, s.DueAmount, s.SoldAt, s.SoldByUserId))
            .ToListAsync(cancellationToken);

        var pharmacy = Pharmacy(entries);
        return [pharmacy, Bill(sales, pharmacy.Status == OutpatientStepStatus.Pending, visit.PayerCovers)];
    }

    /// <summary>The pharmacy step from the visit's prescriptions in the queue.</summary>
    internal static OutpatientStepReport Pharmacy(IReadOnlyList<EntryFacts> entries)
    {
        if (entries.Count == 0)
        {
            return OutpatientStepReport.NotApplicable(OutpatientStep.Pharmacy, "No medicines were sent to the pharmacy for this visit.");
        }

        var open = entries.Where(e => e.Status is QueueEntryStatus.Pending or QueueEntryStatus.PartiallyDispensed).ToList();
        if (open.Count > 0)
        {
            return OutpatientStepReport.Pending(OutpatientStep.Pharmacy, PharmacyPending,
                $"{string.Join("; ", open.Select(e => $"Prescription {e.PrescriptionNumber}: {e.OpenLines} {(e.OpenLines == 1 ? "medicine" : "medicines")} not dispensed"))}: "
                + "the pharmacy dispenses them, or records that the patient declined them, bought them outside, or they are not in stock.");
        }

        var last = entries.OrderByDescending(e => e.At).First();
        return OutpatientStepReport.Done(OutpatientStep.Pharmacy, string.Join("; ", entries.Select(Words)), last.ByUserId, last.At);
    }

    /// <summary>How a closed prescription of the visit left the pharmacy, in words.</summary>
    private static string Words(EntryFacts e) => (e.Status, e.Remainder) switch
    {
        (QueueEntryStatus.Dispensed, null) => $"Prescription {e.PrescriptionNumber} dispensed",
        (QueueEntryStatus.Dispensed, { } rest) => $"Prescription {e.PrescriptionNumber} dispensed, the rest {RemainderWords(rest)}",
        (_, { } rest) => $"Prescription {e.PrescriptionNumber} not dispensed: {RemainderWords(rest)}",
        _ => $"Prescription {e.PrescriptionNumber} closed: {e.CloseReason ?? "withdrawn"}",
    };

    /// <summary>The pharmacy bill from the invoices of the visit's medicines.</summary>
    internal static OutpatientStepReport Bill(IReadOnlyList<SaleFacts> sales, bool pharmacyPending, bool payerCovers)
    {
        if (sales.Count == 0)
        {
            return pharmacyPending
                ? OutpatientStepReport.Pending(OutpatientStep.PharmacyBill, BillPending, "Waits for the medicines to be dispensed and billed at the pharmacy.")
                : OutpatientStepReport.NotApplicable(OutpatientStep.PharmacyBill, "Nothing was dispensed: there is no pharmacy bill.");
        }

        var unsettled = sales.Where(s => s.Due > 0 && !(payerCovers && s.Status is SaleStatus.Credit or SaleStatus.PartiallyPaid)).ToList();
        if (unsettled.Count > 0)
        {
            return OutpatientStepReport.Pending(OutpatientStep.PharmacyBill, BillPending,
                $"{string.Join("; ", unsettled.Select(s => $"Invoice {s.InvoiceNumber}: Rs.{Money.FormatInr(s.Due)} due"))}: collect it at the pharmacy counter.");
        }

        var last = sales.OrderByDescending(s => s.SoldAt).First();
        var onCredit = sales.Where(s => s.Due > 0).Select(s => s.InvoiceNumber).ToList();
        return OutpatientStepReport.Done(OutpatientStep.PharmacyBill, onCredit.Count == 0
            ? $"Invoice {string.Join(", ", sales.Select(s => s.InvoiceNumber))} paid"
            : $"Invoice {string.Join(", ", onCredit)} on credit to the visit's payer", last.SoldByUserId, last.SoldAt);
    }

    /// <summary>
    /// After <paramref name="entry"/> was dispensed or closed: when it is a prescription of a visit's journey, closed now, and
    /// none of the visit's other prescriptions waits at the pharmacy, raises the visit's pharmacy step resolved. Call it in the
    /// transaction that saves the entry: it takes the visit's lock, held to the commit, before it reads the other prescriptions,
    /// so two pharmacists closing the visit's last two at once are put one after the other, and the second, reading the first's
    /// closed, raises it (without the lock each would read the other's still open, and neither would).
    /// </summary>
    internal static async Task ResolveVisitAsync(HospitalDbContext db, PharmacyQueueEntry entry, Guid? userId, DateTimeOffset now, CancellationToken ct)
    {
        if (!entry.IsVisitPrescription || entry.IsOpen)
        {
            return;
        }

        var visitId = entry.VisitId;
        await EncounterLocks.LockAsync(db, [visitId], ct);
        var others = await db.Set<PharmacyQueueEntry>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(e => e.VisitId == visitId && !e.IsInpatient && e.RefillOfEntryId == null && e.Id != entry.Id)
            .Select(e => new { e.Id, e.Status })
            .ToListAsync(ct);
        if (others.All(o => o.Status is QueueEntryStatus.Dispensed or QueueEntryStatus.Cancelled))
        {
            entry.ResolveVisitPharmacy([.. others.Select(o => o.Id), entry.Id], userId, now);
        }
    }

    private static string RemainderWords(PharmacyRemainder remainder) => remainder switch
    {
        PharmacyRemainder.Declined => "declined by the patient",
        PharmacyRemainder.BoughtOutside => "bought outside",
        _ => "not in stock",
    };

    internal sealed record EntryFacts(
        Guid Id, string PrescriptionNumber, QueueEntryStatus Status, PharmacyRemainder? Remainder, string? CloseReason, string? PaperSaleNumber,
        DateTimeOffset? At, Guid? ByUserId, int OpenLines);

    internal sealed record SaleFacts(string InvoiceNumber, SaleStatus Status, decimal Net, decimal Due, DateTimeOffset SoldAt, Guid? SoldByUserId);
}
