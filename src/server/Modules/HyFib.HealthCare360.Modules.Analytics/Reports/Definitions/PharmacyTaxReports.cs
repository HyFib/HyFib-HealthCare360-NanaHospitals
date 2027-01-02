using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

/// <summary>Taxable value and GST of items of one HSN code and rate (positive for supplies and purchases, negative for credit and debit notes).</summary>
internal sealed record TaxBucket(Guid ItemId, string? Hsn, decimal Rate, decimal Quantity, decimal Taxable, decimal Cgst, decimal Sgst, decimal Igst)
{
    public decimal Tax => Cgst + Sgst + Igst;

    public decimal Value => Taxable + Tax;
}

/// <summary>An invoice or note of the tax registers; credit and debit notes carry negative amounts.</summary>
internal sealed record TaxDocument(string Number, DateOnly Date, string Kind, string? Gstin, decimal Taxable, decimal Cgst, decimal Sgst, decimal Igst)
{
    public decimal Tax => Cgst + Sgst + Igst;

    public decimal Value => Taxable + Tax;
}

/// <summary>A row of an HSN summary: one HSN code, unit quantity code and rate.</summary>
internal sealed record HsnLine(string Hsn, string Uqc, decimal Rate, decimal Quantity, decimal Taxable, decimal Cgst, decimal Sgst, decimal Igst)
{
    public decimal Tax => Cgst + Sgst + Igst;

    public decimal Value => Taxable + Tax;
}

/// <summary>
/// Where the pharmacy's tax reports read their figures: outward supplies (invoices less credit notes) and inward supplies
/// (supplier invoices less debit notes), by item, HSN code and GST rate, and the unit quantity code each item is reported in
/// (<see cref="GstUqc"/>: the one set on the item, else the one its issue unit stands for, never a blanket "NOS").
/// </summary>
internal static class TaxBooks
{
    /// <summary>What stands for the HSN code of the transportation a supplier charged GST on: the receipt keeps no code for it.</summary>
    public const string Transportation = "Transportation";

    /// <summary>The unit quantity code of what has no quantity, as GST returns give a service.</summary>
    private const string NoUnit = "NA";

    /// <summary>Outward supplies of the period by item, HSN and rate: invoice lines, less what credit notes took back (negative).</summary>
    public static async Task<List<TaxBucket>> OutwardAsync(ReportContext ctx, CancellationToken ct)
    {
        var (sold, returned) = await OutwardPartsAsync(ctx, ct);
        return [.. sold, .. returned];
    }

    /// <summary>The outward supplies of the period as two lists: what invoices charged (positive) and what credit notes took back (negative).</summary>
    public static async Task<(List<TaxBucket> Sold, List<TaxBucket> Returned)> OutwardPartsAsync(ReportContext ctx, CancellationToken ct)
    {
        var sold = await ctx.ListAsync(
            (from si in ctx.Db.Set<PharmacySaleItem>().AsNoTracking()
             join s in SalesBooks.Invoices(ctx) on si.PharmacySaleId equals s.Id
             select si)
            .GroupBy(si => new { si.ItemId, si.HsnCode, si.GstRate })
            .Select(g => new TaxBucket(g.Key.ItemId, g.Key.HsnCode, g.Key.GstRate, g.Sum(x => x.Quantity), g.Sum(x => x.TaxableAmount), g.Sum(x => x.CgstAmount), g.Sum(x => x.SgstAmount), g.Sum(x => x.IgstAmount))),
            ct);
        var returned = await ctx.ListAsync(
            (from ri in ctx.Db.Set<PharmacySaleReturnItem>().AsNoTracking()
             join si in ctx.Db.Set<PharmacySaleItem>().AsNoTracking() on ri.SaleItemId equals si.Id
             join r in SalesBooks.Returns(ctx) on ri.SaleReturnId equals r.Id
             select new
             {
                 si.ItemId,
                 si.HsnCode,
                 si.GstRate,
                 ri.Quantity,
                 Taxable = si.TaxableAmount * ri.Quantity / si.Quantity,
                 Cgst = si.CgstAmount * ri.Quantity / si.Quantity,
                 Sgst = si.SgstAmount * ri.Quantity / si.Quantity,
                 Igst = si.IgstAmount * ri.Quantity / si.Quantity,
             })
            .GroupBy(x => new { x.ItemId, x.HsnCode, x.GstRate })
            .Select(g => new TaxBucket(g.Key.ItemId, g.Key.HsnCode, g.Key.GstRate, -g.Sum(x => x.Quantity), -g.Sum(x => x.Taxable), -g.Sum(x => x.Cgst), -g.Sum(x => x.Sgst), -g.Sum(x => x.Igst))),
            ct);
        return (sold, returned);
    }

