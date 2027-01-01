using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

/// <summary>The books of purchases the pharmacy reports read (RPT-03..): posted supplier invoices (goods receipts) and posted purchase returns (debit notes).</summary>
internal static class PurchaseBooks
{
    /// <summary>Supplier invoices booked in the period (a goods receipt counts on the day it was received into stock).</summary>
    public static IQueryable<GoodsReceiptNote> Invoices(ReportContext ctx) =>
        ctx.Db.Set<GoodsReceiptNote>().NotRemoved().AsNoTracking()
            .Where(g => g.Status == GoodsReceiptStatus.Posted && g.ReceivedOn >= ctx.Args.From && g.ReceivedOn <= ctx.Args.To
                        && (ctx.Args.StoreId == null || g.StoreId == ctx.Args.StoreId) && (ctx.Args.VendorId == null || g.VendorId == ctx.Args.VendorId));

    /// <summary>Purchase returns posted in the period.</summary>
    public static IQueryable<VendorDebitNote> Returns(ReportContext ctx)
    {
        var (start, end, storeId, vendorId) = (ctx.Args.Start, ctx.Args.End, ctx.Args.StoreId, ctx.Args.VendorId);
        return ctx.Db.Set<VendorDebitNote>().NotRemoved().AsNoTracking()
            .Where(n => n.Status == VendorDocumentStatus.Posted && n.PostedAt >= start && n.PostedAt < end
                        && (storeId == null || n.StoreId == storeId) && (vendorId == null || n.VendorId == vendorId));
    }

    /// <summary>
    /// The lines of the supplier invoices booked in the period for the chosen item and manufacturer (and, as for the invoices, store and
    /// supplier). Quantity and free quantity are in purchase units (packs). <paramref name="filterManufacturer"/> false leaves the
    /// manufacturer to the caller, which groups the free-text names that differ only in case.
    /// </summary>
    public static IQueryable<PurchaseLine> Lines(ReportContext ctx, bool filterManufacturer = true)
    {
        var (itemId, manufacturer) = (ctx.Args.ItemId, filterManufacturer ? ctx.Args.Manufacturer : null);
        return from l in ctx.Db.Set<GoodsReceiptLine>().AsNoTracking()
               join g in Invoices(ctx) on l.GoodsReceiptNoteId equals g.Id
               join i in Items(ctx) on l.ItemId equals i.Id
               where (itemId == null || l.ItemId == itemId) && (manufacturer == null || i.Manufacturer == manufacturer)
               select new PurchaseLine
               {
                   GrnId = g.Id,
                   GrnNumber = g.Number,
                   VendorId = g.VendorId,
                   VendorInvoiceNumber = g.VendorInvoiceNumber,
                   VendorInvoiceDate = g.VendorInvoiceDate,
                   ReceivedOn = g.ReceivedOn,
                   ItemId = l.ItemId,
                   CategoryId = i.CategoryId,
                   Quantity = l.Quantity,
                   FreeQuantity = l.FreeQuantity,
                   UnitsPerPurchaseUnit = l.UnitsPerPurchaseUnit,
                   Rate = l.Rate,
                   TaxableAmount = l.TaxableAmount,
                   Gst = l.CgstAmount + l.SgstAmount + l.IgstAmount,
                   LineTotal = l.LineTotal,
               };
    }

    public static IQueryable<Vendor> Vendors(ReportContext ctx) => ctx.Db.Set<Vendor>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AsNoTracking();

    public static IQueryable<Item> Items(ReportContext ctx) => ctx.Db.Set<Item>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AsNoTracking();
}

/// <summary>A line of a supplier invoice booked in the period (<see cref="PurchaseBooks.Lines"/>).</summary>
internal sealed class PurchaseLine
{
    public Guid GrnId { get; init; }

    public string GrnNumber { get; init; } = string.Empty;

    public Guid VendorId { get; init; }

    public string VendorInvoiceNumber { get; init; } = string.Empty;

    public DateOnly? VendorInvoiceDate { get; init; }

    public DateOnly ReceivedOn { get; init; }

    public Guid ItemId { get; init; }

    public Guid? CategoryId { get; init; }

    public decimal Quantity { get; init; }

