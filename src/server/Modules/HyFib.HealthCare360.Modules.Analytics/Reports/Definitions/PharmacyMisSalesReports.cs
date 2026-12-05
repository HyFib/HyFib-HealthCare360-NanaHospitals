using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

/// <summary>What was sold of one product (or of one batch of it) in the period, read from the invoice lines that stand.</summary>
internal sealed record ProductSale(Guid ItemId, Guid? BatchId, string? BatchNumber, DateOnly? Expiry, decimal Sold, decimal Returned, decimal Taxable, decimal Gst, decimal Value)
{
    public decimal Net => Sold - Returned;
}

/// <summary>Sales added up by product or by batch, once, for every MIS report that reads them (so Top N, "sold against stock" and the consolidated list agree).</summary>
internal static class ProductSales
{
    /// <summary>Per product: quantity sold and returned, and the taxable value, GST and value of what was kept.</summary>
    public static Task<List<ProductSale>> ByItemAsync(ReportContext ctx, CancellationToken ct) =>
        ctx.ListAsync(
            SalesBooks.Lines(ctx).GroupBy(x => x.ItemId)
                .Select(g => new ProductSale(
                    g.Key, null, null, null, g.Sum(x => x.Quantity), g.Sum(x => x.ReturnedQuantity), g.Sum(x => x.TaxableAmount * x.Kept),
                    g.Sum(x => (x.CgstAmount + x.SgstAmount + x.IgstAmount) * x.Kept), g.Sum(x => x.NetAmount - x.RefundedAmount))),
            ct);

    /// <summary>Per batch: the same, batch by batch.</summary>
    public static Task<List<ProductSale>> ByBatchAsync(ReportContext ctx, CancellationToken ct) =>
        ctx.ListAsync(
            SalesBooks.Lines(ctx).GroupBy(x => new { x.ItemId, x.BatchId })
                .Select(g => new ProductSale(
                    g.Key.ItemId, g.Key.BatchId, g.Max(x => x.BatchNumber), g.Max(x => x.ExpiryDate), g.Sum(x => x.Quantity), g.Sum(x => x.ReturnedQuantity),
                    g.Sum(x => x.TaxableAmount * x.Kept), g.Sum(x => (x.CgstAmount + x.SgstAmount + x.IgstAmount) * x.Kept), g.Sum(x => x.NetAmount - x.RefundedAmount))),
            ct);
}