    /// <summary>
    /// Inward supplies of the period by item, HSN and rate: supplier invoice lines and the transportation the suppliers charged GST
    /// on (no item, no quantity), less the lines of the debit notes (negative). Quantities are base units.
    /// </summary>
    public static async Task<List<TaxBucket>> InwardAsync(ReportContext ctx, CancellationToken ct)
    {
        var bought = await ctx.ListAsync(
            (from l in ctx.Db.Set<GoodsReceiptLine>().AsNoTracking()
             join g in PurchaseBooks.Invoices(ctx) on l.GoodsReceiptNoteId equals g.Id
             join i in PurchaseBooks.Items(ctx) on l.ItemId equals i.Id
             select new { l.ItemId, i.HsnCode, l.GstRate, Quantity = (l.Quantity + l.FreeQuantity) * l.UnitsPerPurchaseUnit, l.TaxableAmount, l.CgstAmount, l.SgstAmount, l.IgstAmount })
            .GroupBy(x => new { x.ItemId, x.HsnCode, x.GstRate })
            .Select(g => new TaxBucket(g.Key.ItemId, g.Key.HsnCode, g.Key.GstRate, g.Sum(x => x.Quantity), g.Sum(x => x.TaxableAmount), g.Sum(x => x.CgstAmount), g.Sum(x => x.SgstAmount), g.Sum(x => x.IgstAmount))),
            ct);
        var returned = await ctx.ListAsync(
            (from l in ctx.Db.Set<VendorDebitNoteLine>().AsNoTracking()
             join n in PurchaseBooks.Returns(ctx) on l.VendorDebitNoteId equals n.Id
             join i in PurchaseBooks.Items(ctx) on l.ItemId equals i.Id
             select new { l.ItemId, i.HsnCode, l.GstRate, l.Quantity, l.TaxableAmount, l.CgstAmount, l.SgstAmount, l.IgstAmount })
            .GroupBy(x => new { x.ItemId, x.HsnCode, x.GstRate })
            .Select(g => new TaxBucket(g.Key.ItemId, g.Key.HsnCode, g.Key.GstRate, -g.Sum(x => x.Quantity), -g.Sum(x => x.TaxableAmount), -g.Sum(x => x.CgstAmount), -g.Sum(x => x.SgstAmount), -g.Sum(x => x.IgstAmount))),
            ct);
        var carried = await ctx.ListAsync(
            PurchaseBooks.Invoices(ctx).Where(g => g.TransportGstRate > 0).Select(g => new { g.TransportAmount, g.TransportGstRate, g.IsInterState }), ct);
        var transport = carried
            .Select(g => (g.TransportGstRate, Tax: GstCalculator.OnExclusive(g.TransportAmount, g.TransportGstRate, g.IsInterState)))
            .GroupBy(t => t.TransportGstRate)
            .Select(g => new TaxBucket(Guid.Empty, Transportation, g.Key, 0m, g.Sum(t => t.Tax.Taxable), g.Sum(t => t.Tax.Cgst), g.Sum(t => t.Tax.Sgst), g.Sum(t => t.Tax.Igst)));
        return [.. bought, .. transport, .. returned];
    }

