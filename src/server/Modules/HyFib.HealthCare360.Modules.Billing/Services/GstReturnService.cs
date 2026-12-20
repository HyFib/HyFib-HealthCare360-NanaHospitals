using System.Globalization;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// The GST returns of the signed-in facility's GSTIN for a month: every facility registered under that GSTIN is in them
/// (GSTR-1 is filed per GSTIN, not per facility). The outward documents come from every <see cref="IGstReturnSource"/>
/// (Billing, the pharmacy), the purchases from every <see cref="IGstPurchaseSource"/> (the stores).
/// </summary>
public sealed class GstReturnService(
    HospitalDbContext db,
    IEnumerable<IGstReturnSource> sources,
    IEnumerable<IGstPurchaseSource> purchases,
    ISettingsService settings,
    ICurrentUser currentUser)
{
    /// <summary>
    /// GSTR-1 of the hospital's GSTIN, or of the pharmacy's own (<paramref name="registration"/>): each takes the documents
    /// issued under its GSTIN, so a pharmacy invoice of the pharmacy's GSTIN is in its return and never in the hospital's.
    /// </summary>
    public async Task<Result<Gstr1Return>> Gstr1Async(int year, int month, CancellationToken ct, GstRegistrationKind registration = GstRegistrationKind.Hospital)
    {
        var scope = await GstScopes.ResolveAsync(db, settings, currentUser.FacilityId, registration, ct);
        if (scope.IsFailure)
        {
            return scope.Error!;
        }

        var (gstin, facilities, _) = scope.Value;
        var (from, to) = Month(year, month);
        var documents = new List<GstReturnDocument>();
        foreach (var source in sources)
        {
            documents.AddRange((await source.OutwardAsync(facilities, from, to, ct)).Where(d => scope.Value.Holds(d.SellerGstin)));
        }

        var built = GstReturnBuilder.Gstr1(gstin, year, month, documents);
        var filings = db.Set<GstReturnFiling>().AsNoTracking().Where(f => f.Gstin == gstin && f.ReturnType == GstReturnFiling.Gstr1);
        var filing = await filings.FirstOrDefaultAsync(f => f.Year == year && f.Month == month, ct);

        // Paper bills and bill cancellations are the hospital's documents: the pharmacy's return has none of them.
        var hospital = registration == GstRegistrationKind.Hospital;
        var late = hospital ? await LateEntriesAsync(filings, facilities, from, to, ct) : [];
        var cancelled = hospital ? await CancelledAfterFilingAsync(filings, facilities, from, to, ct) : [];
        return built with
        {
            Filing = filing is null ? null : GstFilingService.Dto(filing),
            LateEntries = late,
            Problems = [.. built.Problems, .. late.Select(l => string.Create(CultureInfo.InvariantCulture,
                $"{l.Number} of {l.Date:d MMM yyyy} was entered from paper on {l.EnteredOn:d MMM yyyy}, after GSTR-1 for {GstFilingService.Words((l.FiledYear, l.FiledMonth))} was filed (ARN {l.FiledArn}): it is not in that return. Report it as an amendment (B2BA or B2CSA) in this one.")),
                .. cancelled],
        };
    }

    /// <summary>
    /// Bills cancelled this month after the GSTR-1 of their own month was filed: that return reports them as issued, and
    /// the return of their own month, made again, leaves them out as cancelled, so no return would show the cancellation
    /// unless this one does. Each is a problem of this return, to report as an amendment of the invoice. A bill entered from
    /// paper after that filing was never in it, and is not listed.
    /// </summary>
    private async Task<IReadOnlyList<string>> CancelledAfterFilingAsync(
        IQueryable<GstReturnFiling> filings, IReadOnlyCollection<Guid> facilities, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var (start, end) = BillingTime.Range(from, to);
        var bills = await db.Set<Bill>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(b => facilities.Contains(b.FacilityId) && b.BillNumber != null && b.FinalizedAt < start && b.CancelledAt >= start && b.CancelledAt < end
                        && (b.Status == BillStatus.Cancelled || b.Status == BillStatus.Refunded))
            .Select(b => new { b.Id, b.BillNumber, b.FinalizedAt, b.CancelledAt, b.EnteredFromPaperAt, b.NetAmount, b.PayerId })
            .ToListAsync(ct);
        if (bills.Count == 0)
        {
            return [];
        }

        // As for paper bills entered late (LateEntriesAsync), the filing is placed by when it was recorded: a bill cancelled
        // after that instant was in the return as issued, and a paper bill entered after it never was.
        var filed = await filings.Select(f => new { f.Year, f.Month, f.Arn, f.RecordedAt }).ToListAsync(ct);
        var late = bills
            .Select(b => (Bill: b, Date: BillingTime.LocalDate(b.FinalizedAt!.Value)))
            .Select(x => (x.Bill, x.Date, Filed: filed.FirstOrDefault(f => f.Year == x.Date.Year && f.Month == x.Date.Month && f.RecordedAt <= x.Bill.CancelledAt
                && (x.Bill.EnteredFromPaperAt is not { } entered || entered < f.RecordedAt))))
            .Where(x => x.Filed is not null)
            .OrderBy(x => x.Bill.CancelledAt).ThenBy(x => x.Bill.BillNumber, StringComparer.Ordinal)
            .ToList();
        if (late.Count == 0)
        {
            return [];
        }

        // How the invoice was reported decides where its cancellation goes: B2B (the payer has a GSTIN) to B2BA, B2C to B2CSA,
        // and a bill with no GST at all was an exempt supply (table 8), which has no amendment of its own.
        var ids = late.Select(x => x.Bill.Id).ToList();
        var rates = (await db.Set<BillLine>().AsNoTracking().Where(l => ids.Contains(l.BillId))
                .GroupBy(l => new { l.BillId, l.TaxRate })
                .Select(g => new { g.Key.BillId, g.Key.TaxRate, Taxable = g.Sum(l => l.TaxableAmount), Tax = g.Sum(l => l.TaxAmount) })
                .ToListAsync(ct))
            .ToLookup(r => r.BillId);
        var payerIds = late.Where(x => x.Bill.PayerId != null).Select(x => x.Bill.PayerId!.Value).Distinct().ToList();
        var registered = (await db.Set<Payer>().AsNoTracking().Where(p => payerIds.Contains(p.Id) && p.Gstin != null).Select(p => p.Id).ToListAsync(ct)).ToHashSet();
        return late.Select(x =>
        {
            var lines = rates[x.Bill.Id].Where(r => r.Taxable != 0m || r.Tax != 0m).OrderByDescending(r => r.TaxRate).ToList();
            var taxed = lines.Where(r => r.Tax != 0m).ToList();
            var head = string.Create(CultureInfo.InvariantCulture,
                $"{x.Bill.BillNumber} of {x.Date:d MMM yyyy} (₹{Money.FormatInr(x.Bill.NetAmount)}) was cancelled on {BillingTime.LocalDate(x.Bill.CancelledAt!.Value):d MMM yyyy}, after GSTR-1 for {GstFilingService.Words((x.Filed!.Year, x.Filed.Month))} was filed (ARN {x.Filed.Arn}) with it as issued.");
            if (taxed.Count == 0)
            {
                return string.Create(CultureInfo.InvariantCulture,
                    $"{head} It was an exempt supply (table 8), which has no amendment: take its ₹{Money.FormatInr(lines.Sum(r => r.Taxable))} off the exempt supplies this return reports.");
            }

            var byRate = string.Join(", ", taxed.Select(r => string.Create(CultureInfo.InvariantCulture,
                $"₹{Money.FormatInr(r.Taxable)} taxable at {r.TaxRate:0.##}% with ₹{Money.FormatInr(r.Tax)} GST")));
            return x.Bill.PayerId is { } payer && registered.Contains(payer)
                ? $"{head} Report it in this return as an amendment of that B2B invoice (B2BA), its value nil: it carried {byRate}."
                : $"{head} Report its cancellation in this return as an amendment of that month's B2C supplies (B2CSA), taking off {byRate}.";
        }).ToList();
    }

    /// <summary>
    /// Paper bills entered this month for an earlier month whose GSTR-1 was already recorded as filed when they came in.
    /// </summary>
    private async Task<IReadOnlyList<Gstr1LateEntry>> LateEntriesAsync(
        IQueryable<GstReturnFiling> filings, IReadOnlyCollection<Guid> facilities, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var (start, end) = BillingTime.Range(from, to);
        var bills = await db.Set<Bill>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(b => facilities.Contains(b.FacilityId) && b.EnteredFromPaperAt >= start && b.EnteredFromPaperAt < end && b.FinalizedAt < start && b.BillNumber != null)
            .Select(b => new { b.BillNumber, b.FinalizedAt, b.EnteredFromPaperAt, b.NetAmount })
            .ToListAsync(ct);
        if (bills.Count == 0)
        {
            return [];
        }

        var closed = await filings.Select(f => new { f.Year, f.Month, f.Arn, f.RecordedAt }).ToListAsync(ct);
        return bills
            .Select(b => (Bill: b, Date: BillingTime.LocalDate(b.FinalizedAt!.Value)))
            .Select(x => (x.Bill, x.Date, Filed: closed.FirstOrDefault(f => f.Year == x.Date.Year && f.Month == x.Date.Month && f.RecordedAt <= x.Bill.EnteredFromPaperAt)))
            .Where(x => x.Filed is not null)
            .OrderBy(x => x.Date).ThenBy(x => x.Bill.BillNumber, StringComparer.Ordinal)
            .Select(x => new Gstr1LateEntry(x.Bill.BillNumber!, x.Date, x.Bill.NetAmount, x.Filed!.Year, x.Filed.Month, x.Filed.Arn, BillingTime.LocalDate(x.Bill.EnteredFromPaperAt!.Value)))
            .ToList();
    }

    public async Task<Result<Gstr3bReturn>> Gstr3bAsync(int year, int month, CancellationToken ct, GstRegistrationKind registration = GstRegistrationKind.Hospital)
    {
        var gstr1 = await Gstr1Async(year, month, ct, registration);
        if (gstr1.IsFailure)
        {
            return gstr1.Error!;
        }

        var scope = (await GstScopes.ResolveAsync(db, settings, currentUser.FacilityId, registration, ct)).Value;
        var (from, to) = Month(year, month);
        var bought = new List<GstPurchase>();
        foreach (var source in purchases)
        {
            // The input tax of goods bought for the pharmacy under its own GSTIN is the pharmacy's credit, not the hospital's.
            bought.AddRange((await source.InwardAsync(scope.Facilities, from, to, ct)).Where(p => scope.Holds(p.BuyerGstin)));
        }

        return GstReturnBuilder.Gstr3b(gstr1.Value, bought);
    }

    public async Task<Result<(string FileName, JsonObject Json)>> Gstr1JsonAsync(int year, int month, CancellationToken ct, GstRegistrationKind registration = GstRegistrationKind.Hospital)
    {
        var gstr1 = await Gstr1Async(year, month, ct, registration);
        return gstr1.IsFailure
            ? gstr1.Error!
            : ($"GSTR1_{gstr1.Value.Gstin}_{gstr1.Value.Period}.json", GstReturnBuilder.Gstr1Json(gstr1.Value));
    }

    private static (DateOnly From, DateOnly To) Month(int year, int month)
    {
        var from = new DateOnly(year, month, 1);
        return (from, from.AddMonths(1).AddDays(-1));
    }
}

