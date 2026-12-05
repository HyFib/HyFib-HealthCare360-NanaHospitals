using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

/// <summary>RPT-17: gross margin on what was sold, product by product and batch by batch (the day-wise view is "Pharmacy sales and margin").</summary>
internal sealed class SalesMarginByProductReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "sales-margin-by-product",
        "Sales margin product wise detailed",
        ReportCategory.Margin,
        "Gross margin on what was sold in the period, item by item and batch by batch: quantity kept, sales excl. GST, what the goods cost, margin and margin %.",
        "Invoices sold in the period, cancelled invoices left out; returns are deducted. Sales excl. GST = taxable value of the quantity kept. Cost = quantity kept × the unit cost fixed on the invoice line when it was sold (excl. GST); lines sold before the cost was kept use the batch's purchase rate. " +
        "Gross margin = sales excl. GST − cost; margin % = margin ÷ sales excl. GST. Net sales less cost of goods sold, as in the Pharmacy sales and margin report.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store(), P.Item(), P.Manufacturer()],
        [
            C.Text("item", "Item"),
            C.Text("manufacturer", "Manufacturer"),
            C.Text("batch", "Batch"),
            C.Date("expiry", "Expiry"),
            C.Dec("quantity", "Quantity kept"),
            C.Money("taxable", "Sales excl. GST"),
            C.Money("cost", "Cost"),
            C.Money("margin", "Gross margin"),
            C.Pct("marginPercent", "Margin %"),
        ],
        new ReportChartHint(ReportChartType.Bar, "item", ["taxable", "margin"]),
        DefaultSort: "margin",
        DefaultSortDescending: true);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (itemId, manufacturer) = (ctx.Args.ItemId, ctx.Args.Manufacturer);
        var groups = await ctx.ListAsync(
            (from si in ctx.Db.Set<PharmacySaleItem>().AsNoTracking()
             join s in SalesBooks.Invoices(ctx) on si.PharmacySaleId equals s.Id
             join i in PurchaseBooks.Items(ctx) on si.ItemId equals i.Id
             join b in ctx.Db.Set<StockBatch>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]) on si.BatchId equals b.Id
             where (itemId == null || si.ItemId == itemId) && (manufacturer == null || i.Manufacturer == manufacturer)
             select new
             {
                 si.ItemName,
                 i.Manufacturer,
                 si.BatchNumber,
                 si.ExpiryDate,
                 Kept = si.Quantity - si.ReturnedQuantity,
                 Taxable = si.Quantity == 0 ? 0m : si.TaxableAmount * (si.Quantity - si.ReturnedQuantity) / si.Quantity,
                 Cost = (si.Quantity - si.ReturnedQuantity) * (si.UnitCost ?? b.PurchaseRate),
             })
            .GroupBy(x => new { x.ItemName, x.Manufacturer, x.BatchNumber, x.ExpiryDate })
            .Select(g => new Row(g.Key.ItemName, g.Key.Manufacturer, g.Key.BatchNumber, g.Key.ExpiryDate, g.Sum(x => x.Kept), g.Sum(x => x.Taxable), g.Sum(x => x.Cost))),
            ct);
        var rows = groups
            .OrderByDescending(g => g.Taxable - g.Cost)
            .Select(g => new object?[]
            {
                g.Item, g.Manufacturer, g.Batch, g.Expiry, g.Quantity, Figures.Round2(g.Taxable), Figures.Round2(g.Cost), Figures.Round2(g.Taxable - g.Cost), KpiMath.MarginPercent(g.Taxable, g.Cost),
            })
            .ToList();
        var taxable = groups.Sum(g => g.Taxable);
        var cost = groups.Sum(g => g.Cost);

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, groups.Sum(g => g.Quantity), Figures.Round2(taxable), Figures.Round2(cost), Figures.Round2(taxable - cost), KpiMath.MarginPercent(taxable, cost)],
            Summary =
            [
                new("taxable", "Sales excl. GST", Figures.Round2(taxable), ReportValueType.Money),
                new("margin", "Gross margin", Figures.Round2(taxable - cost), ReportValueType.Money),
                new("marginPercent", "Margin %", KpiMath.MarginPercent(taxable, cost), ReportValueType.Percent),
            ],
        };
    }

    private sealed record Row(string Item, string? Manufacturer, string Batch, DateOnly? Expiry, decimal Quantity, decimal Taxable, decimal Cost);
}