    /// <summary>The buckets by HSN code, unit quantity code and rate (the HSN summary of a GST return).</summary>
    public static async Task<List<HsnLine>> HsnSummaryAsync(ReportContext ctx, IReadOnlyList<TaxBucket> buckets, CancellationToken ct)
    {
        var ids = buckets.Select(b => b.ItemId).Distinct().ToList();
        var items = (await ctx.LookupAsync(
                PurchaseBooks.Items(ctx).Where(i => ids.Contains(i.Id)).Select(i => new { i.Id, i.Uqc, i.BaseUnit }), ct))
            .ToDictionary(i => i.Id, i => GstUqc.Resolve(i.Uqc, i.BaseUnit));
        return buckets
            .GroupBy(b => (Hsn: string.IsNullOrWhiteSpace(b.Hsn) ? "Not recorded" : b.Hsn, Uqc: b.ItemId == Guid.Empty ? NoUnit : items.GetValueOrDefault(b.ItemId, GstUqc.Default), b.Rate))
            .Select(g => new HsnLine(g.Key.Hsn, g.Key.Uqc, g.Key.Rate, g.Sum(b => b.Quantity), g.Sum(b => b.Taxable), g.Sum(b => b.Cgst), g.Sum(b => b.Sgst), g.Sum(b => b.Igst)))
            .OrderBy(l => l.Hsn, StringComparer.Ordinal).ThenBy(l => l.Rate)
            .ToList();
    }

    public static string RateLabel(decimal rate) => $"GST {rate:0.##}%";
}

/// <summary>
/// The sales and purchase tax registers share one layout: the invoices and notes themselves, or the same figures by GST rate or by
/// HSN code with the unit quantity code. Value is taxable value plus GST, before the invoice's rupee round-off, so the three views
/// add up to the same totals.
/// </summary>
internal abstract class TaxRegisterReport : ReportDefinition
{
    protected const string ByInvoice = "invoice";
    protected const string ByRate = "rate";
    protected const string ByHsn = "hsn";

    protected static ReportParameter ShowBy() =>
        P.Choice(ReportKeys.GroupBy, "Show by", [new(ByInvoice, "Invoices and credit / debit notes"), new(ByRate, "GST rate"), new(ByHsn, "HSN code and unit")], ByInvoice);

    protected static IReadOnlyList<ReportColumn> TaxColumns(string documentLabel, string gstinLabel) =>
    [
        C.Text("document", documentLabel),
        C.Date("date", "Date"),
        C.Text("kind", "Document"),
        C.Text("gstin", gstinLabel),
        C.Text("hsn", "HSN"),
        C.Text("uqc", "Unit (UQC)"),
        C.Dec("rate", "GST rate %"),
        C.Dec("quantity", "Quantity"),
        C.Money("taxable", "Taxable value"),
        C.Money("cgst", "CGST"),
        C.Money("sgst", "SGST"),
        C.Money("igst", "IGST"),
        C.Money("tax", "Total GST"),
        C.Money("value", "Value"),
    ];

    protected abstract string Direction { get; }

    /// <summary>Which of the three views this run shows: the one chosen, or a fixed one for a report that is that view only.</summary>
    protected virtual string View(ReportContext ctx) => ctx.Args.Text(ReportKeys.GroupBy) ?? ByInvoice;

    protected abstract Task<List<TaxDocument>> DocumentsAsync(ReportContext ctx, CancellationToken ct);