/// <summary>RPT-30: sales by product, all batches of a product together.</summary>
internal sealed class SalesByProductConsolidatedReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "sales-by-product-consolidated",
        "Sales report by product consolidated",
        ReportCategory.Mis,
        "What was sold in the period, one row per product (every batch of it together): quantity sold and returned, net quantity, taxable value, GST and net value.",
        "Lines of the invoices sold in the period (cancelled invoices left out), added up by product, not by batch. Returned quantity is what was given back against those lines; taxable value, GST and value are for the quantity kept, " +
        "so the total is the Sales report net of returns (before the invoice round-off). The batch-by-batch view is the Sales report product wise detailed.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store(), P.Item(), P.Manufacturer()],
        [
            C.Text("item", "Item"),
            C.Text("manufacturer", "Manufacturer"),
            C.Dec("sold", "Quantity sold"),
            C.Dec("returned", "Returned"),
            C.Dec("net", "Net quantity"),
            C.Money("taxable", "Taxable value"),
            C.Money("gst", "GST"),
            C.Money("value", "Net value"),
        ],
        new ReportChartHint(ReportChartType.Bar, "item", ["value"]),
        DefaultSort: "value",
        DefaultSortDescending: true);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var sales = await ProductSales.ByItemAsync(ctx, ct);
        var cards = await StockBooks.CardsAsync(ctx, sales.Select(s => (Guid?)s.ItemId), ct);
        var rows = sales
            .Select(s => (Sale: s, Card: cards.GetValueOrDefault(s.ItemId)))
            .OrderByDescending(x => x.Sale.Value).ThenBy(x => x.Card?.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new object?[]
            {
                x.Card?.NameOrUnknown ?? "Unknown item", x.Card?.Manufacturer, x.Sale.Sold, x.Sale.Returned, x.Sale.Net, Figures.Round2(x.Sale.Taxable), Figures.Round2(x.Sale.Gst), x.Sale.Value,
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, sales.Sum(s => s.Sold), sales.Sum(s => s.Returned), sales.Sum(s => s.Net), Figures.Round2(sales.Sum(s => s.Taxable)), Figures.Round2(sales.Sum(s => s.Gst)), sales.Sum(s => s.Value)],
            Summary =
            [
                new("products", "Products sold", sales.Count, ReportValueType.Integer),
                new("value", "Net value sold", sales.Sum(s => s.Value), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>The N products that sold most, by quantity or by value: one definition, two views.</summary>
internal abstract class TopProductsReport : ReportDefinition
{
    public const string TopKey = "top";

    protected static ReportParameter Top() =>
        P.Number(TopKey, "Number of products (N)", 20, 1, 500, "How many products to list, the best sellers first.");

    protected static IReadOnlyList<ReportColumn> TopColumns() =>
    [
        C.Int("rank", "Rank"),
        C.Text("item", "Item"),
        C.Text("manufacturer", "Manufacturer"),
        C.Dec("net", "Net quantity"),
        C.Money("value", "Net value"),
        C.Pct("share", "Share of all sales %"),
    ];

    protected abstract bool ByAmount { get; }

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var top = ctx.Args.NumberOf(TopKey) ?? 20;
        var sales = await ProductSales.ByItemAsync(ctx, ct);
        var cards = await StockBooks.CardsAsync(ctx, sales.Select(s => (Guid?)s.ItemId), ct);
        var ranked = sales
            .Select(s => (Sale: s, Name: cards.GetValueOrDefault(s.ItemId)?.NameOrUnknown ?? "Unknown item"))
            .OrderByDescending(x => ByAmount ? x.Sale.Value : x.Sale.Net)
            .ThenByDescending(x => ByAmount ? x.Sale.Net : x.Sale.Value)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Take(top)
            .ToList();
        var allValue = sales.Sum(s => s.Value);
        var rows = ranked
            .Select((x, i) => new object?[]
            {
                i + 1, x.Name, cards.GetValueOrDefault(x.Sale.ItemId)?.Manufacturer, x.Sale.Net, x.Sale.Value, KpiMath.Percent(x.Sale.Value, allValue),
            })
            .ToList();
        var shownValue = ranked.Sum(x => x.Sale.Value);

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, ranked.Sum(x => x.Sale.Net), shownValue, KpiMath.Percent(shownValue, allValue)],
            Notes = [$"Showing the top {rows.Count} of {sales.Count} products sold in the period."],
            Summary =
            [
                new("shown", "Products listed", rows.Count, ReportValueType.Integer),
                new("value", "Net value of those listed", shownValue, ReportValueType.Money),
                new("share", "Share of all sales", KpiMath.Percent(shownValue, allValue), ReportValueType.Percent),
            ],
        };
    }
}

/// <summary>RPT-31: the N products with the most net quantity sold.</summary>
internal sealed class TopProductsByQuantityReport : TopProductsReport
{
    public override ReportDescriptor Descriptor { get; } = new(
        "top-products-by-quantity",
        "Top N report by product",
        ReportCategory.Mis,
        "The N products that sold the most units in the period, best seller first.",
        "Net quantity = quantity sold less quantity returned, from the invoices sold in the period (cancelled invoices left out), all batches of a product together. N is the number of products asked for (20 unless changed). " +
        "Ties are broken by value. The share is the product's net value against the value of every product sold.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store(), P.Manufacturer(), Top()],
        TopColumns(),
        new ReportChartHint(ReportChartType.Bar, "item", ["net"]),
        DefaultSort: "rank");

    protected override bool ByAmount => false;
}

/// <summary>RPT-32: the N products with the highest net sales value.</summary>
internal sealed class TopProductsByAmountReport : TopProductsReport
{
    public override ReportDescriptor Descriptor { get; } = new(
        "top-products-by-amount",
        "Top N report by amount",
        ReportCategory.Mis,
        "The N products that brought in the most money in the period, biggest first.",
        "Net value = what was charged on the invoices sold in the period (cancelled invoices left out) less what was refunded for returns, all batches of a product together. N is the number of products asked for (20 unless changed). " +
        "Ties are broken by quantity. The share is the product's net value against the value of every product sold.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store(), P.Manufacturer(), Top()],
        TopColumns(),
        new ReportChartHint(ReportChartType.Bar, "item", ["value"]),
        DefaultSort: "rank");

    protected override bool ByAmount => true;
}

/// <summary>What was sold of a product (or batch) in the period against what is on the shelf now.</summary>
internal abstract class SoldVersusStockReport : ReportDefinition
{
    protected abstract bool PerBatch { get; }

