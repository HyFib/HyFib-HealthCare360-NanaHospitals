using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Approvals;

namespace HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

/// <summary>
/// RPT-43: who did what to the pharmacy's, purchase's and stores' documents in the period. It is built from those documents' own
/// records (status, cancelled at and why, posted by, recorded by) and from the approvals of item price changes, and reads no row of
/// the audit trail at all: no patient-access event, no event about a patient, and no patient column of any document (an invoice
/// is listed by number, store and value, never by its customer). So it shows no more than the audit log does to those who hold
/// admin.audit.read, and nothing about a patient. Who cancelled a document is the member of staff who last changed it, which for a
/// cancelled document is the person who cancelled it.
/// </summary>
internal sealed class PharmacyAuditReport : ReportDefinition
{
    private const string ItemPriceKind = ItemPriceApprovals.Kind;

    public override ReportDescriptor Descriptor { get; } = new(
        "pharmacy-audit-report",
        "Audit report",
        ReportCategory.Mis,
        "Who did what to the pharmacy's, purchase's and stores' documents in the period: invoices cancelled, sales and purchase returns, item price changes, stock adjustments and write-offs, goods receipts posted, debit notes and supplier payments.",
        "Read from the documents' own records, not from the audit trail, and no patient is named or identified: an invoice is listed by number and value only. Each row is one event: when it happened, what, the document, the store, the member of staff and the reason or note they gave. " +
        "A cancellation is by the member of staff who last changed the document. Item price changes are the maker-checker requests for an item's GST rate or ceiling price: asked, then approved or refused.",
        Audience.PharmacyOperations,
        [P.Period(ReportPeriods.Last7Days), P.Facility(), P.Store()],
        [
            C.DateTime("when", "When"),
            C.Text("event", "Event"),
            C.Text("document", "Document"),
            C.Text("store", "Store"),
            C.Text("by", "Done by"),
            C.Text("detail", "Reason or note"),
            C.Money("amount", "Amount"),
        ],
        null,
        DefaultSort: "when");

    private sealed record Event(DateTimeOffset At, string Kind, string Document, Guid? StoreId, Guid? UserId, string? UserName, string? Detail, decimal? Amount);

    private sealed record AdjustmentRow(
        string Number, Guid StoreId, AdjustmentReason Reason, string? Remarks, AdjustmentStatus Status, DateTimeOffset RequestedAt, Guid? RequestedBy, DateTimeOffset? DecidedAt, Guid? DecidedBy,
        string? RejectReason, decimal NetValue);

    private sealed record PriceRow(string Summary, string RequestedByName, DateTimeOffset RequestedAt, ApprovalStatus Status, string? DecidedByName, DateTimeOffset? DecidedAt, string? DecisionNote);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (start, end, storeId) = (ctx.Args.Start, ctx.Args.End, ctx.Args.StoreId);
        var db = ctx.Db;
        var events = new List<Event>();

        events.AddRange(await ctx.ListAsync(
            db.Set<PharmacySale>().NotRemoved().AsNoTracking()
                .Where(s => s.Status == SaleStatus.Cancelled && s.CancelledAt >= start && s.CancelledAt < end && (storeId == null || s.StoreId == storeId))
                .Select(s => new Event(s.CancelledAt!.Value, "Sales invoice cancelled", s.InvoiceNumber, s.StoreId, s.UpdatedBy, null, s.CancelReason, s.NetAmount)),
            ct));

        events.AddRange(await ctx.ListAsync(
            from r in db.Set<PharmacySaleReturn>().NotRemoved().AsNoTracking()
            join s in db.Set<PharmacySale>().NotRemoved() on r.SaleId equals s.Id
            where r.ReturnedAt >= start && r.ReturnedAt < end && (storeId == null || s.StoreId == storeId)
            select new Event(r.ReturnedAt, "Sales return", r.ReturnNumber, s.StoreId, r.CreatedBy, null, "Against " + s.InvoiceNumber + ": " + r.Reason, r.RefundAmount),
            ct));

        var adjustments = await ctx.ListAsync(
            db.Set<StockAdjustment>().NotRemoved().AsNoTracking()
                .Where(a => ((a.RequestedAt >= start && a.RequestedAt < end) || (a.DecidedAt != null && a.DecidedAt >= start && a.DecidedAt < end)) && (storeId == null || a.StoreId == storeId))
                .Select(a => new AdjustmentRow(a.Number, a.StoreId, a.Reason, a.Remarks, a.Status, a.RequestedAt, a.RequestedByUserId, a.DecidedAt, a.DecidedByUserId, a.RejectReason, a.NetValue)),
            ct);
        foreach (var a in adjustments)
        {
            var writeOff = a.Reason is AdjustmentReason.Expiry or AdjustmentReason.Damage or AdjustmentReason.Breakage or AdjustmentReason.Loss or AdjustmentReason.Theft;
            var what = writeOff ? "Stock write-off" : "Stock adjustment";
            var detail = $"{Labels.Humanize(a.Reason.ToString())}{(string.IsNullOrWhiteSpace(a.Remarks) ? string.Empty : ": " + a.Remarks)}";
            if (a.RequestedAt >= start && a.RequestedAt < end)
            {
                events.Add(new Event(a.RequestedAt, $"{what} raised", a.Number, a.StoreId, a.RequestedBy, null, detail, a.NetValue));
            }

            if (a.DecidedAt is { } decidedAt && decidedAt >= start && decidedAt < end && a.Status != AdjustmentStatus.PendingApproval)
            {
                var approved = a.Status == AdjustmentStatus.Approved;
                events.Add(new Event(decidedAt, $"{what} {(approved ? "approved" : "refused")}", a.Number, a.StoreId, a.DecidedBy, null, approved ? detail : a.RejectReason, a.NetValue));
            }
        }