    protected abstract Task<List<TaxBucket>> BucketsAsync(ReportContext ctx, CancellationToken ct);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var view = View(ctx);
        List<object?[]> rows;
        IReadOnlyList<ReportColumn>? columns = null;
        decimal taxable, cgst, sgst, igst;
        decimal? quantity = null;
        if (view == ByInvoice)
        {
            var documents = (await DocumentsAsync(ctx, ct)).OrderBy(d => d.Date).ThenBy(d => d.Number, StringComparer.Ordinal).ToList();
            rows = documents.Select(d => new object?[] { d.Number, d.Date, d.Kind, d.Gstin, null, null, null, null, Figures.Round2(d.Taxable), Figures.Round2(d.Cgst), Figures.Round2(d.Sgst), Figures.Round2(d.Igst), Figures.Round2(d.Tax), Figures.Round2(d.Value) }).ToList();
            (taxable, cgst, sgst, igst) = (documents.Sum(d => d.Taxable), documents.Sum(d => d.Cgst), documents.Sum(d => d.Sgst), documents.Sum(d => d.Igst));
        }
        else if (view == ByRate)
        {
            var buckets = await BucketsAsync(ctx, ct);
            var byRate = buckets.GroupBy(b => b.Rate).OrderBy(g => g.Key).ToList();
            rows = byRate
                .Select(g => new object?[]
                {
                    TaxBooks.RateLabel(g.Key), null, null, null, null, null, g.Key, null, Figures.Round2(g.Sum(b => b.Taxable)), Figures.Round2(g.Sum(b => b.Cgst)), Figures.Round2(g.Sum(b => b.Sgst)), Figures.Round2(g.Sum(b => b.Igst)), Figures.Round2(g.Sum(b => b.Tax)), Figures.Round2(g.Sum(b => b.Value)),
                })
                .ToList();
            columns = [C.Text("document", "GST rate"), .. Descriptor.Columns.Skip(1)];
            (taxable, cgst, sgst, igst) = (buckets.Sum(b => b.Taxable), buckets.Sum(b => b.Cgst), buckets.Sum(b => b.Sgst), buckets.Sum(b => b.Igst));
        }
        else
        {
            var hsn = await TaxBooks.HsnSummaryAsync(ctx, await BucketsAsync(ctx, ct), ct);
            rows = hsn.Select(l => new object?[] { l.Hsn, null, null, null, l.Hsn, l.Uqc, l.Rate, l.Quantity, Figures.Round2(l.Taxable), Figures.Round2(l.Cgst), Figures.Round2(l.Sgst), Figures.Round2(l.Igst), Figures.Round2(l.Tax), Figures.Round2(l.Value) }).ToList();
            columns = [C.Text("document", "HSN code"), .. Descriptor.Columns.Skip(1)];
            (taxable, cgst, sgst, igst) = (hsn.Sum(l => l.Taxable), hsn.Sum(l => l.Cgst), hsn.Sum(l => l.Sgst), hsn.Sum(l => l.Igst));
        }

        (taxable, cgst, sgst, igst) = (Figures.Round2(taxable), Figures.Round2(cgst), Figures.Round2(sgst), Figures.Round2(igst));
        var tax = cgst + sgst + igst;
        return new ReportData(rows)
        {
            Columns = columns,
            Totals = ["Total", null, null, null, null, null, null, quantity, taxable, cgst, sgst, igst, tax, taxable + tax],
            Summary =
            [
                new("taxable", $"Taxable value ({Direction})", taxable, ReportValueType.Money),
                new("tax", $"GST ({Direction})", tax, ReportValueType.Money),
            ],
        };
    }
}

/// <summary>RPT-19: the sales tax register (outward supplies).</summary>
internal sealed class SalesTaxReport : TaxRegisterReport
{
    public override ReportDescriptor Descriptor { get; } = new(
        "sales-tax",
        "Sales tax report",
        ReportCategory.Tax,
        "GST charged on pharmacy sales in the period: each tax invoice and credit note with its taxable value, CGST, SGST and IGST, or the same by GST rate or by HSN code with the unit quantity code.",
        "Pharmacy invoices sold in the period (cancelled invoices left out) less the credit notes of the sales returns made in the period, each credit note at the GST the returned lines were charged. " +
        "HSN code is the code on the sale line; unit is the item's GST unit quantity code (set on the item, else from its issue unit: TAB is TBS, ML is MLT, others NOS). Value = taxable value + GST, before the invoice's rupee round-off.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store(), ShowBy()],
        TaxColumns("Invoice / credit note no.", "Buyer GSTIN"),
        null,
        DefaultSort: "date");