    public decimal FreeQuantity { get; init; }

    public decimal UnitsPerPurchaseUnit { get; init; }

    public decimal Rate { get; init; }

    public decimal TaxableAmount { get; init; }

    public decimal Gst { get; init; }

    public decimal LineTotal { get; init; }
}

/// <summary>RPT-03: the purchase register, one row per supplier invoice.</summary>
internal sealed class PurchaseRegisterReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "purchase-register",
        "Purchase report",
        ReportCategory.Purchase,
        "Every supplier invoice received into stock in the period, with its taxable value, CGST, SGST or IGST and total, by supplier and store.",
        "Goods receipts posted and received in the period (draft and cancelled receipts are left out). Taxable value is after trade discount; the invoice total is taxable value plus GST, the transportation the supplier charged and the rupee round-off. GST the supplier charged on the transportation is in the CGST and SGST (or IGST), as on its invoice. " +
        "Purchase returns are in the Purchase return report, and the supplier's running account in the Supplier ledger report.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store(), P.Vendor()],
        [
            C.Text("grn", "GRN no."),
            C.Date("receivedOn", "Received on"),
            C.Text("invoice", "Supplier invoice no."),
            C.Date("invoiceDate", "Invoice date"),
            C.Text("vendor", "Supplier"),
            C.Text("gstin", "Supplier GSTIN"),
            C.Text("store", "Store"),
            C.Money("gross", "Gross value"),
            C.Money("discount", "Discount"),
            C.Money("taxable", "Taxable value"),
            C.Money("cgst", "CGST"),
            C.Money("sgst", "SGST"),
            C.Money("igst", "IGST"),
            C.Money("transport", "Transportation"),
            C.Money("roundOff", "Round off"),
            C.Money("total", "Invoice total"),
        ],
        null,
        DefaultSort: "receivedOn");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var invoices = await ctx.ListAsync(
            from g in PurchaseBooks.Invoices(ctx)
            join v in PurchaseBooks.Vendors(ctx) on g.VendorId equals v.Id
            orderby g.ReceivedOn, g.Number
            select new InvoiceRow(
                g.Number, g.ReceivedOn, g.VendorInvoiceNumber, g.VendorInvoiceDate, v.Name, v.Gstin, g.StoreId, g.GrossAmount, g.DiscountAmount, g.TaxableAmount,
                g.CgstAmount, g.SgstAmount, g.IgstAmount, g.TransportAmount, g.RoundOff, g.NetAmount),
            ct);
        var stores = await Names.StoresAsync(ctx, invoices.Select(i => (Guid?)i.StoreId), ct);
        var rows = invoices
            .Select(i => new object?[]
            {
                i.Grn, i.ReceivedOn, i.Invoice, i.InvoiceDate, i.Vendor, i.Gstin, Labels.Name(stores, i.StoreId), i.Gross, i.Discount, i.Taxable, i.Cgst, i.Sgst, i.Igst, i.Transport,
                i.RoundOff, i.Total,
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, null, null, null, invoices.Sum(i => i.Gross), invoices.Sum(i => i.Discount), invoices.Sum(i => i.Taxable), invoices.Sum(i => i.Cgst),
                invoices.Sum(i => i.Sgst), invoices.Sum(i => i.Igst), invoices.Sum(i => i.Transport), invoices.Sum(i => i.RoundOff), invoices.Sum(i => i.Total)],
            Summary =
            [
                new("invoices", "Supplier invoices", invoices.Count, ReportValueType.Integer),
                new("taxable", "Taxable value", invoices.Sum(i => i.Taxable), ReportValueType.Money),
                new("total", "Purchases incl. GST", invoices.Sum(i => i.Total), ReportValueType.Money),
            ],
        };
    }

    private sealed record InvoiceRow(
        string Grn, DateOnly ReceivedOn, string Invoice, DateOnly? InvoiceDate, string Vendor, string? Gstin, Guid StoreId, decimal Gross, decimal Discount, decimal Taxable,
        decimal Cgst, decimal Sgst, decimal Igst, decimal Transport, decimal RoundOff, decimal Total);
}