    protected static IReadOnlyList<ReportColumn> Columns(bool perBatch) =>
    [
        C.Text("item", "Item"),
        C.Text("manufacturer", "Manufacturer"),
        .. perBatch ? new[] { C.Text("batch", "Batch"), C.Date("expiry", "Expiry") } : Array.Empty<ReportColumn>(),
        C.Dec("sold", "Quantity sold"),
        C.Dec("returned", "Returned"),
        C.Dec("net", "Net quantity sold"),
        C.Dec("onHand", "On hand now"),
        C.Days("cover", "Days of stock at this rate"),
    ];

    private sealed record Stock(Guid ItemId, Guid? BatchId, string? BatchNumber, DateOnly? Expiry, decimal OnHand);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var manufacturer = ctx.Args.Manufacturer;
        var onHand = StockBooks.OnHand(ctx)
            .Where(b => manufacturer == null || PurchaseBooks.Items(ctx).Any(i => i.Id == b.ItemId && i.Manufacturer == manufacturer));
        var sold = PerBatch ? await ProductSales.ByBatchAsync(ctx, ct) : await ProductSales.ByItemAsync(ctx, ct);
        var stock = PerBatch
            ? await ctx.ListAsync(onHand.Select(b => new Stock(b.ItemId, b.Id, b.BatchNumber, b.ExpiryDate, b.QuantityOnHand)), ct)
            : await ctx.ListAsync(onHand.GroupBy(b => b.ItemId).Select(g => new Stock(g.Key, null, null, null, g.Sum(b => b.QuantityOnHand))), ct);

        // A row for everything sold or still on the shelf: the key is the batch, or the product.
        var keyed = new Dictionary<(Guid, Guid?), (ProductSale? Sale, Stock? Stock)>();
        foreach (var s in sold)
        {
            keyed[(s.ItemId, s.BatchId)] = (s, null);
        }

        foreach (var h in stock)
        {
            var key = (h.ItemId, h.BatchId);
            keyed[key] = (keyed.TryGetValue(key, out var existing) ? existing.Sale : null, h);
        }

        var cards = await StockBooks.CardsAsync(ctx, keyed.Keys.Select(k => (Guid?)k.Item1), ct);
        var days = ctx.Args.DayCount;
        var lines = keyed
            .Select(kv =>
            {
                var card = cards.GetValueOrDefault(kv.Key.Item1);
                var (sale, held) = kv.Value;
                return new
                {
                    Name = card?.NameOrUnknown ?? "Unknown item",
                    card?.Manufacturer,
                    Batch = sale?.BatchNumber ?? held?.BatchNumber,
                    Expiry = sale?.Expiry ?? held?.Expiry,
                    Sold = sale?.Sold ?? 0m,
                    Returned = sale?.Returned ?? 0m,
                    Net = sale?.Net ?? 0m,
                    OnHand = held?.OnHand ?? 0m,
                };
            })
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Batch, StringComparer.Ordinal)
            .ToList();
        var rows = lines
            .Select(l =>
            {
                var cover = l.Net > 0 && days > 0 ? Figures.Round1((double)(l.OnHand / (l.Net / days))) : null;
                return PerBatch
                    ? new object?[] { l.Name, l.Manufacturer, l.Batch, l.Expiry, l.Sold, l.Returned, l.Net, l.OnHand, cover }
                    : [l.Name, l.Manufacturer, l.Sold, l.Returned, l.Net, l.OnHand, cover];
            })
            .ToList();
        var totals = PerBatch
            ? new object?[] { "Total", null, null, null, lines.Sum(l => l.Sold), lines.Sum(l => l.Returned), lines.Sum(l => l.Net), lines.Sum(l => l.OnHand), null }
            : ["Total", null, lines.Sum(l => l.Sold), lines.Sum(l => l.Returned), lines.Sum(l => l.Net), lines.Sum(l => l.OnHand), null];

        return new ReportData(rows)
        {
            Totals = totals,
            Notes = ["On hand is the stock on the shelf now, not at the end of the period."],
            Summary =
            [
                new("rows", PerBatch ? "Batches" : "Products", rows.Count, ReportValueType.Integer),
                new("net", "Net quantity sold", lines.Sum(l => l.Net), ReportValueType.Decimal),
                new("onHand", "On hand now", lines.Sum(l => l.OnHand), ReportValueType.Decimal),
            ],
        };
    }
}

/// <summary>RPT-33: batch by batch, what sold against what is left.</summary>
internal sealed class BatchSoldVersusStockReport : SoldVersusStockReport
{
    public override ReportDescriptor Descriptor { get; } = new(
        "batch-sold-vs-stock",
        "Batch wise product sold vs current stock",
        ReportCategory.Mis,
        "For each batch sold in the period or still on the shelf: the net quantity sold in the period against the quantity on hand now.",
        "Net quantity sold = quantity sold less returned, from the invoices sold in the period (cancelled invoices left out). On hand now = the batch's quantity on hand in the chosen store, or in every store. " +
        "A batch sold out shows nought on hand; a batch that did not sell shows nought sold. Days of stock = on hand ÷ the average daily quantity sold in the period.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store(), P.Item(), P.Manufacturer()],
        Columns(true),
        null,
        DefaultSort: "item");

