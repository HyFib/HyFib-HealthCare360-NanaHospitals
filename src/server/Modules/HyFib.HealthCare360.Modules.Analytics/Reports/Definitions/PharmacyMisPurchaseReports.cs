using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

/// <summary>
/// RPT-37: purchases by supplier and month, or by item category and month, with what went back and the change on the month before.
/// A month is a calendar month, shown for the days of it inside the period: choose whole months for a fair comparison. The change is
/// against the same supplier's (or category's) net purchases in the month before, and is blank when there were none then or that
/// month is before the period.
/// </summary>
internal sealed class PurchaseAnalysisReport : ReportDefinition
{
    private const string BySupplier = "supplier";
    private const string ByCategory = "category";

    public override ReportDescriptor Descriptor { get; } = new(
        "purchase-analysis",
        "Purchase analysis report",
        ReportCategory.Mis,
        "Purchases by supplier and month, or by item category and month: invoices, taxable value, GST, purchases, returns, net purchases and the change on the month before.",
        "Purchases = lines of the supplier invoices received in the month (posted goods receipts), taxable value plus GST. Returns = lines of the debit notes posted in the month, taxable value plus GST. Net purchases = purchases − returns. " +
        "A month is a calendar month, counted for the days of it inside the period. Change % = net purchases against the same supplier's (or category's) net purchases in the month before; blank when that month had none or lies before the period.",
        Audience.Stock,
        [
            P.Period(ReportPeriods.ThisFinancialYear),
            P.Facility(),
            P.Store(),
            P.Vendor(),
            P.Choice(ReportKeys.GroupBy, "Show by", [new(BySupplier, "Supplier and month"), new(ByCategory, "Item category and month")], BySupplier),
        ],
        [
            C.Text("key", "Supplier"),
            new ReportColumn("month", "Month", ReportValueType.Month),
            C.Int("invoices", "Invoices"),
            C.Money("taxable", "Taxable value"),
            C.Money("gst", "GST"),
            C.Money("purchases", "Purchases"),
            C.Money("returns", "Returns"),
            C.Money("net", "Net purchases"),
            C.Pct("change", "Change on the month before %"),
        ],
        new ReportChartHint(ReportChartType.Bar, "key", ["net"]),
        DefaultSort: "key");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var byCategory = ctx.Args.Text(ReportKeys.GroupBy) == ByCategory;
        var bought = await ctx.ListAsync(
            PurchaseBooks.Lines(ctx)
                .Select(l => new { Key = byCategory ? l.CategoryId : (Guid?)l.VendorId, l.ReceivedOn.Year, l.ReceivedOn.Month, l.GrnId, l.TaxableAmount, l.Gst, l.LineTotal })
                .GroupBy(l => new { l.Key, l.Year, l.Month })
                .Select(g => new Bought(g.Key.Key, g.Key.Year, g.Key.Month, g.Select(l => l.GrnId).Distinct().Count(), g.Sum(l => l.TaxableAmount), g.Sum(l => l.Gst), g.Sum(l => l.LineTotal))),
            ct);
        var offset = AnalyticsClock.OffsetMinutes;
        var returned = await ctx.ListAsync(
            (from l in ctx.Db.Set<VendorDebitNoteLine>().AsNoTracking()
             join n in PurchaseBooks.Returns(ctx) on l.VendorDebitNoteId equals n.Id
             join i in PurchaseBooks.Items(ctx) on l.ItemId equals i.Id
             select new
             {
                 Key = byCategory ? i.CategoryId : (Guid?)n.VendorId,
                 Day = DateOnly.FromDateTime(n.PostedAt!.Value.AddMinutes(offset).UtcDateTime),
                 Value = l.TaxableAmount + l.CgstAmount + l.SgstAmount + l.IgstAmount,
             })
            .GroupBy(x => new { x.Key, x.Day })
            .Select(g => new Returned(g.Key.Key, g.Key.Day, g.Sum(x => x.Value))),
            ct);

        var figures = new Dictionary<(Guid? Key, DateOnly Month), MonthFigures>();
        foreach (var b in bought)
        {
            var key = (b.Key, new DateOnly(b.Year, b.Month, 1));
            figures[key] = new MonthFigures(b.Invoices, b.Taxable, b.Gst, b.Purchases, 0m);
        }

