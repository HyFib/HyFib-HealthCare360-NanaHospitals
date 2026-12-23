using System.Globalization;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>Bill look-ups and DTO mapping shared by the staff screens, the portal and other billing services.</summary>
internal static class BillQueries
{
    /// <summary>Tracked bill with its lines (for changes).</summary>
    public static Task<Bill?> LoadAsync(HospitalDbContext db, Guid billId, CancellationToken ct) =>
        db.Set<Bill>().Include(b => b.Lines).FirstOrDefaultAsync(b => b.Id == billId, ct);

    public static IQueryable<BillRow> Rows(IQueryable<Bill> bills) => bills.Select(b => new BillRow(
        b.Id, b.BillNumber, b.Type, b.IsFinalBill, b.Status, b.PatientId, b.VisitId, b.AdmissionId, b.PayerType, b.PayerId,
        b.NetAmount, b.PatientAmount, b.PayerAmount, b.PaidAmount, b.DueAmount, b.CreatedAt, b.FinalizedAt, b.OpKind));

    public static async Task<PagedResult<BillListItem>> ToListAsync(HospitalDbContext db, PagedResult<BillRow> page, TimeProvider time, CancellationToken ct)
    {
        var items = await ToListItemsAsync(db, page.Items, time, ct);
        return new PagedResult<BillListItem>(items, page.Page, page.PageSize, page.TotalCount);
    }