    protected override bool PerBatch => true;
}

/// <summary>RPT-34: product by product, what sold against what is left.</summary>
internal sealed class ProductSoldVersusStockReport : SoldVersusStockReport
{
    public override ReportDescriptor Descriptor { get; } = new(
        "product-sold-vs-stock",
        "Product sold vs current stock",
        ReportCategory.Mis,
        "For each product sold in the period or still on the shelf: the net quantity sold in the period against the quantity on hand now, all batches together.",
        "Net quantity sold = quantity sold less returned, from the invoices sold in the period (cancelled invoices left out). On hand now = quantity on hand in every batch of the chosen store, or of every store. " +
        "Days of stock = on hand ÷ the average daily quantity sold in the period.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store(), P.Item(), P.Manufacturer()],
        Columns(false),
        new ReportChartHint(ReportChartType.Bar, "item", ["net", "onHand"]),
        DefaultSort: "item");

    protected override bool PerBatch => false;
}

/// <summary>RPT-35: per supplier, the medicines bought.</summary>
internal sealed class SupplierWisePurchaseReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "supplier-wise-purchase",
        "Supplier wise medicine purchase report",
        ReportCategory.Mis,
        "For each supplier, the medicines bought in the period: quantity, free quantity, average rate, taxable value and value.",
        "Lines of the supplier invoices received in the period, added up by supplier and item. Quantity and free quantity are in purchase units (packs); average rate = taxable value ÷ quantity paid for. " +
        "The totals are those of the Consolidated purchase list for the same period.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store(), P.Vendor(), P.Item(), P.Manufacturer()],
        [
            C.Text("vendor", "Supplier"),
            C.Text("item", "Item"),
            C.Text("manufacturer", "Manufacturer"),
            C.Dec("quantity", "Quantity"),
            C.Dec("free", "Free quantity"),
            C.Money("averageRate", "Average rate"),
            C.Money("taxable", "Taxable value"),
            C.Money("gst", "GST"),
            C.Money("total", "Value incl. GST"),
            C.Int("invoices", "Invoices"),
        ],
        new ReportChartHint(ReportChartType.Bar, "vendor", ["taxable"]),
        DefaultSort: "vendor");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var groups = await ctx.ListAsync(
            PurchaseBooks.Lines(ctx).GroupBy(l => new { l.VendorId, l.ItemId })
                .Select(g => new Row(g.Key.VendorId, g.Key.ItemId, g.Sum(l => l.Quantity), g.Sum(l => l.FreeQuantity), g.Sum(l => l.TaxableAmount), g.Sum(l => l.Gst), g.Sum(l => l.LineTotal),
                    g.Select(l => l.GrnId).Distinct().Count())),
            ct);
        var vendors = await Names.VendorsAsync(ctx, groups.Select(g => (Guid?)g.VendorId), ct);
        var cards = await StockBooks.CardsAsync(ctx, groups.Select(g => (Guid?)g.ItemId), ct);
        var rows = groups
            .Select(g => (Row: g, Vendor: Labels.Name(vendors, g.VendorId), Card: cards.GetValueOrDefault(g.ItemId)))
            .OrderBy(x => x.Vendor, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Card?.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new object?[]
            {
                x.Vendor, x.Card?.NameOrUnknown ?? "Unknown item", x.Card?.Manufacturer, x.Row.Quantity, x.Row.Free, x.Row.Quantity == 0 ? null : Figures.Round2(x.Row.Taxable / x.Row.Quantity),
                x.Row.Taxable, x.Row.Gst, x.Row.Total, x.Row.Invoices,
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, groups.Sum(g => g.Quantity), groups.Sum(g => g.Free), null, groups.Sum(g => g.Taxable), groups.Sum(g => g.Gst), groups.Sum(g => g.Total), null],
            Summary =
            [
                new("suppliers", "Suppliers", groups.Select(g => g.VendorId).Distinct().Count(), ReportValueType.Integer),
                new("taxable", "Taxable value", groups.Sum(g => g.Taxable), ReportValueType.Money),
                new("total", "Value incl. GST", groups.Sum(g => g.Total), ReportValueType.Money),
            ],
        };
    }

    private sealed record Row(Guid VendorId, Guid ItemId, decimal Quantity, decimal Free, decimal Taxable, decimal Gst, decimal Total, int Invoices);
}