        foreach (var r in returned)
        {
            var key = (r.Key, new DateOnly(r.Day.Year, r.Day.Month, 1));
            var existing = figures.GetValueOrDefault(key) ?? new MonthFigures(0, 0m, 0m, 0m, 0m);
            figures[key] = existing with { Returns = existing.Returns + r.Value };
        }

        var names = byCategory
            ? await Names.ItemCategoriesAsync(ctx, figures.Keys.Select(k => k.Key), ct)
            : await Names.VendorsAsync(ctx, figures.Keys.Select(k => k.Key), ct);
        string NameOf(Guid? key) => Labels.Name(names, key, byCategory ? "Uncategorised" : "Unknown supplier");
        var rows = figures
            .Select(kv => (kv.Key.Key, kv.Key.Month, Figure: kv.Value, Name: NameOf(kv.Key.Key)))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Month)
            .Select(x =>
            {
                var net = x.Figure.Purchases - x.Figure.Returns;
                var before = figures.TryGetValue((x.Key, x.Month.AddMonths(-1)), out var previous) ? previous.Purchases - previous.Returns : (decimal?)null;
                var change = before is { } prior && prior != 0m ? Math.Round((net - prior) / Math.Abs(prior) * 100m, 1, MidpointRounding.AwayFromZero) : (decimal?)null;
                return new object?[]
                {
                    x.Name, x.Month, x.Figure.Invoices, Figures.Round2(x.Figure.Taxable), Figures.Round2(x.Figure.Gst), Figures.Round2(x.Figure.Purchases), Figures.Round2(x.Figure.Returns), Figures.Round2(net), change,
                };
            })
            .ToList();
        var purchases = figures.Values.Sum(f => f.Purchases);
        var returns = figures.Values.Sum(f => f.Returns);

        return new ReportData(rows)
        {
            Columns = byCategory ? [C.Text("key", "Item category"), .. Descriptor.Columns.Skip(1)] : null,
            Totals = ["Total", null, figures.Values.Sum(f => f.Invoices), Figures.Round2(figures.Values.Sum(f => f.Taxable)), Figures.Round2(figures.Values.Sum(f => f.Gst)), Figures.Round2(purchases), Figures.Round2(returns),
                Figures.Round2(purchases - returns), null],
            Summary =
            [
                new("purchases", "Purchases", Figures.Round2(purchases), ReportValueType.Money),
                new("returns", "Returns", Figures.Round2(returns), ReportValueType.Money),
                new("net", "Net purchases", Figures.Round2(purchases - returns), ReportValueType.Money),
            ],
        };
    }

    private sealed record Bought(Guid? Key, int Year, int Month, int Invoices, decimal Taxable, decimal Gst, decimal Purchases);

    private sealed record Returned(Guid? Key, DateOnly Day, decimal Value);

    private sealed record MonthFigures(int Invoices, decimal Taxable, decimal Gst, decimal Purchases, decimal Returns);
}