    public static async Task<IReadOnlyList<BillListItem>> ToListItemsAsync(HospitalDbContext db, IReadOnlyList<BillRow> rows, TimeProvider time, CancellationToken ct)
    {
        var patients = await PatientQueries.SummariesAsync(db, rows.Select(r => r.PatientId), BillingTime.Today(time), fullContacts: false, ct);
        var payerIds = rows.Where(r => r.PayerId is not null).Select(r => r.PayerId!.Value).Distinct().ToList();
        var payers = await db.Set<Payer>().Where(p => payerIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        return rows.Select(r =>
        {
            var patient = patients.GetValueOrDefault(r.PatientId);
            return new BillListItem(
                r.Id, r.BillNumber, r.Type, r.IsFinalBill, r.Status, r.PatientId, patient?.Uhid, patient?.FullName, r.VisitId, r.AdmissionId,
                r.PayerType, r.PayerId, r.PayerId is { } id ? payers.GetValueOrDefault(id) : null, r.NetAmount, r.PatientAmount, r.PayerAmount,
                r.PaidAmount, r.DueAmount, r.CreatedAt, r.FinalizedAt, r.OpKind);
        }).ToList();
    }

    /// <summary>
    /// For a bill entered from paper after its month's GSTR-1 was recorded as filed: that it is not in the filed return and
    /// is to be reported as an amendment in the next one. Null otherwise, and for a month whose filing is not recorded.
    /// </summary>
    internal static async Task<string?> LateForFiledReturnAsync(HospitalDbContext db, Bill bill, CancellationToken ct)
    {
        if (bill.EnteredFromPaperAt is not { } entered || bill.FinalizedAt is not { } finalized)
        {
            return null;
        }

        var own = await db.Set<Facility>().AsNoTracking().IgnoreQueryFilters().Where(f => f.Id == bill.FacilityId).Select(f => f.Gstin).FirstOrDefaultAsync(ct);
        if (Gstin.Normalize(own) is not { } gstin)
        {
            return null;
        }

        var date = BillingTime.LocalDate(finalized);
        var filing = await db.Set<GstReturnFiling>().AsNoTracking()
            .FirstOrDefaultAsync(f => f.Gstin == gstin && f.ReturnType == GstReturnFiling.Gstr1 && f.Year == date.Year && f.Month == date.Month && f.RecordedAt <= entered, ct);
        return filing is null
            ? null
            : string.Create(CultureInfo.InvariantCulture,
                $"This bill is dated {date:d MMM yyyy}, but GSTR-1 for {GstFilingService.Words((date.Year, date.Month))} was already filed (ARN {filing.Arn}, {filing.FiledOn:d MMM yyyy}). It is not in that return: report it as an amendment (B2BA or B2CSA) in the next GSTR-1.");
    }

    /// <summary>
    /// The bill as the screens and every print of it see it, its e-invoice as the register says now
    /// (<see cref="IEInvoiceRegister.PrintAsync"/>): the live IRN, or why a bill due one has none.
    /// </summary>
    public static async Task<BillDetail?> DetailAsync(HospitalDbContext db, Guid billId, TimeProvider time, IEInvoiceRegister einvoices, CancellationToken ct)
    {
        var bill = await db.Set<Bill>().AsNoTracking().Include(b => b.Lines).FirstOrDefaultAsync(b => b.Id == billId, ct);
        if (bill is null)
        {
            return null;
        }

        var patient = (await PatientQueries.SummariesAsync(db, [bill.PatientId], BillingTime.Today(time), fullContacts: false, ct)).GetValueOrDefault(bill.PatientId);
        var payerName = bill.PayerId is { } payerId ? await db.Set<Payer>().Where(p => p.Id == payerId).Select(p => p.Name).FirstOrDefaultAsync(ct) : null;
        var planName = bill.TariffPlanId is { } planId ? await db.Set<TariffPlan>().Where(p => p.Id == planId).Select(p => p.Name).FirstOrDefaultAsync(ct) : null;
        var practitionerIds = bill.Lines.Where(l => l.PractitionerId is not null).Select(l => l.PractitionerId!.Value).Distinct().ToList();
        var practitioners = await db.Set<Practitioner>().Where(p => practitionerIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);

        var receipts = await db.Set<Receipt>().AsNoTracking().Include(r => r.Payments).Where(r => r.BillId == billId).OrderBy(r => r.ReceivedAt).ToListAsync(ct);
        var reversed = await ReversedAsync(db, receipts.Select(r => r.Id).ToList(), ct);
        var refunds = await db.Set<Refund>().AsNoTracking().Where(r => r.BillId == billId).OrderBy(r => r.RequestedAt).ToListAsync(ct);
        var credits = await db.Set<CreditNote>().AsNoTracking().Include(c => c.Lines).Where(c => c.BillId == billId).OrderBy(c => c.IssuedAt).ToListAsync(ct);
        var creditIds = credits.Select(c => c.Id).ToList();
        var creditIrns = (await db.Set<EInvoice>().AsNoTracking()
                .Where(e => e.Source == CreditNoteEInvoiceSource.Key && creditIds.Contains(e.SourceId) && e.Status == EInvoiceStatus.Registered)
                .ToListAsync(ct))
            .ToDictionary(e => e.SourceId);
        var debits = await db.Set<DebitNote>().AsNoTracking().Include(n => n.Lines).Where(n => n.BillId == billId).OrderBy(n => n.IssuedAt).ToListAsync(ct);
        var debitIds = debits.Select(n => n.Id).ToList();
        var debitIrns = (await db.Set<EInvoice>().AsNoTracking()
                .Where(e => e.Source == DebitNoteEInvoiceSource.Key && debitIds.Contains(e.SourceId) && e.Status == EInvoiceStatus.Registered)
                .ToListAsync(ct))
            .ToDictionary(e => e.SourceId);
        var pending = await db.Set<DiscountApproval>().AsNoTracking()
            .Where(a => a.BillId == billId && a.Status == DiscountApprovalStatus.Pending)
            .OrderByDescending(a => a.RequestedAt)
            .FirstOrDefaultAsync(ct);

        var package = await PackageSummaryAsync(db, bill, ct);
        var lines = bill.Lines.OrderBy(l => l.SortOrder)
            .Select(l => LineDto(l, l.PractitionerId is { } pid ? practitioners.GetValueOrDefault(pid) : null))
            .ToList();
        if (bill.Type == BillType.InPatient)
        {
            lines = await UnderHeadsAsync(db, lines, ct);
        }

        var einvoice = await einvoices.PrintAsync(BillEInvoiceSource.Key, bill.Id, ct);
        return new BillDetail(
            bill.Id, bill.BillNumber, bill.Type, bill.IsFinalBill, bill.Status, bill.FacilityId, bill.PatientId, patient?.Uhid, patient?.FullName,
            bill.VisitId, bill.AdmissionId, bill.IpAccountId, bill.PayerType, bill.PayerId, payerName, bill.TariffPlanId, planName, bill.PolicyId,
            bill.PreAuthorizationId, bill.CoPayPercent, bill.PayerCoverageLimit, bill.BillDiscountPercent, bill.BillDiscountValue, bill.DiscountReason,
            bill.ApprovedDiscountAmount, bill.GrossAmount, bill.PackageCoveredAmount, bill.TariffDiscountAmount, bill.LineDiscountAmount,
            bill.BillDiscountAmount, bill.DiscountAmount, bill.TaxableAmount, bill.CgstAmount, bill.SgstAmount, bill.IgstAmount,
            bill.PlaceOfSupply, bill.IsInterState, bill.TaxAmount, bill.RoundOffAmount,
            bill.NetAmount, bill.PayerAmount, bill.PatientAmount, bill.CoPayAmount, bill.NonPayableAmount, bill.PaidAmount, bill.RefundedAmount,
            bill.CreditAmount, bill.DueAmount, bill.RefundableAmount, bill.PayerSettledAmount, bill.PayerDisallowedAmount,
            IsTaxInvoice: bill.Lines.Any(l => l.TaxAmount > 0), bill.CreatedAt, bill.FinalizedAt, bill.CancelledAt, bill.CancelReason, bill.Notes, lines,
            receipts.Select(r => ToSummary(r, reversed.GetValueOrDefault(r.Id))).ToList(),
            refunds.Select(r => new RefundSummary(r.Id, r.RefundNumber, r.Amount, r.Status, r.Mode, r.RequestedAt, r.PaidAt)).ToList(),
            credits.Select(c => ToDto(c, creditIrns.GetValueOrDefault(c.Id))).ToList(),
            pending is null ? null : ToDto(pending, bill.BillNumber, patient?.Uhid, patient?.FullName),
            package,
            bill.Version,
            einvoice.Stamp,
            bill.FreeTreatmentReason,
            bill.FreeTreatmentAmount,
            debits.Select(n => new DebitNoteDto(
                n.Id, n.Number, n.Party, n.Amount, n.TaxableAmount, n.GstAmount, n.Reason, n.IssuedAt, n.IssuedByName, n.RequestedByName,
                n.Lines.OrderBy(l => l.SortOrder)
                    .Select(l => new DebitNoteLineDto(l.BillLineId, l.Description, l.SacCode, l.GstRate, l.Amount, l.TaxableAmount, l.CgstAmount, l.SgstAmount, l.IgstAmount))
                    .ToList(),
                debitIrns.TryGetValue(n.Id, out var irn) ? EInvoiceService.Stamp(irn) : null)).ToList(),
            bill.DebitAmount,
            bill.PayerDebitAmount,
            await LateForFiledReturnAsync(db, bill, ct),
            einvoice.Missing,
            (await ReturnCreditService.PendingAsync(db, bill, ct))
                .Select(c => new ReturnToCreditDto(c.Id, c.Description, -c.Quantity, -c.NetAmount, c.ServiceDate)).ToList(),
            VisitNumber: bill.Type == BillType.OutPatient && bill.VisitId is { } visitId
                ? await db.Set<Visit>().Where(v => v.Id == visitId).Select(v => v.VisitNumber).FirstOrDefaultAsync(ct)
                : null,
            AdmissionNumber: bill.IpAccountId is { } accountId
                ? await db.Set<IpAccount>().Where(a => a.Id == accountId).Select(a => a.AdmissionNumber).FirstOrDefaultAsync(ct)
                : null,
            OpKind: bill.OpKind,
            VisitBills: bill.Type == BillType.OutPatient ? await OtherBillsOfVisitAsync(db, bill, ct) : null);
    }

    private static async Task<IReadOnlyList<VisitBillDto>> OtherBillsOfVisitAsync(HospitalDbContext db, Bill bill, CancellationToken ct)
    {
        var others = db.Set<Bill>().AsNoTracking()
            .Where(b => b.Id != bill.Id && b.PatientId == bill.PatientId && b.Type == BillType.OutPatient && b.VisitId == bill.VisitId
                && b.Status != BillStatus.Cancelled && b.Status != BillStatus.Refunded);
        if (bill.VisitId is null)
        {
            // Nothing ties the bills made without a visit together, so only what is still open is offered.
            others = others.Where(b => b.Status == BillStatus.Draft && b.OpKind != OpBillKind.Whole);
        }

        return await others.OrderBy(b => b.CreatedAt)
            .Select(b => new VisitBillDto(b.Id, b.BillNumber, b.OpKind, b.Status, b.Lines.Count, b.PatientAmount, b.DueAmount))
            .ToListAsync(ct);
    }

    /// <summary>A credit note with the lines it corrects, their GST, and its IRN when it is a registered e-invoice.</summary>
    internal static CreditNoteDto ToDto(CreditNote note, EInvoice? irn) => new(
        note.Id, note.Number, note.Kind, note.Amount, note.Reason, note.IssuedAt, note.IssuedByName, note.RequestedByName,
        note.TaxableAmount, note.GstAmount, note.GstTimeBarred,
        note.Lines.OrderBy(l => l.SortOrder)
            .Select(l => new CreditNoteLineDto(l.BillLineId, l.Description, l.SacCode, l.GstRate, l.Amount, l.TaxableAmount, l.CgstAmount, l.SgstAmount, l.IgstAmount))
            .ToList(),
        irn is null ? null : EInvoiceService.Stamp(irn));

    /// <summary>The lines of a stay's bill, each with the head it is listed under (<see cref="BillHeads"/>).</summary>
    private static async Task<List<BillLineDto>> UnderHeadsAsync(HospitalDbContext db, List<BillLineDto> lines, CancellationToken ct)
    {
        // Whether billing charged a bed as a critical-care room is on its charge.
        var chargeIds = lines.Select(l => l.ChargeId).ToList();
        var rooms = await db.Set<Charge>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(c => chargeIds.Contains(c.Id) && c.Room != null)
            .ToDictionaryAsync(c => c.Id, c => c.Room, ct);
        var heads = BillHeads.Assign([.. lines.Select(l => new ClaimLine(l.ServiceCode, l.Category, rooms.GetValueOrDefault(l.ChargeId), l.ServiceDate))]);
        return [.. lines.Select((line, i) => line with { Head = heads[i] })];
    }

    /// <summary>A bill's line as the screens and every print of it see it, its doctor named.</summary>
    internal static BillLineDto LineDto(BillLine l, string? practitionerName) => new(
        l.Id, l.ChargeId, l.ServiceItemId, l.ServiceCode, l.Description, l.Category, l.SacCode, l.Quantity, l.UnitPrice, l.GrossAmount,
        l.PackageCoveredAmount, l.TariffDiscountAmount, l.LineDiscountAmount, l.BillDiscountShare, l.TaxRate, l.TaxableAmount, l.CgstAmount,
        l.SgstAmount, l.IgstAmount, l.NetAmount, l.IsDiscountAllowed, l.IsPayerPayable, l.PractitionerId, practitionerName, l.DepartmentId,
        l.ServiceDate, IsReturn: l.GrossAmount < 0, l.Device);

    /// <summary>
    /// The package a bill is priced at, compared with the services' actual charges: its own package, or the IP account's on a
    /// final bill. Reads the bill's lines as they are, so a final bill staged and not saved is summed as it stands.
    /// </summary>
    internal static async Task<BillPackageSummary?> PackageSummaryAsync(HospitalDbContext db, Bill bill, CancellationToken ct)
    {
        var packageId = bill.PackageId;
        if (packageId is null && bill.IsFinalBill && bill.IpAccountId is { } accountId)
        {
            packageId = await db.Set<IpAccount>().Where(a => a.Id == accountId).Select(a => a.PackageId).FirstOrDefaultAsync(ct);
        }

        if (packageId is not { } id)
        {
            return null;
        }

        var package = await db.Set<Package>().Where(p => p.Id == id).Select(p => new { p.Code, p.Name, p.ServiceItemId }).FirstOrDefaultAsync(ct);
        if (package is null)
        {
            return null;
        }

        var services = bill.Lines.Where(l => l.Category != ServiceCategory.Package).ToList();
        var actuals = services.Sum(l => l.GrossAmount);
        var covered = services.Sum(l => l.PackageCoveredAmount);
        var price = bill.Lines.Where(l => l.ServiceItemId == package.ServiceItemId).Sum(l => l.GrossAmount);
        return new BillPackageSummary(id, package.Code, package.Name, price, actuals, covered, actuals - covered);
    }

    public static ReceiptSummary ToSummary(Receipt r, decimal reversed) => new(r.Id, r.ReceiptNumber, r.Purpose, r.Amount, r.ModeSummary, r.ReceivedAt, reversed);

    /// <summary>What reversals took back from each of these receipts as money not received (receipts with none are left out).</summary>
    public static async Task<Dictionary<Guid, decimal>> ReversedAsync(HospitalDbContext db, IReadOnlyCollection<Guid> receiptIds, CancellationToken ct) =>
        receiptIds.Count == 0
            ? []
            : await db.Set<ReceiptReversal>().AsNoTracking().Where(x => receiptIds.Contains(x.ReceiptId))
                .GroupBy(x => x.ReceiptId)
                .Select(g => new { g.Key, Amount = g.Sum(x => x.Amount) })
                .ToDictionaryAsync(x => x.Key, x => x.Amount, ct);

    public static DiscountApprovalDto ToDto(DiscountApproval a, string? billNumber, string? uhid, string? patientName) => new(
        a.Id, a.BillId, billNumber, a.PatientId, uhid, patientName, a.RequestedAmount, a.DiscountBase, a.BillDiscountPercent, a.BillDiscountAmount,
        a.Reason, a.Status, a.RequestedByName, a.RequestedAt, a.DecidedBy, a.DecidedAt, a.Remarks);
}

internal sealed record BillRow(
    Guid Id,
    string? BillNumber,
    BillType Type,
    bool IsFinalBill,
    BillStatus Status,
    Guid PatientId,
    Guid? VisitId,
    Guid? AdmissionId,
    PayerType PayerType,
    Guid? PayerId,
    decimal NetAmount,
    decimal PatientAmount,
    decimal PayerAmount,
    decimal PaidAmount,
    decimal DueAmount,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinalizedAt,
    OpBillKind OpKind);