/// <summary>RPT-04: purchase returns (debit notes) to suppliers.</summary>
internal sealed class PurchaseReturnRegisterReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "purchase-return-register",
        "Purchase return report",
        ReportCategory.Purchase,
        "Stock handed back to suppliers in the period: each debit note with the supplier, the invoice it returns, the reason and the GST taken back.",
        "Debit notes posted in the period (a note waiting for its second approver is not yet a return). Taxable value and GST are those of the returned lines at what they cost; the note total is what the supplier's account is reduced by.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store(), P.Vendor()],
        [
            C.Text("note", "Debit note no."),
            C.Date("date", "Date"),
            C.Text("vendor", "Supplier"),
            C.Text("gstin", "Supplier GSTIN"),
            C.Text("store", "Store"),
            C.Text("invoice", "Against supplier invoice"),
            C.Note("reason", "Reason"),
            C.Money("taxable", "Taxable value"),
            C.Money("cgst", "CGST"),
            C.Money("sgst", "SGST"),
            C.Money("igst", "IGST"),
            C.Money("total", "Note total"),
        ],
        null,
        DefaultSort: "date");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var notes = await ctx.ListAsync(
            from n in PurchaseBooks.Returns(ctx)
            join v in PurchaseBooks.Vendors(ctx) on n.VendorId equals v.Id
            orderby n.PostedAt, n.Number
            select new NoteRow(
                n.Number, n.PostedAt!.Value, v.Name, v.Gstin, n.StoreId,
                ctx.Db.Set<GoodsReceiptNote>().NotRemoved().Where(g => g.Id == n.GoodsReceiptId).Select(g => g.VendorInvoiceNumber).FirstOrDefault(),
                n.Reason, n.TaxableAmount, n.CgstAmount, n.SgstAmount, n.IgstAmount, n.TotalAmount),
            ct);
        var stores = await Names.StoresAsync(ctx, notes.Select(n => (Guid?)n.StoreId), ct);
        var rows = notes
            .Select(n => new object?[]
            {
                n.Number, AnalyticsClock.LocalDate(n.PostedAt), n.Vendor, n.Gstin, Labels.Name(stores, n.StoreId), n.Invoice, n.Reason, n.Taxable, n.Cgst, n.Sgst, n.Igst, n.Total,
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, null, null, null, notes.Sum(n => n.Taxable), notes.Sum(n => n.Cgst), notes.Sum(n => n.Sgst), notes.Sum(n => n.Igst), notes.Sum(n => n.Total)],
            Summary =
            [
                new("notes", "Debit notes", notes.Count, ReportValueType.Integer),
                new("total", "Returned to suppliers", notes.Sum(n => n.Total), ReportValueType.Money),
            ],
        };
    }

    private sealed record NoteRow(
        string Number, DateTimeOffset PostedAt, string Vendor, string? Gstin, Guid StoreId, string? Invoice, string Reason, decimal Taxable, decimal Cgst, decimal Sgst, decimal Igst,
        decimal Total);
}