/// <summary>RPT-38: per product, what came in, by source.</summary>
internal sealed class ProductInwardAnalysisReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "product-inward-analysis",
        "Product inward analysis report",
        ReportCategory.Mis,
        "For each product, the stock that came in during the period, by source: purchase receipts (free goods included), transfers in, returns to stock, positive adjustments and opening stock.",
        "From the stock ledger: movements of the period that added stock, in base units (tablets, ml). Purchases = goods receipts, paid and free units together; transfers in = stock received from another store; returns = stock handed back to the store " +
        "(sales returns, ward returns); adjustments = approved corrections that added stock (stock counts included); opening = opening balances loaded. Value = quantity × the unit cost on the movement. Without a store, transfers between stores appear as in and out.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store(), P.Item(), P.Manufacturer()],
        [
            C.Text("item", "Item"),
            C.Text("manufacturer", "Manufacturer"),
            C.Dec("purchases", "Purchases (incl. free)"),
            C.Dec("transfersIn", "Transfers in"),
            C.Dec("returns", "Returns to stock"),
            C.Dec("adjustments", "Positive adjustments"),
            C.Dec("opening", "Opening stock"),
            C.Dec("total", "Total in"),
            C.Money("value", "Value at cost"),
        ],
        new ReportChartHint(ReportChartType.StackedBar, "item", ["purchases", "transfersIn", "returns", "adjustments", "opening"]),
        DefaultSort: "total",
        DefaultSortDescending: true);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var manufacturer = ctx.Args.Manufacturer;
        var flows = await ctx.ListAsync(
            StockBooks.LedgerInPeriod(ctx)
                .Where(e => e.Quantity > 0
                            && (e.MovementType == StockMovementType.Grn || e.MovementType == StockMovementType.TransferIn || e.MovementType == StockMovementType.Return
                                || e.MovementType == StockMovementType.Adjustment || e.MovementType == StockMovementType.Opening)
                            && (manufacturer == null || PurchaseBooks.Items(ctx).Any(i => i.Id == e.ItemId && i.Manufacturer == manufacturer)))
                .GroupBy(e => e.ItemId)
                .Select(g => new Inward(
                    g.Key,
                    g.Sum(e => e.MovementType == StockMovementType.Grn ? e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.TransferIn ? e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.Return ? e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.Adjustment ? e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.Opening ? e.Quantity : 0m),
                    g.Sum(e => e.Quantity * e.UnitCost))),
            ct);
        var cards = await StockBooks.CardsAsync(ctx, flows.Select(f => (Guid?)f.ItemId), ct);
        var rows = flows
            .Select(f => (Flow: f, Card: cards.GetValueOrDefault(f.ItemId)))
            .OrderByDescending(x => x.Flow.Total).ThenBy(x => x.Card?.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new object?[]
            {
                x.Card?.NameOrUnknown ?? "Unknown item", x.Card?.Manufacturer, x.Flow.Purchases, x.Flow.TransfersIn, x.Flow.Returns, x.Flow.Adjustments, x.Flow.Opening, x.Flow.Total,
                Figures.Round2(x.Flow.Value),
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, flows.Sum(f => f.Purchases), flows.Sum(f => f.TransfersIn), flows.Sum(f => f.Returns), flows.Sum(f => f.Adjustments), flows.Sum(f => f.Opening),
                flows.Sum(f => f.Total), Figures.Round2(flows.Sum(f => f.Value))],
            Summary =
            [
                new("products", "Products", flows.Count, ReportValueType.Integer),
                new("value", "Value at cost", Figures.Round2(flows.Sum(f => f.Value)), ReportValueType.Money),
            ],
        };
    }

    private sealed record Inward(Guid ItemId, decimal Purchases, decimal TransfersIn, decimal Returns, decimal Adjustments, decimal Opening, decimal Value)
    {
        public decimal Total => Purchases + TransfersIn + Returns + Adjustments + Opening;
    }
}