    protected override string Direction => "outward";

    protected override async Task<List<TaxDocument>> DocumentsAsync(ReportContext ctx, CancellationToken ct)
    {
        var invoices = await ctx.ListAsync(
            SalesBooks.Invoices(ctx).Select(s => new { s.InvoiceNumber, s.SoldAt, s.BuyerGstin, s.TaxableAmount, s.CgstAmount, s.SgstAmount, s.IgstAmount }), ct);
        var notes = await ctx.ListAsync(SalesBooks.Returns(ctx), ct);
        var tax = (await ctx.ListAsync(SalesBooks.ReturnTax(ctx), ct)).ToDictionary(t => t.Id);
        return
        [
            .. invoices.Select(s => new TaxDocument(s.InvoiceNumber, AnalyticsClock.LocalDate(s.SoldAt), "Tax invoice", s.BuyerGstin, s.TaxableAmount, s.CgstAmount, s.SgstAmount, s.IgstAmount)),
            .. notes.Select(n =>
            {
                var t = tax.GetValueOrDefault(n.Id) ?? new ReturnTax(n.Id, 0m, 0m, 0m, 0m);
                return new TaxDocument(n.Number, AnalyticsClock.LocalDate(n.ReturnedAt), "Credit note", n.BuyerGstin, -t.Taxable, -t.Cgst, -t.Sgst, -t.Igst);
            }),
        ];
    }

    protected override Task<List<TaxBucket>> BucketsAsync(ReportContext ctx, CancellationToken ct) => TaxBooks.OutwardAsync(ctx, ct);
}

/// <summary>RPT-20: the purchase tax register (inward supplies, the input tax credit).</summary>
internal sealed class PurchaseTaxReport : TaxRegisterReport
{
    public override ReportDescriptor Descriptor { get; } = new(
        "purchase-tax",
        "Purchase tax report",
        ReportCategory.Tax,
        "GST paid on pharmacy purchases in the period, the input tax credit: each supplier invoice and debit note with its taxable value, CGST, SGST and IGST, or the same by GST rate or by HSN code with the unit quantity code.",
        "Supplier invoices received in the period less the debit notes of the purchases returned in it. HSN code is the item's; unit is the item's GST unit quantity code (set on the item, else from its issue unit); quantity is in base units. " +
        "Transportation is included when the supplier charged GST on it (by HSN, on a row of its own); without GST it is not. " +
        "Value = taxable value + GST, before the invoice's rupee round-off. The tax on a debit note is taken back from the credit.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store(), P.Vendor(), ShowBy()],
        TaxColumns("Invoice / debit note no.", "Supplier GSTIN"),
        null,
        DefaultSort: "date");

    protected override string Direction => "inward";

    protected override async Task<List<TaxDocument>> DocumentsAsync(ReportContext ctx, CancellationToken ct)
    {
        var invoices = await ctx.ListAsync(
            from g in PurchaseBooks.Invoices(ctx)
            join v in PurchaseBooks.Vendors(ctx) on g.VendorId equals v.Id
            select new { g.VendorInvoiceNumber, g.ReceivedOn, v.Gstin, Taxable = g.TaxableAmount + (g.TransportGstRate > 0 ? g.TransportAmount : 0m), g.CgstAmount, g.SgstAmount, g.IgstAmount },
            ct);
        var notes = await ctx.ListAsync(
            from n in PurchaseBooks.Returns(ctx)
            join v in PurchaseBooks.Vendors(ctx) on n.VendorId equals v.Id
            select new { n.Number, n.PostedAt, v.Gstin, n.TaxableAmount, n.CgstAmount, n.SgstAmount, n.IgstAmount },
            ct);
        return
        [
            .. invoices.Select(g => new TaxDocument(g.VendorInvoiceNumber, g.ReceivedOn, "Purchase invoice", g.Gstin, g.Taxable, g.CgstAmount, g.SgstAmount, g.IgstAmount)),
            .. notes.Select(n => new TaxDocument(n.Number, AnalyticsClock.LocalDate(n.PostedAt!.Value), "Debit note", n.Gstin, -n.TaxableAmount, -n.CgstAmount, -n.SgstAmount, -n.IgstAmount)),
        ];
    }