/// <summary>RPT-18: the margin each supplier invoice is expected to give when its goods are sold at MRP.</summary>
internal sealed class PurchaseMarginByInvoiceReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "purchase-margin-by-invoice",
        "Purchase margin by invoice",
        ReportCategory.Margin,
        "For each supplier invoice, what the goods cost against what they sell for at MRP: the margin the purchase gives before any sale discount.",
        "Posted supplier invoices received in the period. Purchase value = taxable value paid (after trade discount, excl. GST). MRP value = (quantity + free quantity) × the printed MRP, with the GST taken out of it. " +
        "Expected margin = MRP value − purchase value; margin % = expected margin ÷ MRP value. Free (scheme) goods raise the margin because they cost nothing.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store(), P.Vendor()],
        [
            C.Text("invoice", "Supplier invoice no."),
            C.Date("receivedOn", "Received on"),
            C.Text("grn", "GRN no."),
            C.Text("vendor", "Supplier"),
            C.Money("purchase", "Purchase value (excl. GST)"),
            C.Money("mrpValue", "MRP value (excl. GST)"),
            C.Money("margin", "Expected margin"),
            C.Pct("marginPercent", "Margin %"),
        ],
        new ReportChartHint(ReportChartType.Bar, "invoice", ["purchase", "mrpValue"]),
        DefaultSort: "receivedOn");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var invoices = await ctx.ListAsync(
            (from l in ctx.Db.Set<GoodsReceiptLine>().AsNoTracking()
             join g in PurchaseBooks.Invoices(ctx) on l.GoodsReceiptNoteId equals g.Id
             join v in PurchaseBooks.Vendors(ctx) on g.VendorId equals v.Id
             select new
             {
                 g.Id,
                 g.VendorInvoiceNumber,
                 g.ReceivedOn,
                 g.Number,
                 Vendor = v.Name,
                 l.TaxableAmount,
                 MrpValue = (l.Quantity + l.FreeQuantity) * l.Mrp / (1m + l.GstRate / 100m),
             })
            .GroupBy(x => new { x.Id, x.VendorInvoiceNumber, x.ReceivedOn, x.Number, x.Vendor })
            .Select(g => new Row(g.Key.VendorInvoiceNumber, g.Key.ReceivedOn, g.Key.Number, g.Key.Vendor, g.Sum(x => x.TaxableAmount), g.Sum(x => x.MrpValue))),
            ct);
        var rows = invoices
            .OrderBy(i => i.ReceivedOn).ThenBy(i => i.Grn, StringComparer.Ordinal)
            .Select(i => new object?[]
            {
                i.Invoice, i.ReceivedOn, i.Grn, i.Vendor, Figures.Round2(i.Purchase), Figures.Round2(i.MrpValue), Figures.Round2(i.MrpValue - i.Purchase), KpiMath.MarginPercent(i.MrpValue, i.Purchase),
            })
            .ToList();
        var purchase = invoices.Sum(i => i.Purchase);
        var mrp = invoices.Sum(i => i.MrpValue);

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, Figures.Round2(purchase), Figures.Round2(mrp), Figures.Round2(mrp - purchase), KpiMath.MarginPercent(mrp, purchase)],
            Summary =
            [
                new("purchase", "Purchase value", Figures.Round2(purchase), ReportValueType.Money),
                new("margin", "Expected margin", Figures.Round2(mrp - purchase), ReportValueType.Money),
                new("marginPercent", "Margin %", KpiMath.MarginPercent(mrp, purchase), ReportValueType.Percent),
            ],
        };
    }

    private sealed record Row(string Invoice, DateOnly ReceivedOn, string Grn, string Vendor, decimal Purchase, decimal MrpValue);
}