/// <summary>RPT-05: what was bought, item by item.</summary>
internal sealed class ConsolidatedPurchaseListReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "consolidated-purchase-list",
        "Consolidated purchase list",
        ReportCategory.Purchase,
        "What the pharmacy bought in the period, one row per item: quantity and free quantity, average rate, taxable value, GST and value, with the manufacturer.",
        "Lines of the supplier invoices received in the period, added up by item. Quantity and free quantity are in purchase units (packs); average rate = taxable value ÷ quantity paid for. " +
        "Filter by supplier, item or manufacturer to see one supplier's or one maker's purchases.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store(), P.Vendor(), P.Item(), P.Manufacturer()],
        [
            C.Text("item", "Item"),
            C.Text("manufacturer", "Manufacturer"),
            C.Text("hsn", "HSN"),
            C.Dec("quantity", "Quantity"),
            C.Dec("free", "Free quantity"),
            C.Money("averageRate", "Average rate"),
            C.Money("taxable", "Taxable value"),
            C.Money("gst", "GST"),
            C.Money("total", "Value incl. GST"),
            C.Int("invoices", "Invoices"),
        ],
        new ReportChartHint(ReportChartType.Bar, "item", ["taxable"]),
        DefaultSort: "taxable",
        DefaultSortDescending: true);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var groups = await ctx.ListAsync(
            PurchaseBooks.Lines(ctx).GroupBy(l => l.ItemId)
                .Select(g => new ItemRow(g.Key, g.Sum(l => l.Quantity), g.Sum(l => l.FreeQuantity), g.Sum(l => l.TaxableAmount), g.Sum(l => l.Gst), g.Sum(l => l.LineTotal),
                    g.Select(l => l.GrnId).Distinct().Count())),
            ct);
        var itemIds = groups.Select(g => g.ItemId).ToList();
        var items = await ctx.LookupAsync(
            PurchaseBooks.Items(ctx).Where(i => itemIds.Contains(i.Id)).Select(i => new ItemInfo(i.Id, i.Name, i.Manufacturer, i.HsnCode)), ct);
        var byId = items.ToDictionary(i => i.Id);
        var rows = groups
            .OrderByDescending(g => g.Taxable)
            .Select(g =>
            {
                var item = byId.GetValueOrDefault(g.ItemId);
                return new object?[]
                {
                    item?.Name ?? "Unknown item", item?.Manufacturer, item?.Hsn, g.Quantity, g.Free, g.Quantity == 0 ? null : Figures.Round2(g.Taxable / g.Quantity), g.Taxable, g.Gst, g.Total, g.Invoices,
                };
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, groups.Sum(g => g.Quantity), groups.Sum(g => g.Free), null, groups.Sum(g => g.Taxable), groups.Sum(g => g.Gst), groups.Sum(g => g.Total), null],
            Summary =
            [
                new("items", "Items bought", groups.Count, ReportValueType.Integer),
                new("taxable", "Taxable value", groups.Sum(g => g.Taxable), ReportValueType.Money),
                new("total", "Value incl. GST", groups.Sum(g => g.Total), ReportValueType.Money),
            ],
        };
    }

    private sealed record ItemRow(Guid ItemId, decimal Quantity, decimal Free, decimal Taxable, decimal Gst, decimal Total, int Invoices);

    private sealed record ItemInfo(Guid Id, string Name, string? Manufacturer, string? Hsn);
}

/// <summary>RPT-06: payments made to suppliers.</summary>
internal sealed class SupplierPaymentReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "supplier-payments",
        "Supplier payment report",
        ReportCategory.Purchase,
        "Payments made to suppliers in the period: the payment, how it was made, the invoices it settled and any advance.",
        "Payments dated in the period, with the supplier invoices each one was set against. Advance = what a payment holds beyond the invoices named; it stays on the supplier's account. " +
        "A cancelled payment is listed and marked, and is not added into the totals.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Vendor()],
        [
            C.Text("payment", "Payment no."),
            C.Date("paidOn", "Paid on"),
            C.Text("vendor", "Supplier"),
            C.Text("mode", "Mode"),
            C.Text("reference", "Cheque / reference"),
            C.Text("invoices", "Invoices settled"),
            C.Money("amount", "Amount paid"),
            C.Money("allocated", "Set against invoices"),
            C.Money("advance", "Advance"),
            C.Text("status", "Status"),
        ],
        null,
        DefaultSort: "paidOn");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (first, last, vendorId) = (ctx.Args.From, ctx.Args.To, ctx.Args.VendorId);
        var payments = await ctx.ListAsync(
            from p in ctx.Db.Set<VendorPayment>().NotRemoved().AsNoTracking()
            join v in PurchaseBooks.Vendors(ctx) on p.VendorId equals v.Id
            where p.PaidOn >= first && p.PaidOn <= last && (vendorId == null || p.VendorId == vendorId)
            orderby p.PaidOn, p.Number
            select new PaymentRow(p.Id, p.Number, p.PaidOn, v.Name, p.Mode, p.Reference, p.Amount, p.Allocations.Sum(a => a.Amount), p.Status),
            ct);
        var ids = payments.Select(p => p.Id).ToList();
        var settled = (await ctx.LookupAsync(
                from a in ctx.Db.Set<VendorPaymentAllocation>().AsNoTracking()
                join g in ctx.Db.Set<GoodsReceiptNote>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]) on a.GoodsReceiptId equals g.Id
                where ids.Contains(a.VendorPaymentId)
                select new Settled(a.VendorPaymentId, g.VendorInvoiceNumber),
                ct))
            .ToLookup(s => s.PaymentId, s => s.Invoice);
        var rows = payments
            .Select(p => new object?[]
            {
                p.Number, p.PaidOn, p.Vendor, Labels.Humanize(p.Mode.ToString()), p.Reference, string.Join(", ", settled[p.Id].Distinct()), p.Amount, p.Allocated, p.Amount - p.Allocated,
                p.Status == VendorPaymentStatus.Cancelled ? "Cancelled" : "Paid",
            })
            .ToList();
        var posted = payments.Where(p => p.Status == VendorPaymentStatus.Posted).ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, null, null, posted.Sum(p => p.Amount), posted.Sum(p => p.Allocated), posted.Sum(p => p.Amount - p.Allocated), null],
            Summary =
            [
                new("payments", "Payments", posted.Count, ReportValueType.Integer),
                new("amount", "Paid to suppliers", posted.Sum(p => p.Amount), ReportValueType.Money),
                new("advance", "Of which advance", posted.Sum(p => p.Amount - p.Allocated), ReportValueType.Money),
            ],
        };
    }

    private sealed record PaymentRow(Guid Id, string Number, DateOnly PaidOn, string Vendor, VendorPaymentMode Mode, string? Reference, decimal Amount, decimal Allocated, VendorPaymentStatus Status);

    private sealed record Settled(Guid PaymentId, string Invoice);
}