/// <summary>RPT-36: per medicine, the suppliers it was bought from, as a rate comparison.</summary>
internal sealed class MedicineWiseSupplierPurchaseReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "medicine-wise-supplier-purchase",
        "Medicine wise supplier purchase report",
        ReportCategory.Mis,
        "For each medicine, the suppliers it was bought from in the period, with quantity, rates and value, so the rates can be compared.",
        "Lines of the supplier invoices received in the period, added up by item and supplier. Quantity is in purchase units (packs); average rate = taxable value ÷ quantity paid for; lowest and highest rate are the invoice rates per pack before discount. " +
        "Above the cheapest % = how much dearer the supplier's average rate is than the cheapest supplier's average rate for the same medicine.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store(), P.Vendor(), P.Item(), P.Manufacturer()],
        [
            C.Text("item", "Item"),
            C.Text("manufacturer", "Manufacturer"),
            C.Text("vendor", "Supplier"),
            C.Int("invoices", "Invoices"),
            C.Dec("quantity", "Quantity"),
            C.Dec("free", "Free quantity"),
            C.Money("lowestRate", "Lowest rate"),
            C.Money("highestRate", "Highest rate"),
            C.Money("averageRate", "Average rate"),
            C.Pct("aboveCheapest", "Above the cheapest %"),
            C.Money("taxable", "Taxable value"),
            C.Money("total", "Value incl. GST"),
            C.Date("lastBought", "Last bought"),
        ],
        null,
        DefaultSort: "item");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var groups = await ctx.ListAsync(
            PurchaseBooks.Lines(ctx).GroupBy(l => new { l.ItemId, l.VendorId })
                .Select(g => new Row(g.Key.ItemId, g.Key.VendorId, g.Select(l => l.GrnId).Distinct().Count(), g.Sum(l => l.Quantity), g.Sum(l => l.FreeQuantity), g.Min(l => l.Rate), g.Max(l => l.Rate),
                    g.Sum(l => l.TaxableAmount), g.Sum(l => l.LineTotal), g.Max(l => l.ReceivedOn))),
            ct);
        var vendors = await Names.VendorsAsync(ctx, groups.Select(g => (Guid?)g.VendorId), ct);
        var cards = await StockBooks.CardsAsync(ctx, groups.Select(g => (Guid?)g.ItemId), ct);
        var cheapest = groups
            .Where(g => g.Quantity > 0)
            .GroupBy(g => g.ItemId)
            .ToDictionary(g => g.Key, g => g.Min(r => r.Taxable / r.Quantity));
        var rows = groups
            .Select(g => (Row: g, Vendor: Labels.Name(vendors, g.VendorId), Card: cards.GetValueOrDefault(g.ItemId)))
            .OrderBy(x => x.Card?.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Row.Quantity == 0 ? decimal.MaxValue : x.Row.Taxable / x.Row.Quantity).ThenBy(x => x.Vendor, StringComparer.OrdinalIgnoreCase)
            .Select(x =>
            {
                var average = x.Row.Quantity == 0 ? (decimal?)null : x.Row.Taxable / x.Row.Quantity;
                var best = cheapest.GetValueOrDefault(x.Row.ItemId);
                return new object?[]
                {
                    x.Card?.NameOrUnknown ?? "Unknown item", x.Card?.Manufacturer, x.Vendor, x.Row.Invoices, x.Row.Quantity, x.Row.Free, x.Row.Lowest, x.Row.Highest,
                    average is { } a ? Figures.Round2(a) : null, average is { } avg && best > 0 ? Math.Round((avg / best - 1m) * 100m, 1, MidpointRounding.AwayFromZero) : null,
                    x.Row.Taxable, x.Row.Total, x.Row.LastBought,
                };
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, groups.Sum(g => g.Quantity), groups.Sum(g => g.Free), null, null, null, null, groups.Sum(g => g.Taxable), groups.Sum(g => g.Total), null],
            Summary =
            [
                new("items", "Medicines", groups.Select(g => g.ItemId).Distinct().Count(), ReportValueType.Integer),
                new("taxable", "Taxable value", groups.Sum(g => g.Taxable), ReportValueType.Money),
                new("total", "Value incl. GST", groups.Sum(g => g.Total), ReportValueType.Money),
            ],
        };
    }

    private sealed record Row(Guid ItemId, Guid VendorId, int Invoices, decimal Quantity, decimal Free, decimal Lowest, decimal Highest, decimal Taxable, decimal Total, DateOnly LastBought);
}