    protected override Task<List<TaxBucket>> BucketsAsync(ReportContext ctx, CancellationToken ct) => TaxBooks.InwardAsync(ctx, ct);
}

/// <summary>RPT-21: output tax against input tax, what the pharmacy owes or can set off.</summary>
internal sealed class GstReport : ReportDefinition
{
    private const string ByRate = "rate";
    private const string ByHsn = "hsn";

    public override ReportDescriptor Descriptor { get; } = new(
        "gst-report",
        "GST report",
        ReportCategory.Tax,
        "The pharmacy's GST for the period: tax charged on sales against tax paid on purchases, by GST rate or by HSN code, and what is left to pay (or to carry forward).",
        "Output = pharmacy invoices less the credit notes of returns; input = supplier invoices less debit notes (same period, same store). GST = CGST + SGST + IGST. Net GST = output GST − input GST: positive is payable, negative is credit to carry forward. " +
        "By HSN the rows carry the item's GST unit quantity code. The figures are those of the Sales tax report and the Purchase tax report.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store(), P.Choice(ReportKeys.GroupBy, "Show by", [new(ByRate, "GST rate"), new(ByHsn, "HSN code and unit")], ByRate)],
        [
            C.Text("key", "GST rate"),
            C.Text("uqc", "Unit (UQC)"),
            C.Dec("rate", "GST rate %"),
            C.Money("outTaxable", "Sales taxable value"),
            C.Money("outTax", "GST charged on sales"),
            C.Money("inTaxable", "Purchase taxable value"),
            C.Money("inTax", "GST paid on purchases"),
            C.Money("net", "Net GST"),
        ],
        new ReportChartHint(ReportChartType.Bar, "key", ["outTax", "inTax"]));

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var outward = await TaxBooks.OutwardAsync(ctx, ct);
        var inward = await TaxBooks.InwardAsync(ctx, ct);
        var byHsn = ctx.Args.Text(ReportKeys.GroupBy) == ByHsn;
        List<Line> lines;
        IReadOnlyList<ReportColumn>? columns = null;
        if (byHsn)
        {
            var o = await TaxBooks.HsnSummaryAsync(ctx, outward, ct);
            var i = await TaxBooks.HsnSummaryAsync(ctx, inward, ct);
            lines = o.Select(l => new Line(l.Hsn, l.Uqc, l.Rate, l.Taxable, l.Cgst, l.Sgst, l.Igst, 0m, 0m, 0m, 0m))
                .Concat(i.Select(l => new Line(l.Hsn, l.Uqc, l.Rate, 0m, 0m, 0m, 0m, l.Taxable, l.Cgst, l.Sgst, l.Igst)))
                .GroupBy(l => (l.Key, l.Uqc, l.Rate))
                .OrderBy(g => g.Key.Key, StringComparer.Ordinal).ThenBy(g => g.Key.Rate)
                .Select(g => Combine(g.Key.Key, g.Key.Uqc, g.Key.Rate, g))
                .ToList();
            columns = [C.Text("key", "HSN code"), .. Descriptor.Columns.Skip(1)];
        }
        else
        {
            lines = outward.Select(b => new Line(string.Empty, null, b.Rate, b.Taxable, b.Cgst, b.Sgst, b.Igst, 0m, 0m, 0m, 0m))
                .Concat(inward.Select(b => new Line(string.Empty, null, b.Rate, 0m, 0m, 0m, 0m, b.Taxable, b.Cgst, b.Sgst, b.Igst)))
                .GroupBy(l => l.Rate)
                .OrderBy(g => g.Key)
                .Select(g => Combine(TaxBooks.RateLabel(g.Key), null, g.Key, g))
                .ToList();
        }