/// <summary>RPT-07: the supplier ledger.</summary>
internal sealed class SupplierLedgerReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "supplier-ledger",
        "Supplier ledger report",
        ReportCategory.Purchase,
        "A supplier's account over the period: the balance brought forward, each purchase, purchase return, payment and adjustment, and the running balance owed.",
        "Opening balance (as set for the supplier) + posted supplier invoices (credit) + payable increases − purchase returns − payments − payable reductions, in date order. " +
        "Balance = what the hospital owes the supplier (a negative balance is an advance paid). The first row carries forward everything before the period. Leave the supplier empty to list every supplier, one after the other.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Vendor()],
        [
            C.Text("vendor", "Supplier"),
            C.Date("date", "Date"),
            C.Text("kind", "Entry"),
            C.Text("document", "Document"),
            C.Note("reference", "Reference"),
            C.Money("debit", "Debit (paid / returned)"),
            C.Money("credit", "Credit (bought)"),
            C.Money("balance", "Balance owed"),
        ],
        null);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (to, end, vendorId) = (ctx.Args.To, ctx.Args.End, ctx.Args.VendorId);
        var movements = new List<(Guid VendorId, SupplierMovement Movement)>();

        var purchases = await ctx.ListAsync(
            ctx.Db.Set<GoodsReceiptNote>().NotRemoved().AsNoTracking()
                .Where(g => g.Status == GoodsReceiptStatus.Posted && g.ReceivedOn <= to && (vendorId == null || g.VendorId == vendorId))
                .Select(g => new { g.VendorId, g.ReceivedOn, g.Number, g.VendorInvoiceNumber, g.NetAmount }),
            ct);
        movements.AddRange(purchases.Select(p => (p.VendorId, new SupplierMovement(p.ReceivedOn, SupplierLedgerKind.Purchase, p.Number, "Invoice " + p.VendorInvoiceNumber, p.NetAmount))));

        var returns = await ctx.ListAsync(
            ctx.Db.Set<VendorDebitNote>().NotRemoved().AsNoTracking()
                .Where(n => n.Status == VendorDocumentStatus.Posted && n.PostedAt < end && (vendorId == null || n.VendorId == vendorId))
                .Select(n => new { n.VendorId, n.PostedAt, n.Number, n.Reason, n.TotalAmount }),
            ct);
        movements.AddRange(returns.Select(n => (n.VendorId, new SupplierMovement(AnalyticsClock.LocalDate(n.PostedAt!.Value), SupplierLedgerKind.PurchaseReturn, n.Number, n.Reason, n.TotalAmount))));

        var adjustments = await ctx.ListAsync(
            ctx.Db.Set<VendorPayableAdjustment>().NotRemoved().AsNoTracking()
                .Where(a => a.Status == VendorDocumentStatus.Posted && a.PostedAt < end && (vendorId == null || a.VendorId == vendorId))
                .Select(a => new { a.VendorId, a.PostedAt, a.Number, a.Reason, a.Direction, a.Amount }),
            ct);
        movements.AddRange(adjustments.Select(a => (a.VendorId, new SupplierMovement(
            AnalyticsClock.LocalDate(a.PostedAt!.Value),
            a.Direction == PayableAdjustmentDirection.Increase ? SupplierLedgerKind.PayableIncrease : SupplierLedgerKind.PayableReduction,
            a.Number, a.Reason, a.Amount))));

        var payments = await ctx.ListAsync(
            ctx.Db.Set<VendorPayment>().NotRemoved().AsNoTracking()
                .Where(p => p.Status == VendorPaymentStatus.Posted && p.PaidOn <= to && (vendorId == null || p.VendorId == vendorId))
                .Select(p => new { p.VendorId, p.PaidOn, p.Number, p.Mode, p.Reference, p.Amount }),
            ct);
        movements.AddRange(payments.Select(p => (p.VendorId, new SupplierMovement(
            p.PaidOn, SupplierLedgerKind.Payment, p.Number, string.IsNullOrWhiteSpace(p.Reference) ? Labels.Humanize(p.Mode.ToString()) : Labels.Humanize(p.Mode.ToString()) + " " + p.Reference, p.Amount))));

        var openings = (await ctx.ListAsync(
                ctx.Db.Set<VendorOpeningBalance>().NotRemoved().AsNoTracking().Where(o => vendorId == null || o.VendorId == vendorId), ct))
            .ToDictionary(o => o.VendorId);
        var vendorIds = movements.Select(m => m.VendorId).Concat(openings.Keys).Distinct().ToList();
        var names = await Names.VendorsAsync(ctx, vendorIds.Select(v => (Guid?)v), ct);

        var rows = new List<object?[]>();
        decimal debit = 0m, credit = 0m, owed = 0m;
        foreach (var id in vendorIds.OrderBy(v => Labels.Name(names, v), StringComparer.OrdinalIgnoreCase))
        {
            var ledger = SupplierLedger.Build(openings.GetValueOrDefault(id), movements.Where(m => m.VendorId == id).Select(m => m.Movement), ctx.Args.From)
                .Where(l => l.Date <= to)
                .ToList();
            if (ledger.Count == 0)
            {
                continue;
            }

            foreach (var line in ledger)
            {
                rows.Add([Labels.Name(names, id), line.Date, KindLabel(line.Kind), line.Document, line.Reference, line.Debit, line.Credit, line.Balance]);
            }

            // Only what happened inside the period is added up; the brought-forward line and the closing balance stand apart.
            var inside = ledger.Where(l => l.Date >= ctx.Args.From && !(l.Kind == SupplierLedgerKind.Opening));
            debit += inside.Sum(l => l.Debit);
            credit += inside.Sum(l => l.Credit);
            owed += ledger[^1].Balance;
        }

        return new ReportData(rows)
        {
            Totals = ["Total for the period", null, null, null, null, debit, credit, owed],
            Summary =
            [
                new("bought", "Bought in the period", credit, ReportValueType.Money),
                new("paidOrReturned", "Paid or returned in the period", debit, ReportValueType.Money),
                new("owed", "Owed at the end", owed, ReportValueType.Money),
            ],
            Notes = vendorId is null ? ["The balance column of the totals row is what is owed to all the suppliers listed, at the end of the period."] : [],
        };
    }

    public static string KindLabel(SupplierLedgerKind kind) => kind switch
    {
        SupplierLedgerKind.Opening => "Balance brought forward",
        SupplierLedgerKind.Purchase => "Purchase",
        SupplierLedgerKind.PayableIncrease => "Charge added by supplier",
        SupplierLedgerKind.PurchaseReturn => "Purchase return",
        SupplierLedgerKind.PayableReduction => "Credit from supplier",
        SupplierLedgerKind.Payment => "Payment",
        _ => kind.ToString(),
    };
}