/// <summary>
/// Billing's outward documents for the GST returns: finalized bills (a bill to a payer registered for GST is a B2B
/// invoice to it, as for the e-invoice), credit notes (not write-offs, nor notes issued after the bill's GST could be
/// reduced) and debit notes. A line with GST is taxable; a line without is an exempt healthcare service.
/// </summary>
internal sealed class BillingGstReturnSource(HospitalDbContext db, IEnumerable<IVoidedDocumentNumbers> voided) : IGstReturnSource
{
    public async Task<IReadOnlyList<GstReturnDocument>> OutwardAsync(IReadOnlyCollection<Guid> facilityIds, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var (start, end) = BillingTime.Range(from, to);
        var payers = await db.Set<Payer>().AsNoTracking().Select(p => new { p.Id, p.Name, p.Gstin }).ToDictionaryAsync(p => p.Id, ct);
        var documents = new List<GstReturnDocument>();

        var bills = await db.Set<Bill>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(b => b.Lines)
            .Where(b => facilityIds.Contains(b.FacilityId) && b.Status != BillStatus.Draft && b.FinalizedAt >= start && b.FinalizedAt < end && b.BillNumber != null)
            .ToListAsync(ct);
        foreach (var bill in bills)
        {
            var payer = bill.PayerId is { } pid ? payers.GetValueOrDefault(pid) : null;

            // A line the bill collects for the pharmacy's own GSTIN is the pharmacy's supply, on its own invoice and in its own
            // returns: it is no supply of the hospital's, exempt or taxable, and leaves the bill's value here.
            var own = bill.Lines.Where(l => l.SupplierGstin is null).ToList();
            documents.Add(new GstReturnDocument(
                "bill", bill.Id, GstDocumentKind.Invoice, bill.BillNumber!, BillingTime.LocalDate(bill.FinalizedAt!.Value), payer?.Gstin,
                payer?.Gstin is not null ? payer.Name : "Patient", bill.PlaceOfSupply ?? string.Empty, bill.NetAmount - Collected(bill.Lines),
                bill.Status is BillStatus.Cancelled or BillStatus.Refunded,
                own.OrderBy(l => l.SortOrder).Select(l => Line(l.SacCode, l.Description, l.TaxRate, l.TaxableAmount, l.IgstAmount, l.CgstAmount, l.SgstAmount)).ToList(),
                bill.Type == BillType.InPatient ? "IP bills" : "OP bills"));
        }

        var credits = await (
                from c in db.Set<CreditNote>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(c => c.Lines)
                join b in db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on c.BillId equals b.Id
                where facilityIds.Contains(c.FacilityId) && c.Kind != CreditNoteKind.WriteOff && c.IssuedAt >= start && c.IssuedAt < end
                select new { Note = c, b.PayerId, b.BillNumber, b.FinalizedAt, b.NetAmount, b.PlaceOfSupply })
            .ToListAsync(ct);
        // The lines of the hospital's notes that credit or raise a line collected for the pharmacy: the pharmacy's own credit
        // note (a ward return) reports that, so the hospital's note leaves it out.
        var noteBillLines = credits.SelectMany(c => c.Note.Lines.Select(l => l.BillLineId)).ToList();
        var collectedLines = noteBillLines.Count == 0
            ? []
            : (await db.Set<BillLine>().AsNoTracking().Where(l => noteBillLines.Contains(l.Id) && l.SupplierGstin != null).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
        foreach (var c in credits)
        {
            var payer = c.PayerId is { } pid ? payers.GetValueOrDefault(pid) : null;
            var own = c.Note.Lines.Where(l => !collectedLines.Contains(l.BillLineId)).ToList();
            if (own.Count == 0 && c.Note.Lines.Count > 0)
            {
                // A note only of lines collected for the pharmacy is no document of the hospital's GSTIN.
                continue;
            }

            // A note issued after the bill's GST could be reduced lowers no GST: it is not a GST credit note.
            var lines = c.Note.GstTimeBarred ? [] : own.OrderBy(l => l.SortOrder)
                .Select(l => Line(l.SacCode, l.Description, l.GstRate, l.TaxableAmount, l.IgstAmount, l.CgstAmount, l.SgstAmount)).ToList();
            var amount = c.Note.Amount - c.Note.Lines.Where(l => collectedLines.Contains(l.BillLineId)).Sum(l => l.Amount);
            documents.Add(new GstReturnDocument(
                "creditnote", c.Note.Id, GstDocumentKind.CreditNote, c.Note.Number, BillingTime.LocalDate(c.Note.IssuedAt), payer?.Gstin,
                payer?.Gstin is not null ? payer.Name : "Patient", c.PlaceOfSupply ?? string.Empty, amount, IsCancelled: false, lines, "Credit notes",
                c.BillNumber, c.FinalizedAt is { } f ? BillingTime.LocalDate(f) : null, c.NetAmount, c.PlaceOfSupply));
        }

        var debits = await (
                from n in db.Set<DebitNote>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(n => n.Lines)
                join b in db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on n.BillId equals b.Id
                where facilityIds.Contains(n.FacilityId) && n.IssuedAt >= start && n.IssuedAt < end
                select new { Note = n, b.PayerId, b.BillNumber, b.FinalizedAt, b.NetAmount, b.PlaceOfSupply })
            .ToListAsync(ct);
        // A debit note cannot raise a line collected for the pharmacy (DebitNoteService); one raised before the pharmacy had its
        // own GSTIN never named one. Any such line is still left out, as on credit notes, so the hospital reports only its own.
        var debitBillLines = debits.SelectMany(d => d.Note.Lines.Select(l => l.BillLineId)).ToList();
        var collectedDebitLines = debitBillLines.Count == 0
            ? []
            : (await db.Set<BillLine>().AsNoTracking().Where(l => debitBillLines.Contains(l.Id) && l.SupplierGstin != null).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
        foreach (var d in debits)
        {
            var payer = d.Note.Party == DebitNoteParty.Payer && d.PayerId is { } pid ? payers.GetValueOrDefault(pid) : null;
            var own = d.Note.Lines.Where(l => !collectedDebitLines.Contains(l.BillLineId)).ToList();
            if (own.Count == 0 && d.Note.Lines.Count > 0)
            {
                continue;
            }

            documents.Add(new GstReturnDocument(
                "debitnote", d.Note.Id, GstDocumentKind.DebitNote, d.Note.Number, BillingTime.LocalDate(d.Note.IssuedAt), payer?.Gstin,
                payer?.Gstin is not null ? payer.Name : "Patient", d.PlaceOfSupply ?? string.Empty,
                d.Note.Amount - d.Note.Lines.Where(l => collectedDebitLines.Contains(l.BillLineId)).Sum(l => l.Amount), IsCancelled: false,
                own.OrderBy(l => l.SortOrder).Select(l => Line(l.SacCode, l.Description, l.GstRate, l.TaxableAmount, l.IgstAmount, l.CgstAmount, l.SgstAmount)).ToList(),
                "Debit notes", d.BillNumber, d.FinalizedAt is { } f ? BillingTime.LocalDate(f) : null, d.NetAmount, d.PlaceOfSupply));
        }

        // GSTR-1 table 13, "Documents issued during the tax period": per nature and series, Sr. No. From and To, Total number,
        // Cancelled and Net issued (Form GSTR-1). A bill number reserved for a downtime and voided unused lies inside the
        // series' From–To range without a bill: it is counted in Total and in Cancelled, so Net issued is what was billed.
        var series = new Dictionary<string, string>(StringComparer.Ordinal) { [BillingNumberSeries.OpBill.Key] = "OP bills", [BillingNumberSeries.IpBill.Key] = "IP bills" };
        foreach (var source in voided)
        {
            foreach (var number in await source.VoidedAsync(facilityIds, from, to, ct))
            {
                if (series.TryGetValue(number.SeriesKey, out var name))
                {
                    documents.Add(new GstReturnDocument("voided", Guid.Empty, GstDocumentKind.Invoice, number.Number, number.VoidedOn, null, "Voided unused", string.Empty, 0m,
                        true, [], name));
                }
            }
        }

        return documents;
    }

    /// <summary>What a bill collects for the pharmacy's own GSTIN (<see cref="BillLine.SupplierGstin"/>): no supply of the hospital's.</summary>
    internal static decimal Collected(IEnumerable<BillLine> lines) => lines.Where(l => l.SupplierGstin is not null).Sum(l => l.NetAmount);

    /// <summary>A service line: taxable when it carries GST, otherwise an exempt healthcare service; services have no quantity in table 12.</summary>
    private static GstReturnLine Line(string? sac, string description, decimal rate, decimal taxable, decimal igst, decimal cgst, decimal sgst) =>
        new(sac, description, IsService: true, "NA", 0m, rate, rate > 0m ? GstSupplyKind.Taxable : GstSupplyKind.Exempt, taxable, igst, cgst, sgst);
}