        var rows = lines.Select(l => new object?[] { l.Key, l.Uqc, l.Rate, l.OutTaxable, l.OutTax, l.InTaxable, l.InTax, l.OutTax - l.InTax }).ToList();
        var (outTax, inTax) = (lines.Sum(l => l.OutTax), lines.Sum(l => l.InTax));
        return new ReportData(rows)
        {
            Columns = columns,
            Totals = ["Total", null, null, lines.Sum(l => l.OutTaxable), outTax, lines.Sum(l => l.InTaxable), inTax, outTax - inTax],
            Summary =
            [
                new("outTax", "GST charged on sales", outTax, ReportValueType.Money),
                new("inTax", "GST paid on purchases", inTax, ReportValueType.Money),
                new("net", "Net GST", outTax - inTax, ReportValueType.Money),
            ],
        };
    }

    /// <summary>One row: each figure is rounded to the paisa, and a tax is its CGST, SGST and IGST as printed, as on the tax registers.</summary>
    private static Line Combine(string key, string? uqc, decimal rate, IEnumerable<Line> parts) => new(
        key, uqc, rate,
        Figures.Round2(parts.Sum(p => p.OutTaxable)), Figures.Round2(parts.Sum(p => p.OutCgst)), Figures.Round2(parts.Sum(p => p.OutSgst)), Figures.Round2(parts.Sum(p => p.OutIgst)),
        Figures.Round2(parts.Sum(p => p.InTaxable)), Figures.Round2(parts.Sum(p => p.InCgst)), Figures.Round2(parts.Sum(p => p.InSgst)), Figures.Round2(parts.Sum(p => p.InIgst)));

    private sealed record Line(
        string Key, string? Uqc, decimal Rate, decimal OutTaxable, decimal OutCgst, decimal OutSgst, decimal OutIgst, decimal InTaxable, decimal InCgst, decimal InSgst, decimal InIgst)
    {
        public decimal OutTax => OutCgst + OutSgst + OutIgst;

        public decimal InTax => InCgst + InSgst + InIgst;
    }
}

/// <summary>
/// RPT-40: "Sales HSN wise tax report with UQC": the sales tax register's "HSN code and unit" view, fixed. It reads the same
/// outward supplies by the same code as <see cref="SalesTaxReport"/>, so the two cannot disagree.
/// </summary>
internal sealed class SalesHsnTaxReport : TaxRegisterReport
{
    public override ReportDescriptor Descriptor { get; } = new(
        "sales-hsn-tax",
        "Sales HSN wise tax report with UQC",
        ReportCategory.Mis,
        "The HSN summary of the pharmacy's sales: for each HSN code, unit quantity code (UQC) and GST rate, the quantity, taxable value, CGST, SGST and IGST of the period, as the HSN table of a GSTR-1.",
        "The Sales tax report shown by HSN code and unit, nothing else: pharmacy invoices sold in the period (cancelled invoices left out) less the credit notes of the sales returns made in it. HSN code is the code on the sale line; " +
        "unit is the item's GST unit quantity code (set on the item, else from its issue unit: TAB is TBS, ML is MLT, others NOS). Value = taxable value + GST, before the invoice's rupee round-off.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store()],
        TaxColumns("HSN code", "Buyer GSTIN"),
        null);

    protected override string Direction => "outward";

    protected override string View(ReportContext ctx) => ByHsn;

    protected override Task<List<TaxDocument>> DocumentsAsync(ReportContext ctx, CancellationToken ct) => Task.FromResult(new List<TaxDocument>());

    protected override Task<List<TaxBucket>> BucketsAsync(ReportContext ctx, CancellationToken ct) => TaxBooks.OutwardAsync(ctx, ct);
}