/// <summary>RPT-08: goods receipts into the stores.</summary>
internal sealed class GoodsReceiptRegisterReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "goods-receipt-register",
        "Receipt report",
        ReportCategory.Purchase,
        "Every goods receipt into the stores in the period with its purchase order, supplier invoice, quantity received and value, including receipts still in draft or cancelled.",
        "All goods receipts dated in the period whatever their state. Quantity received counts paid and free units in base units (tablets, ml) as they were added to stock; value is the taxable value of the invoice. A cancelled or draft receipt added no stock.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store(), P.Vendor()],
        [
            C.Text("grn", "GRN no."),
            C.Date("receivedOn", "Received on"),
            C.Text("store", "Store"),
            C.Text("vendor", "Supplier"),
            C.Text("po", "Purchase order"),
            C.Text("invoice", "Supplier invoice no."),
            C.Int("lines", "Lines"),
            C.Dec("quantity", "Quantity received (base units)"),
            C.Dec("free", "Of which free"),
            C.Money("taxable", "Taxable value"),
            C.Money("total", "Invoice total"),
            C.Text("status", "Status"),
        ],
        null,
        DefaultSort: "receivedOn");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (first, last, storeId, vendorId) = (ctx.Args.From, ctx.Args.To, ctx.Args.StoreId, ctx.Args.VendorId);
        var receipts = await ctx.ListAsync(
            from g in ctx.Db.Set<GoodsReceiptNote>().NotRemoved().AsNoTracking()
            join v in PurchaseBooks.Vendors(ctx) on g.VendorId equals v.Id
            where g.ReceivedOn >= first && g.ReceivedOn <= last && (storeId == null || g.StoreId == storeId) && (vendorId == null || g.VendorId == vendorId)
            orderby g.ReceivedOn, g.Number
            select new ReceiptRow(
                g.Number, g.ReceivedOn, g.StoreId, v.Name,
                ctx.Db.Set<PurchaseOrder>().NotRemoved().Where(o => o.Id == g.PurchaseOrderId).Select(o => o.Number).FirstOrDefault(),
                g.VendorInvoiceNumber, g.Lines.Count, g.Lines.Sum(l => (l.Quantity + l.FreeQuantity) * l.UnitsPerPurchaseUnit), g.Lines.Sum(l => l.FreeQuantity * l.UnitsPerPurchaseUnit),
                g.TaxableAmount, g.NetAmount, g.Status),
            ct);
        var stores = await Names.StoresAsync(ctx, receipts.Select(r => (Guid?)r.StoreId), ct);
        var rows = receipts
            .Select(r => new object?[]
            {
                r.Grn, r.ReceivedOn, Labels.Name(stores, r.StoreId), r.Vendor, r.Po, r.Invoice, r.Lines, r.Quantity, r.Free, r.Taxable, r.Total, Labels.Humanize(r.Status.ToString()),
            })
            .ToList();
        var posted = receipts.Where(r => r.Status == GoodsReceiptStatus.Posted).ToList();

        return new ReportData(rows)
        {
            Totals = ["Total posted", null, null, null, null, null, posted.Sum(r => r.Lines), posted.Sum(r => r.Quantity), posted.Sum(r => r.Free), posted.Sum(r => r.Taxable), posted.Sum(r => r.Total), null],
            Summary =
            [
                new("receipts", "Receipts posted", posted.Count, ReportValueType.Integer),
                new("notPosted", "Draft or cancelled", receipts.Count - posted.Count, ReportValueType.Integer),
                new("taxable", "Taxable value received", posted.Sum(r => r.Taxable), ReportValueType.Money),
            ],
        };
    }

    private sealed record ReceiptRow(
        string Grn, DateOnly ReceivedOn, Guid StoreId, string Vendor, string? Po, string Invoice, int Lines, decimal Quantity, decimal Free, decimal Taxable, decimal Total, GoodsReceiptStatus Status);
}