        events.AddRange(await ctx.ListAsync(
            db.Set<GoodsReceiptNote>().NotRemoved().AsNoTracking()
                .Where(g => g.Status == GoodsReceiptStatus.Posted && g.PostedAt >= start && g.PostedAt < end && (storeId == null || g.StoreId == storeId))
                .Select(g => new Event(g.PostedAt!.Value, "Goods receipt posted", g.Number, g.StoreId, g.PostedByUserId, null, "Supplier invoice " + g.VendorInvoiceNumber, g.NetAmount)),
            ct));
        events.AddRange(await ctx.ListAsync(
            db.Set<GoodsReceiptNote>().NotRemoved().AsNoTracking()
                .Where(g => g.Status == GoodsReceiptStatus.Cancelled && g.CancelledAt >= start && g.CancelledAt < end && (storeId == null || g.StoreId == storeId))
                .Select(g => new Event(g.CancelledAt!.Value, "Goods receipt cancelled", g.Number, g.StoreId, g.UpdatedBy, null, g.CancelReason, g.NetAmount)),
            ct));

        events.AddRange(await ctx.ListAsync(
            db.Set<VendorDebitNote>().NotRemoved().AsNoTracking()
                .Where(n => n.Status == VendorDocumentStatus.Posted && n.PostedAt >= start && n.PostedAt < end && (storeId == null || n.StoreId == storeId))
                .Select(n => new Event(n.PostedAt!.Value, "Debit note posted", n.Number, n.StoreId, n.PostedByUserId, null, n.Reason, n.TotalAmount)),
            ct));
        events.AddRange(await ctx.ListAsync(
            db.Set<VendorDebitNote>().NotRemoved().AsNoTracking()
                .Where(n => n.Status == VendorDocumentStatus.Cancelled && n.CancelledAt >= start && n.CancelledAt < end && (storeId == null || n.StoreId == storeId))
                .Select(n => new Event(n.CancelledAt!.Value, "Debit note cancelled", n.Number, n.StoreId, n.UpdatedBy, null, n.CancelReason, n.TotalAmount)),
            ct));

        events.AddRange(await ctx.ListAsync(
            db.Set<VendorPayment>().NotRemoved().AsNoTracking()
                .Where(p => p.CreatedAt >= start && p.CreatedAt < end)
                .Select(p => new Event(p.CreatedAt, "Supplier payment recorded", p.Number, null, p.RecordedByUserId, null, p.Remarks, p.Amount)),
            ct));
        events.AddRange(await ctx.ListAsync(
            db.Set<VendorPayment>().NotRemoved().AsNoTracking()
                .Where(p => p.Status == VendorPaymentStatus.Cancelled && p.CancelledAt >= start && p.CancelledAt < end)
                .Select(p => new Event(p.CancelledAt!.Value, "Supplier payment cancelled", p.Number, null, p.UpdatedBy, null, p.CancelReason, p.Amount)),
            ct));

        // An item's GST rate or ceiling price is changed by two people: the request and its decision are what happened to the price.
        var prices = await ctx.ListAsync(
            db.Set<ApprovalRequest>().AsNoTracking()
                .Where(r => r.Kind == ItemPriceKind && ((r.RequestedAt >= start && r.RequestedAt < end) || (r.DecidedAt != null && r.DecidedAt >= start && r.DecidedAt < end)))
                .Select(r => new PriceRow(r.Summary, r.RequestedByName, r.RequestedAt, r.Status, r.DecidedByName, r.DecidedAt, r.DecisionNote)),
            ct);
        foreach (var r in prices)
        {
            if (r.RequestedAt >= start && r.RequestedAt < end)
            {
                events.Add(new Event(r.RequestedAt, "Item price change asked", "Item price", null, null, r.RequestedByName, r.Summary, null));
            }

            if (r.DecidedAt is { } decidedAt && decidedAt >= start && decidedAt < end && r.Status is ApprovalStatus.Approved or ApprovalStatus.Rejected)
            {
                events.Add(new Event(decidedAt, r.Status == ApprovalStatus.Approved ? "Item price change approved" : "Item price change refused", "Item price", null, null, r.DecidedByName,
                    string.IsNullOrWhiteSpace(r.DecisionNote) ? r.Summary : r.DecisionNote, null));
            }
        }

        var ordered = events.OrderBy(e => e.At).ThenBy(e => e.Kind, StringComparer.Ordinal).ThenBy(e => e.Document, StringComparer.Ordinal).ToList();
        var truncated = ordered.Count > ctx.RowCap;
        if (truncated)
        {
            ordered = ordered.Take(ctx.RowCap).ToList();
        }

        var users = await Names.UsersAsync(ctx, ordered.Select(e => e.UserId), ct);
        var stores = await Names.StoresAsync(ctx, ordered.Select(e => e.StoreId), ct);
        var rows = ordered
            .Select(e => new object?[]
            {
                e.At, e.Kind, e.Document, e.StoreId is null ? null : Labels.Name(stores, e.StoreId), e.UserName ?? (e.UserId is { } id ? Labels.Name(users, id) : "Not recorded"), e.Detail, e.Amount,
            })
            .ToList();

        return new ReportData(rows)
        {
            Truncated = truncated,
            Summary =
            [
                new("events", "Events", ordered.Count, ReportValueType.Integer),
                new("cancelled", "Documents cancelled", ordered.Count(e => e.Kind.EndsWith("cancelled", StringComparison.Ordinal)), ReportValueType.Integer),
                new("adjustments", "Stock adjustments and write-offs raised", ordered.Count(e => e.Kind.EndsWith("raised", StringComparison.Ordinal)), ReportValueType.Integer),
            ],
        };
    }
}