/// <summary>RPT-39: sales and sales returns by HSN code, side by side.</summary>
internal sealed class SalesReturnHsnReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "sales-return-hsn",
        "Sales and sales return HSN report",
        ReportCategory.Mis,
        "For each HSN code, unit and GST rate: what was sold, what was returned and the net, side by side, with taxable value and GST.",
        "Pharmacy invoices sold in the period (cancelled invoices left out), and the sales returns made in the period at the GST their lines were charged. Net = sales − returns. " +
        "HSN code is the code on the sale line; unit is the item's GST unit quantity code. The net columns are the Sales tax report by HSN code and unit for the same period.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store()],
        [
            C.Text("hsn", "HSN code"),
            C.Text("uqc", "Unit (UQC)"),
            C.Dec("rate", "GST rate %"),
            C.Dec("salesQuantity", "Sales quantity"),
            C.Money("salesTaxable", "Sales taxable value"),
            C.Money("salesGst", "Sales GST"),
            C.Dec("returnQuantity", "Returns quantity"),
            C.Money("returnTaxable", "Returns taxable value"),
            C.Money("returnGst", "Returns GST"),
            C.Dec("netQuantity", "Net quantity"),
            C.Money("netTaxable", "Net taxable value"),
            C.Money("netGst", "Net GST"),
            C.Money("netValue", "Net value"),
        ],
        new ReportChartHint(ReportChartType.Bar, "hsn", ["salesTaxable", "returnTaxable"]),
        DefaultSort: "hsn");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (sold, returned) = await TaxBooks.OutwardPartsAsync(ctx, ct);
        var sales = (await TaxBooks.HsnSummaryAsync(ctx, sold, ct)).ToDictionary(l => (l.Hsn, l.Uqc, l.Rate));
        var returns = (await TaxBooks.HsnSummaryAsync(ctx, returned, ct)).ToDictionary(l => (l.Hsn, l.Uqc, l.Rate));
        var keys = sales.Keys.Union(returns.Keys).OrderBy(k => k.Hsn, StringComparer.Ordinal).ThenBy(k => k.Rate).ThenBy(k => k.Uqc, StringComparer.Ordinal).ToList();

        // Returns are carried negative in the tax books; here they are shown as what was taken back.
        var lines = keys
            .Select(k =>
            {
                var s = sales.GetValueOrDefault(k);
                var r = returns.GetValueOrDefault(k);
                var (rq, rt, rg) = (-(r?.Quantity ?? 0m), -(r?.Taxable ?? 0m), -(r?.Tax ?? 0m));
                var (sq, st, sg) = (s?.Quantity ?? 0m, s?.Taxable ?? 0m, s?.Tax ?? 0m);
                return (Key: k, sq, st, sg, rq, rt, rg);
            })
            .ToList();
        var rows = lines
            .Select(l => new object?[]
            {
                l.Key.Hsn, l.Key.Uqc, l.Key.Rate, l.sq, Figures.Round2(l.st), Figures.Round2(l.sg), l.rq, Figures.Round2(l.rt), Figures.Round2(l.rg), l.sq - l.rq,
                Figures.Round2(l.st - l.rt), Figures.Round2(l.sg - l.rg), Figures.Round2(l.st - l.rt + l.sg - l.rg),
            })
            .ToList();
        decimal Sum(Func<(decimal sq, decimal st, decimal sg, decimal rq, decimal rt, decimal rg), decimal> pick) =>
            Figures.Round2(lines.Sum(l => pick((l.sq, l.st, l.sg, l.rq, l.rt, l.rg))));
        var netTaxable = Sum(l => l.st - l.rt);
        var netGst = Sum(l => l.sg - l.rg);

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, lines.Sum(l => l.sq), Sum(l => l.st), Sum(l => l.sg), lines.Sum(l => l.rq), Sum(l => l.rt), Sum(l => l.rg), lines.Sum(l => l.sq - l.rq), netTaxable, netGst, netTaxable + netGst],
            Summary =
            [
                new("netTaxable", "Net taxable value", netTaxable, ReportValueType.Money),
                new("netGst", "Net GST", netGst, ReportValueType.Money),
            ],
        };
    }
}