/// <summary>RPT-09: the purchase register by line.</summary>
internal sealed class DetailedPurchaseReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "detailed-purchase",
        "Detailed purchase report",
        ReportCategory.Purchase,
        "Every line of every supplier invoice received in the period: item, batch, expiry, quantity, free quantity, rate, MRP, discount, taxable value, CGST, SGST, IGST and total.",
        "Lines of the posted goods receipts received in the period. Quantity, free quantity, rate and MRP are per purchase unit (pack) as invoiced; discount is the trade discount in rupees; taxable value is after discount. The lines add up to the Purchase report's invoice figures.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store(), P.Vendor(), P.Item(), P.Manufacturer()],
        [
            C.Text("invoice", "Supplier invoice no."),
            C.Date("invoiceDate", "Invoice date"),
            C.Text("grn", "GRN no."),
            C.Date("receivedOn", "Received on"),
            C.Text("vendor", "Supplier"),
            C.Text("item", "Item"),
            C.Text("manufacturer", "Manufacturer"),
            C.Text("hsn", "HSN"),
            C.Text("batch", "Batch"),
            C.Date("expiry", "Expiry"),
            C.Dec("quantity", "Quantity"),
            C.Dec("free", "Free quantity"),
            C.Money("rate", "Rate"),
            C.Money("mrp", "MRP"),
            C.Money("discount", "Discount"),
            C.Money("taxable", "Taxable value"),
            C.Money("cgst", "CGST"),
            C.Money("sgst", "SGST"),
            C.Money("igst", "IGST"),
            C.Money("total", "Line total"),
        ],
        null,
        DefaultSort: "receivedOn");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (itemId, manufacturer) = (ctx.Args.ItemId, ctx.Args.Manufacturer);
        var lines = await ctx.ListAsync(
            from l in ctx.Db.Set<GoodsReceiptLine>().AsNoTracking()
            join g in PurchaseBooks.Invoices(ctx) on l.GoodsReceiptNoteId equals g.Id
            join v in PurchaseBooks.Vendors(ctx) on g.VendorId equals v.Id
            join i in PurchaseBooks.Items(ctx) on l.ItemId equals i.Id
            where (itemId == null || l.ItemId == itemId) && (manufacturer == null || i.Manufacturer == manufacturer)
            orderby g.ReceivedOn, g.Number, l.ItemName
            select new LineRow(
                g.VendorInvoiceNumber, g.VendorInvoiceDate, g.Number, g.ReceivedOn, v.Name, l.ItemName, i.Manufacturer, i.HsnCode, l.BatchNumber, l.ExpiryDate, l.Quantity, l.FreeQuantity,
                l.Rate, l.Mrp, l.GrossAmount - l.TaxableAmount, l.TaxableAmount, l.CgstAmount, l.SgstAmount, l.IgstAmount, l.LineTotal),
            ct);
        var rows = lines
            .Select(l => new object?[]
            {
                l.Invoice, l.InvoiceDate, l.Grn, l.ReceivedOn, l.Vendor, l.Item, l.Manufacturer, l.Hsn, l.Batch, l.Expiry, l.Quantity, l.Free, l.Rate, l.Mrp, l.Discount, l.Taxable, l.Cgst, l.Sgst,
                l.Igst, l.Total,
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, null, null, null, null, null, null, lines.Sum(l => l.Quantity), lines.Sum(l => l.Free), null, null, lines.Sum(l => l.Discount), lines.Sum(l => l.Taxable),
                lines.Sum(l => l.Cgst), lines.Sum(l => l.Sgst), lines.Sum(l => l.Igst), lines.Sum(l => l.Total)],
            Summary =
            [
                new("lines", "Lines", lines.Count, ReportValueType.Integer),
                new("taxable", "Taxable value", lines.Sum(l => l.Taxable), ReportValueType.Money),
                new("total", "Value incl. GST", lines.Sum(l => l.Total), ReportValueType.Money),
            ],
        };
    }

    private sealed record LineRow(
        string Invoice, DateOnly? InvoiceDate, string Grn, DateOnly ReceivedOn, string Vendor, string Item, string? Manufacturer, string? Hsn, string Batch, DateOnly? Expiry, decimal Quantity,
        decimal Free, decimal Rate, decimal Mrp, decimal Discount, decimal Taxable, decimal Cgst, decimal Sgst, decimal Igst, decimal Total);
}