/// <summary>RPT-41: purchases, sales and stock of each manufacturer.</summary>
internal sealed class ManufacturerWiseReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "manufacturer-wise",
        "Manufacturer wise report",
        ReportCategory.Mis,
        "For each manufacturer: what was bought from suppliers and what was sold in the period, and the stock held of its products now.",
        "Items are grouped by the manufacturer written on the item master, trimmed and without regard to case; an item with none is grouped as Not recorded. Purchases = posted supplier invoice lines of the period (taxable value, and with GST). " +
        "Sales = invoice lines of the period less returns (taxable value, and net value). Stock = quantity on hand now at the batch purchase rate and at MRP, in the chosen store or in every store.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store(), P.Manufacturer()],
        [
            C.Text("manufacturer", "Manufacturer"),
            C.Int("items", "Products"),
            C.Money("purchaseTaxable", "Purchases (taxable)"),
            C.Money("purchaseValue", "Purchases incl. GST"),
            C.Money("salesTaxable", "Sales (taxable)"),
            C.Money("salesValue", "Net sales value"),
            C.Money("stockCost", "Stock at cost"),
            C.Money("stockMrp", "Stock at MRP"),
        ],
        new ReportChartHint(ReportChartType.Bar, "manufacturer", ["purchaseTaxable", "salesTaxable", "stockCost"]),
        DefaultSort: "salesValue",
        DefaultSortDescending: true);

    private sealed record Bought(Guid ItemId, decimal Taxable, decimal Total);

    private sealed record Held(Guid ItemId, decimal Cost, decimal Mrp);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var purchases = await ctx.ListAsync(
            PurchaseBooks.Lines(ctx, filterManufacturer: false).GroupBy(l => l.ItemId).Select(g => new Bought(g.Key, g.Sum(l => l.TaxableAmount), g.Sum(l => l.LineTotal))), ct);
        var sales = await ctx.ListAsync(
            SalesBooks.Lines(ctx, filterManufacturer: false).GroupBy(l => l.ItemId)
                .Select(g => new Bought(g.Key, g.Sum(l => l.TaxableAmount * l.Kept), g.Sum(l => l.NetAmount - l.RefundedAmount))),
            ct);
        var held = await ctx.ListAsync(
            StockBooks.OnHand(ctx).GroupBy(b => b.ItemId).Select(g => new Held(g.Key, g.Sum(b => b.QuantityOnHand * b.PurchaseRate), g.Sum(b => b.QuantityOnHand * b.Mrp))), ct);

        var ids = purchases.Select(p => p.ItemId).Concat(sales.Select(s => s.ItemId)).Concat(held.Select(h => h.ItemId)).Select(i => (Guid?)i).ToList();
        var cards = await StockBooks.CardsAsync(ctx, ids, ct);
        var wanted = ctx.Args.Manufacturer is { } chosen ? StockBooks.ManufacturerKey(chosen) : null;
        string KeyOf(Guid itemId) => StockBooks.ManufacturerKey(cards.GetValueOrDefault(itemId)?.Manufacturer);

        var makers = purchases.Select(p => p.ItemId).Concat(sales.Select(s => s.ItemId)).Concat(held.Select(h => h.ItemId)).Distinct()
            .GroupBy(KeyOf)
            .Where(g => wanted is null || g.Key == wanted)
            .Select(g => new
            {
                g.Key,
                Items = g.ToHashSet(),

                // The name as it is written on the items, the first spelling in alphabetical order when they differ.
                Name = g.Key.Length == 0
                    ? "Not recorded"
                    : g.Select(id => cards.GetValueOrDefault(id)?.Manufacturer?.Trim()).Where(n => !string.IsNullOrEmpty(n)).OrderBy(n => n, StringComparer.Ordinal).First()!,
            })
            .ToList();
        var rows = makers
            .Select(m =>
            {
                var bought = purchases.Where(p => m.Items.Contains(p.ItemId)).ToList();
                var sold = sales.Where(s => m.Items.Contains(s.ItemId)).ToList();
                var stock = held.Where(h => m.Items.Contains(h.ItemId)).ToList();
                return (Name: m.Name, Items: m.Items.Count, PurchaseTaxable: bought.Sum(b => b.Taxable), PurchaseValue: bought.Sum(b => b.Total), SalesTaxable: sold.Sum(s => s.Taxable),
                    SalesValue: sold.Sum(s => s.Total), StockCost: stock.Sum(h => h.Cost), StockMrp: stock.Sum(h => h.Mrp));
            })
            .OrderByDescending(m => m.SalesValue).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ReportData(rows.Select(m => new object?[]
        {
            m.Name, m.Items, Figures.Round2(m.PurchaseTaxable), Figures.Round2(m.PurchaseValue), Figures.Round2(m.SalesTaxable), Figures.Round2(m.SalesValue), Figures.Round2(m.StockCost), Figures.Round2(m.StockMrp),
        }).ToList())
        {
            Totals = ["Total", rows.Sum(m => m.Items), Figures.Round2(rows.Sum(m => m.PurchaseTaxable)), Figures.Round2(rows.Sum(m => m.PurchaseValue)), Figures.Round2(rows.Sum(m => m.SalesTaxable)),
                Figures.Round2(rows.Sum(m => m.SalesValue)), Figures.Round2(rows.Sum(m => m.StockCost)), Figures.Round2(rows.Sum(m => m.StockMrp))],
            Summary =
            [
                new("manufacturers", "Manufacturers", rows.Count, ReportValueType.Integer),
                new("stockCost", "Stock at cost", Figures.Round2(rows.Sum(m => m.StockCost)), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>RPT-42: the free (scheme, bonus) quantities received.</summary>
internal sealed class FreeQuantityDetailsReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "free-quantity-details",
        "Free quantity details report",
        ReportCategory.Mis,
        "The free (scheme or bonus) goods received with supplier invoices in the period, by supplier, invoice and item, with their value at the purchase rate.",
        "Lines of the posted supplier invoices received in the period that carried free units, added up by invoice and item. Quantities are in purchase units (packs); the base-unit column counts tablets, ml and the like as added to stock. " +
        "Value = free quantity × the rate on the invoice line (before discount): what the free goods would have cost.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store(), P.Vendor(), P.Item(), P.Manufacturer()],
        [
            C.Text("vendor", "Supplier"),
            C.Text("invoice", "Supplier invoice no."),
            C.Date("invoiceDate", "Invoice date"),
            C.Text("grn", "GRN no."),
            C.Date("receivedOn", "Received on"),
            C.Text("item", "Item"),
            C.Dec("quantity", "Quantity paid for"),
            C.Dec("free", "Free quantity"),
            C.Dec("freeBase", "Free (base units)"),
            C.Money("value", "Value at purchase rate"),
        ],
        new ReportChartHint(ReportChartType.Bar, "vendor", ["value"]),
        DefaultSort: "vendor");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var groups = await ctx.ListAsync(
            PurchaseBooks.Lines(ctx).Where(l => l.FreeQuantity > 0)
                .GroupBy(l => new { l.VendorId, l.GrnId, l.GrnNumber, l.VendorInvoiceNumber, l.VendorInvoiceDate, l.ReceivedOn, l.ItemId })
                .Select(g => new Row(g.Key.VendorId, g.Key.VendorInvoiceNumber, g.Key.VendorInvoiceDate, g.Key.GrnNumber, g.Key.ReceivedOn, g.Key.ItemId, g.Sum(l => l.Quantity), g.Sum(l => l.FreeQuantity),
                    g.Sum(l => l.FreeQuantity * l.UnitsPerPurchaseUnit), g.Sum(l => l.FreeQuantity * l.Rate))),
            ct);
        var vendors = await Names.VendorsAsync(ctx, groups.Select(g => (Guid?)g.VendorId), ct);
        var cards = await StockBooks.CardsAsync(ctx, groups.Select(g => (Guid?)g.ItemId), ct);
        var rows = groups
            .Select(g => (Row: g, Vendor: Labels.Name(vendors, g.VendorId), Card: cards.GetValueOrDefault(g.ItemId)))
            .OrderBy(x => x.Vendor, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Row.ReceivedOn).ThenBy(x => x.Row.Grn, StringComparer.Ordinal).ThenBy(x => x.Card?.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new object?[]
            {
                x.Vendor, x.Row.Invoice, x.Row.InvoiceDate, x.Row.Grn, x.Row.ReceivedOn, x.Card?.NameOrUnknown ?? "Unknown item", x.Row.Quantity, x.Row.Free, x.Row.FreeBase, Figures.Round2(x.Row.Value),
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, null, null, groups.Sum(g => g.Quantity), groups.Sum(g => g.Free), groups.Sum(g => g.FreeBase), Figures.Round2(groups.Sum(g => g.Value))],
            Summary =
            [
                new("lines", "Invoice items with free goods", groups.Count, ReportValueType.Integer),
                new("free", "Free quantity", groups.Sum(g => g.Free), ReportValueType.Decimal),
                new("value", "Value of free goods", Figures.Round2(groups.Sum(g => g.Value)), ReportValueType.Money),
            ],
        };
    }

    private sealed record Row(Guid VendorId, string Invoice, DateOnly? InvoiceDate, string Grn, DateOnly ReceivedOn, Guid ItemId, decimal Quantity, decimal Free, decimal FreeBase, decimal Value);
}
