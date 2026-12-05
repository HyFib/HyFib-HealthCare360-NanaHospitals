using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

/// <summary>A sales return with the invoice it was made against (the books of returns the pharmacy reports read).</summary>
internal sealed record ReturnHead
{
    public Guid Id { get; init; }

    public string Number { get; init; } = string.Empty;

    public DateTimeOffset ReturnedAt { get; init; }

    public string InvoiceNumber { get; init; } = string.Empty;

    public Guid StoreId { get; init; }

    public Guid? PatientId { get; init; }

    public string Reason { get; init; } = string.Empty;

    public decimal Refund { get; init; }

    public decimal RoundOff { get; init; }

    public decimal AgainstDue { get; init; }

    public decimal PaidBack { get; init; }

    public PaymentMode Mode { get; init; }

    public string? BuyerGstin { get; init; }
}

/// <summary>The books of sales the pharmacy reports read (RPT-10..): invoices that stand (cancelled ones net to nothing), their lines, and the returns made in the period.</summary>
internal static class SalesBooks
{
    /// <summary>Invoices sold in the period, cancelled ones left out.</summary>
    public static IQueryable<PharmacySale> Invoices(ReportContext ctx)
    {
        var (start, end, storeId) = (ctx.Args.Start, ctx.Args.End, ctx.Args.StoreId);
        return ctx.Db.Set<PharmacySale>().NotRemoved().AsNoTracking()
            .Where(s => s.SoldAt >= start && s.SoldAt < end && s.Status != SaleStatus.Cancelled && (storeId == null || s.StoreId == storeId));
    }

    /// <summary>Returns made in the period (against any invoice of the store).</summary>
    public static IQueryable<ReturnHead> Returns(ReportContext ctx)
    {
        var (start, end, storeId) = (ctx.Args.Start, ctx.Args.End, ctx.Args.StoreId);
        return from r in ctx.Db.Set<PharmacySaleReturn>().NotRemoved().AsNoTracking()
               join s in ctx.Db.Set<PharmacySale>().NotRemoved() on r.SaleId equals s.Id
               where r.ReturnedAt >= start && r.ReturnedAt < end && (storeId == null || s.StoreId == storeId)
               select new ReturnHead
               {
                   Id = r.Id,
                   Number = r.ReturnNumber,
                   ReturnedAt = r.ReturnedAt,
                   InvoiceNumber = s.InvoiceNumber,
                   StoreId = s.StoreId,
                   PatientId = r.PatientId,
                   Reason = r.Reason,
                   Refund = r.RefundAmount,
                   RoundOff = r.RoundOff,
                   AgainstDue = r.AdjustedAgainstDue,
                   PaidBack = r.CashRefund,
                   Mode = r.RefundMode,
                   BuyerGstin = s.BuyerGstin,
               };
    }

    /// <summary>
    /// The lines of the invoices sold in the period (cancelled ones left out) for the chosen item and manufacturer, with the fraction of
    /// each kept after returns. Every product report of the pharmacy adds these up, so they cannot disagree.
    /// </summary>
    public static IQueryable<SaleLine> Lines(ReportContext ctx, bool filterManufacturer = true)
    {
        var (itemId, manufacturer) = (ctx.Args.ItemId, filterManufacturer ? ctx.Args.Manufacturer : null);
        return from si in ctx.Db.Set<PharmacySaleItem>().AsNoTracking()
               join s in Invoices(ctx) on si.PharmacySaleId equals s.Id
               join i in PurchaseBooks.Items(ctx) on si.ItemId equals i.Id
               where (itemId == null || si.ItemId == itemId) && (manufacturer == null || i.Manufacturer == manufacturer)
               select new SaleLine
               {
                   SaleId = s.Id,
                   ItemId = si.ItemId,
                   ItemName = si.ItemName,
                   Manufacturer = i.Manufacturer,
                   BatchId = si.BatchId,
                   BatchNumber = si.BatchNumber,
                   ExpiryDate = si.ExpiryDate,
                   Quantity = si.Quantity,
                   ReturnedQuantity = si.ReturnedQuantity,
                   Kept = si.Quantity == 0 ? 0m : (si.Quantity - si.ReturnedQuantity) / si.Quantity,
                   DiscountAmount = si.DiscountAmount,
                   TaxableAmount = si.TaxableAmount,
                   CgstAmount = si.CgstAmount,
                   SgstAmount = si.SgstAmount,
                   IgstAmount = si.IgstAmount,
                   NetAmount = si.NetAmount,
                   RefundedAmount = si.RefundedAmount,
               };
    }

    /// <summary>
    /// The same lines with what was kept after returns and what it cost: quantity kept, its taxable value and quantity kept times the
    /// unit cost fixed on the line when it was sold (the batch's purchase rate for a line sold before that was kept).
    /// </summary>
    public static IQueryable<CostedLine> CostedLines(ReportContext ctx)
    {
        var (itemId, manufacturer) = (ctx.Args.ItemId, ctx.Args.Manufacturer);
        return from si in ctx.Db.Set<PharmacySaleItem>().AsNoTracking()
               join s in Invoices(ctx) on si.PharmacySaleId equals s.Id
               join i in PurchaseBooks.Items(ctx) on si.ItemId equals i.Id
               join b in ctx.Db.Set<StockBatch>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]) on si.BatchId equals b.Id
               where (itemId == null || si.ItemId == itemId) && (manufacturer == null || i.Manufacturer == manufacturer)
               select new CostedLine
               {
                   ItemId = si.ItemId,
                   ItemName = si.ItemName,
                   Manufacturer = i.Manufacturer,
                   BatchNumber = si.BatchNumber,
                   ExpiryDate = si.ExpiryDate,
                   Kept = si.Quantity - si.ReturnedQuantity,
                   Taxable = si.Quantity == 0 ? 0m : si.TaxableAmount * (si.Quantity - si.ReturnedQuantity) / si.Quantity,
                   Cost = (si.Quantity - si.ReturnedQuantity) * (si.UnitCost ?? b.PurchaseRate),
               };
    }

    /// <summary>The taxable value and GST a return took back, by return: each line at its share of the invoice line it returns.</summary>
    public static IQueryable<ReturnTax> ReturnTax(ReportContext ctx) =>
        (from ri in ctx.Db.Set<PharmacySaleReturnItem>().AsNoTracking()
         join si in ctx.Db.Set<PharmacySaleItem>().AsNoTracking() on ri.SaleItemId equals si.Id
         join r in Returns(ctx) on ri.SaleReturnId equals r.Id
         select new { r.Id, Taxable = si.TaxableAmount * ri.Quantity / si.Quantity, Cgst = si.CgstAmount * ri.Quantity / si.Quantity, Sgst = si.SgstAmount * ri.Quantity / si.Quantity, Igst = si.IgstAmount * ri.Quantity / si.Quantity })
        .GroupBy(x => x.Id)
        .Select(g => new ReturnTax(g.Key, g.Sum(x => x.Taxable), g.Sum(x => x.Cgst), g.Sum(x => x.Sgst), g.Sum(x => x.Igst)));
}

internal sealed record ReturnTax(Guid Id, decimal Taxable, decimal Cgst, decimal Sgst, decimal Igst);

/// <summary>A line of an invoice that stands (<see cref="SalesBooks.Lines"/>); <see cref="Kept"/> is the fraction of it not returned.</summary>
internal sealed class SaleLine
{
    public Guid SaleId { get; init; }

    public Guid ItemId { get; init; }

    public string ItemName { get; init; } = string.Empty;

    public string? Manufacturer { get; init; }

    public Guid BatchId { get; init; }

    public string BatchNumber { get; init; } = string.Empty;

    public DateOnly? ExpiryDate { get; init; }

    public decimal Quantity { get; init; }

    public decimal ReturnedQuantity { get; init; }

    public decimal Kept { get; init; }

    public decimal DiscountAmount { get; init; }

    public decimal TaxableAmount { get; init; }

    public decimal CgstAmount { get; init; }

    public decimal SgstAmount { get; init; }

    public decimal IgstAmount { get; init; }

    public decimal NetAmount { get; init; }

    public decimal RefundedAmount { get; init; }
}

/// <summary>A line of an invoice as kept after returns, with its cost (<see cref="SalesBooks.CostedLines"/>).</summary>
internal sealed class CostedLine
{
    public Guid ItemId { get; init; }

    public string ItemName { get; init; } = string.Empty;

    public string? Manufacturer { get; init; }

    public string BatchNumber { get; init; } = string.Empty;

    public DateOnly? ExpiryDate { get; init; }

    public decimal Kept { get; init; }

    public decimal Taxable { get; init; }

    public decimal Cost { get; init; }
}

/// <summary>RPT-10: the sales register, one row per invoice.</summary>
internal sealed class SalesRegisterReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "sales-register",
        "Sales report",
        ReportCategory.Sales,
        "Every pharmacy invoice in the period with its taxable value, CGST, SGST or IGST, net amount, what was returned against it, what was collected and what is still due.",
        "Pharmacy invoices sold in the period, cancelled invoices left out. Net = taxable value + GST + round-off. Returned = what was given back against the invoice (to date). Collected = payments taken less refunds paid. " +
        "For every invoice, net − returned = collected + due. Patients are not named here; the Sales - sales return patient wise report lists them.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store()],
        [
            C.Text("invoice", "Invoice no."),
            C.Date("date", "Date"),
            C.Text("store", "Store"),
            C.Text("type", "Sale type"),
            C.Text("gstin", "Buyer GSTIN"),
            C.Money("gross", "Gross"),
            C.Money("discount", "Discount"),
            C.Money("taxable", "Taxable value"),
            C.Money("cgst", "CGST"),
            C.Money("sgst", "SGST"),
            C.Money("igst", "IGST"),
            C.Money("roundOff", "Round off"),
            C.Money("net", "Net amount"),
            C.Money("returned", "Returned"),
            C.Money("collected", "Collected"),
            C.Money("due", "Due"),
        ],
        null,
        DefaultSort: "date");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var sales = await ctx.ListAsync(
            SalesBooks.Invoices(ctx).OrderBy(s => s.SoldAt).ThenBy(s => s.InvoiceNumber)
                .Select(s => new SaleRow(
                    s.InvoiceNumber, s.SoldAt, s.StoreId, s.Type, s.BuyerGstin, s.GrossAmount, s.DiscountAmount, s.TaxableAmount, s.CgstAmount, s.SgstAmount, s.IgstAmount, s.RoundOff,
                    s.NetAmount, s.ReturnedAmount, s.PaidAmount - s.RefundedAmount, s.DueAmount)),
            ct);
        var stores = await Names.StoresAsync(ctx, sales.Select(s => (Guid?)s.StoreId), ct);
        var rows = sales
            .Select(s => new object?[]
            {
                s.Invoice, AnalyticsClock.LocalDate(s.SoldAt), Labels.Name(stores, s.StoreId), s.Type == SaleType.Counter ? "Counter sale" : "Prescription", s.Gstin, s.Gross, s.Discount, s.Taxable, s.Cgst,
                s.Sgst, s.Igst, s.RoundOff, s.Net, s.Returned, s.Collected, s.Due,
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, null, sales.Sum(s => s.Gross), sales.Sum(s => s.Discount), sales.Sum(s => s.Taxable), sales.Sum(s => s.Cgst), sales.Sum(s => s.Sgst),
                sales.Sum(s => s.Igst), sales.Sum(s => s.RoundOff), sales.Sum(s => s.Net), sales.Sum(s => s.Returned), sales.Sum(s => s.Collected), sales.Sum(s => s.Due)],
            Summary =
            [
                new("invoices", "Invoices", sales.Count, ReportValueType.Integer),
                new("net", "Net sales", sales.Sum(s => s.Net), ReportValueType.Money),
                new("due", "Still due", sales.Sum(s => s.Due), ReportValueType.Money),
            ],
        };
    }

    private sealed record SaleRow(
        string Invoice, DateTimeOffset SoldAt, Guid StoreId, SaleType Type, string? Gstin, decimal Gross, decimal Discount, decimal Taxable, decimal Cgst, decimal Sgst, decimal Igst,
        decimal RoundOff, decimal Net, decimal Returned, decimal Collected, decimal Due);
}

/// <summary>RPT-11: returns of sales.</summary>
internal sealed class SalesReturnRegisterReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "sales-return-register",
        "Sales return report",
        ReportCategory.Sales,
        "Every sales return in the period: the return, the invoice it was made against, the reason, the GST taken back and how the money went back.",
        "Returns made in the period, each with the invoice it returns. Taxable value and GST are those the returned lines were charged, in proportion to the quantity returned (the credit note); the refund is that plus the rupee round-off. " +
        "Set against due = taken off what the customer still owed; paid back = money returned the way it was paid.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store()],
        [
            C.Text("return", "Return no."),
            C.Date("date", "Date"),
            C.Text("invoice", "Against invoice"),
            C.Text("store", "Store"),
            C.Text("reason", "Reason"),
            C.Money("taxable", "Taxable value"),
            C.Money("cgst", "CGST"),
            C.Money("sgst", "SGST"),
            C.Money("igst", "IGST"),
            C.Money("roundOff", "Round off"),
            C.Money("refund", "Refund value"),
            C.Money("againstDue", "Set against due"),
            C.Money("paidBack", "Paid back"),
            C.Text("mode", "Paid back by"),
        ],
        null,
        DefaultSort: "date");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var returns = await ctx.ListAsync(SalesBooks.Returns(ctx).OrderBy(r => r.ReturnedAt).ThenBy(r => r.Number), ct);
        var tax = (await ctx.ListAsync(SalesBooks.ReturnTax(ctx), ct)).ToDictionary(t => t.Id);
        var stores = await Names.StoresAsync(ctx, returns.Select(r => (Guid?)r.StoreId), ct);
        var rows = returns
            .Select(r =>
            {
                var t = tax.GetValueOrDefault(r.Id) ?? new ReturnTax(r.Id, 0m, 0m, 0m, 0m);
                return new object?[]
                {
                    r.Number, AnalyticsClock.LocalDate(r.ReturnedAt), r.InvoiceNumber, Labels.Name(stores, r.StoreId), r.Reason, Figures.Round2(t.Taxable), Figures.Round2(t.Cgst), Figures.Round2(t.Sgst),
                    Figures.Round2(t.Igst), r.RoundOff, r.Refund, r.AgainstDue, r.PaidBack, r.PaidBack > 0 ? r.Mode.ToString() : null,
                };
            })
            .ToList();
        var totals = tax.Values;

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, null, Figures.Round2(totals.Sum(t => t.Taxable)), Figures.Round2(totals.Sum(t => t.Cgst)), Figures.Round2(totals.Sum(t => t.Sgst)), Figures.Round2(totals.Sum(t => t.Igst)),
                returns.Sum(r => r.RoundOff), returns.Sum(r => r.Refund), returns.Sum(r => r.AgainstDue), returns.Sum(r => r.PaidBack), null],
            Summary =
            [
                new("returns", "Returns", returns.Count, ReportValueType.Integer),
                new("refund", "Value returned", returns.Sum(r => r.Refund), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>RPT-12: money taken at the pharmacy counters.</summary>
internal sealed class SalesCollectionReport : ReportDefinition
{
    private const string ByDay = "day";
    private const string ByCashier = "cashier";

    public override ReportDescriptor Descriptor { get; } = new(
        "sales-collection",
        "Sales collection report",
        ReportCategory.Sales,
        "Money received at the pharmacy counters in the period, by day or by cashier, in cash, card and UPI, with refunds paid out and sales put on credit.",
        "Payments received on pharmacy invoices on the day they were taken (balances collected later count on the day collected), less refunds paid back that day. Credit given = the part of an invoice left to be collected later. " +
        "Net collected = cash + card + UPI − refunds. Sales − returns = net collected + what is still due, as in the Sales report.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store(), P.Choice(ReportKeys.GroupBy, "Show by", [new(ByDay, "Day"), new(ByCashier, "Cashier")], ByDay)],
        [
            C.Date("key", "Date"),
            C.Money("cash", "Cash"),
            C.Money("card", "Card"),
            C.Money("upi", "UPI"),
            C.Money("received", "Received"),
            C.Money("refunded", "Refunded"),
            C.Money("net", "Net collected"),
            C.Money("credit", "Credit given"),
        ],
        new ReportChartHint(ReportChartType.Bar, "key", ["received", "refunded"], TimeSeries: true));

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (start, end, storeId) = (ctx.Args.Start, ctx.Args.End, ctx.Args.StoreId);
        var byCashier = ctx.Args.Text(ReportKeys.GroupBy) == ByCashier;
        var payments =
            from p in ctx.Db.Set<PharmacyPayment>().AsNoTracking()
            join s in ctx.Db.Set<PharmacySale>().NotRemoved() on p.PharmacySaleId equals s.Id
            where p.ReceivedAt >= start && p.ReceivedAt < end && (storeId == null || s.StoreId == storeId)
            select new
            {
                Day = DateOnly.FromDateTime(p.ReceivedAt.AddMinutes(AnalyticsClock.OffsetMinutes).UtcDateTime),
                p.ReceivedByUserId,
                p.Mode,
                p.IsRefund,
                p.Amount,
            };
        List<Collected> groups = byCashier
            ? await ctx.ListAsync(
                payments.GroupBy(p => p.ReceivedByUserId).Select(g => new Collected(
                    g.Key, null,
                    g.Sum(p => !p.IsRefund && p.Mode == PaymentMode.Cash ? p.Amount : 0m),
                    g.Sum(p => !p.IsRefund && p.Mode == PaymentMode.Card ? p.Amount : 0m),
                    g.Sum(p => !p.IsRefund && p.Mode == PaymentMode.Upi ? p.Amount : 0m),
                    g.Sum(p => p.IsRefund ? p.Amount : 0m),
                    g.Sum(p => !p.IsRefund && p.Mode == PaymentMode.Credit ? p.Amount : 0m))),
                ct)
            : await ctx.ListAsync(
                payments.GroupBy(p => p.Day).Select(g => new Collected(
                    null, g.Key,
                    g.Sum(p => !p.IsRefund && p.Mode == PaymentMode.Cash ? p.Amount : 0m),
                    g.Sum(p => !p.IsRefund && p.Mode == PaymentMode.Card ? p.Amount : 0m),
                    g.Sum(p => !p.IsRefund && p.Mode == PaymentMode.Upi ? p.Amount : 0m),
                    g.Sum(p => p.IsRefund ? p.Amount : 0m),
                    g.Sum(p => !p.IsRefund && p.Mode == PaymentMode.Credit ? p.Amount : 0m))),
                ct);

        List<object?[]> rows;
        IReadOnlyList<ReportColumn>? columns = null;
        ReportChartHint? chart = null;
        if (byCashier)
        {
            var ids = groups.Select(g => g.UserId).OfType<Guid>().Distinct().ToList();
            var names = (await ctx.LookupAsync(ctx.Db.Set<Platform.Identity.User>().AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new IdName(u.Id, u.DisplayName)), ct))
                .ToDictionary(u => u.Id, u => u.Name);
            rows = groups.OrderBy(g => g.UserId is { } id ? names.GetValueOrDefault(id, "Unknown") : "Not recorded", StringComparer.OrdinalIgnoreCase)
                .Select(g => Row(g.UserId is { } id ? names.GetValueOrDefault(id, "Unknown") : "Not recorded", g)).ToList();
            columns = [C.Text("key", "Cashier"), .. Descriptor.Columns.Skip(1)];
            chart = new ReportChartHint(ReportChartType.Bar, "key", ["received", "refunded"]);
        }
        else
        {
            var byDay = groups.Where(g => g.Day is not null).ToDictionary(g => g.Day!.Value);
            rows = Trend.Buckets(ctx.Args.From, ctx.Args.To, Trend.Day)
                .Select(day => byDay.TryGetValue(day, out var g) ? Row(day, g) : [day, 0m, 0m, 0m, 0m, 0m, 0m, 0m])
                .ToList();
        }

        return new ReportData(rows)
        {
            Columns = columns,
            Chart = chart,
            Totals = ["Total", groups.Sum(g => g.Cash), groups.Sum(g => g.Card), groups.Sum(g => g.Upi), groups.Sum(g => g.Received), groups.Sum(g => g.Refunded), groups.Sum(g => g.Received - g.Refunded),
                groups.Sum(g => g.Credit)],
            Summary =
            [
                new("received", "Received", groups.Sum(g => g.Received), ReportValueType.Money),
                new("refunded", "Refunded", groups.Sum(g => g.Refunded), ReportValueType.Money),
                new("net", "Net collected", groups.Sum(g => g.Received - g.Refunded), ReportValueType.Money),
            ],
        };
    }

    private static object?[] Row(object key, Collected g) => [key, g.Cash, g.Card, g.Upi, g.Received, g.Refunded, g.Received - g.Refunded, g.Credit];

    private sealed record Collected(Guid? UserId, DateOnly? Day, decimal Cash, decimal Card, decimal Upi, decimal Refunded, decimal Credit)
    {
        public decimal Received => Cash + Card + Upi;
    }
}

/// <summary>RPT-13: sales by product, down to the batch.</summary>
internal sealed class SalesByProductReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "sales-by-product",
        "Sales report product wise detailed",
        ReportCategory.Sales,
        "What was sold in the period, product by product and batch by batch: quantity sold and returned, discount, taxable value, GST and net value.",
        "Lines of the invoices sold in the period (cancelled invoices left out), added up by item and batch. Returned quantity is what was given back against those lines; taxable value, GST, discount and value are for the quantity kept, so the total is the Sales report net of returns (before the invoice round-off).",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store(), P.Item(), P.Manufacturer()],
        [
            C.Text("item", "Item"),
            C.Text("manufacturer", "Manufacturer"),
            C.Text("batch", "Batch"),
            C.Date("expiry", "Expiry"),
            C.Dec("sold", "Quantity sold"),
            C.Dec("returned", "Returned"),
            C.Dec("net", "Net quantity"),
            C.Money("discount", "Discount"),
            C.Money("taxable", "Taxable value"),
            C.Money("cgst", "CGST"),
            C.Money("sgst", "SGST"),
            C.Money("igst", "IGST"),
            C.Money("value", "Net value"),
        ],
        new ReportChartHint(ReportChartType.Bar, "item", ["value"]),
        DefaultSort: "value",
        DefaultSortDescending: true);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var groups = await ctx.ListAsync(
            SalesBooks.Lines(ctx)
            .GroupBy(x => new { x.ItemName, x.Manufacturer, x.BatchNumber, x.ExpiryDate })
            .Select(g => new ProductRow(
                g.Key.ItemName, g.Key.Manufacturer, g.Key.BatchNumber, g.Key.ExpiryDate, g.Sum(x => x.Quantity), g.Sum(x => x.ReturnedQuantity), g.Sum(x => x.DiscountAmount * x.Kept),
                g.Sum(x => x.TaxableAmount * x.Kept), g.Sum(x => x.CgstAmount * x.Kept), g.Sum(x => x.SgstAmount * x.Kept), g.Sum(x => x.IgstAmount * x.Kept), g.Sum(x => x.NetAmount - x.RefundedAmount))),
            ct);
        var rows = groups
            .OrderByDescending(g => g.Value)
            .Select(g => new object?[]
            {
                g.Item, g.Manufacturer, g.Batch, g.Expiry, g.Sold, g.Returned, g.Sold - g.Returned, Figures.Round2(g.Discount), Figures.Round2(g.Taxable), Figures.Round2(g.Cgst), Figures.Round2(g.Sgst),
                Figures.Round2(g.Igst), g.Value,
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, groups.Sum(g => g.Sold), groups.Sum(g => g.Returned), groups.Sum(g => g.Sold - g.Returned), Figures.Round2(groups.Sum(g => g.Discount)),
                Figures.Round2(groups.Sum(g => g.Taxable)), Figures.Round2(groups.Sum(g => g.Cgst)), Figures.Round2(groups.Sum(g => g.Sgst)), Figures.Round2(groups.Sum(g => g.Igst)), groups.Sum(g => g.Value)],
            Summary =
            [
                new("products", "Product batches", groups.Count, ReportValueType.Integer),
                new("value", "Net value sold", groups.Sum(g => g.Value), ReportValueType.Money),
            ],
        };
    }

    private sealed record ProductRow(
        string Item, string? Manufacturer, string Batch, DateOnly? Expiry, decimal Sold, decimal Returned, decimal Discount, decimal Taxable, decimal Cgst, decimal Sgst, decimal Igst, decimal Value);
}

/// <summary>RPT-14: the sales register by line.</summary>
internal sealed class DetailedSalesReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "detailed-sales",
        "Detailed sales report",
        ReportCategory.Sales,
        "Every line of every pharmacy invoice in the period: item, batch, expiry, quantity, MRP, discount, taxable value, CGST, SGST, IGST and net value.",
        "Lines of the invoices sold in the period, cancelled invoices left out. MRP is per unit, GST inclusive; discount, taxable value and GST are for the quantity sold, so the lines add up to the Sales report's invoice figures. Returned quantity and value are what was given back against the line to date.",
        Audience.Pharmacy,
        [P.Period(), P.Facility(), P.Store(), P.Item(), P.Manufacturer()],
        [
            C.Text("invoice", "Invoice no."),
            C.Date("date", "Date"),
            C.Text("store", "Store"),
            C.Text("item", "Item"),
            C.Text("manufacturer", "Manufacturer"),
            C.Text("hsn", "HSN"),
            C.Text("batch", "Batch"),
            C.Date("expiry", "Expiry"),
            C.Dec("quantity", "Quantity"),
            C.Money("mrp", "MRP"),
            C.Money("discount", "Discount"),
            C.Money("taxable", "Taxable value"),
            C.Money("cgst", "CGST"),
            C.Money("sgst", "SGST"),
            C.Money("igst", "IGST"),
            C.Money("net", "Net value"),
            C.Dec("returned", "Returned quantity"),
            C.Money("refunded", "Returned value"),
        ],
        null,
        DefaultSort: "date");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (itemId, manufacturer) = (ctx.Args.ItemId, ctx.Args.Manufacturer);
        var lines = await ctx.ListAsync(
            from si in ctx.Db.Set<PharmacySaleItem>().AsNoTracking()
            join s in SalesBooks.Invoices(ctx) on si.PharmacySaleId equals s.Id
            join i in PurchaseBooks.Items(ctx) on si.ItemId equals i.Id
            where (itemId == null || si.ItemId == itemId) && (manufacturer == null || i.Manufacturer == manufacturer)
            orderby s.SoldAt, s.InvoiceNumber, si.ItemName
            select new LineRow(
                s.InvoiceNumber, s.SoldAt, s.StoreId, si.ItemName, i.Manufacturer, si.HsnCode, si.BatchNumber, si.ExpiryDate, si.Quantity, si.UnitMrp, si.DiscountAmount, si.TaxableAmount,
                si.CgstAmount, si.SgstAmount, si.IgstAmount, si.NetAmount, si.ReturnedQuantity, si.RefundedAmount),
            ct);
        var stores = await Names.StoresAsync(ctx, lines.Select(l => (Guid?)l.StoreId), ct);
        var rows = lines
            .Select(l => new object?[]
            {
                l.Invoice, AnalyticsClock.LocalDate(l.SoldAt), Labels.Name(stores, l.StoreId), l.Item, l.Manufacturer, l.Hsn, l.Batch, l.Expiry, l.Quantity, l.Mrp, l.Discount, l.Taxable, l.Cgst, l.Sgst,
                l.Igst, l.Net, l.Returned, l.Refunded,
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, null, null, null, null, lines.Sum(l => l.Quantity), null, lines.Sum(l => l.Discount), lines.Sum(l => l.Taxable), lines.Sum(l => l.Cgst), lines.Sum(l => l.Sgst),
                lines.Sum(l => l.Igst), lines.Sum(l => l.Net), lines.Sum(l => l.Returned), lines.Sum(l => l.Refunded)],
            Summary =
            [
                new("lines", "Lines", lines.Count, ReportValueType.Integer),
                new("taxable", "Taxable value", lines.Sum(l => l.Taxable), ReportValueType.Money),
                new("net", "Net value", lines.Sum(l => l.Net), ReportValueType.Money),
            ],
        };
    }

    private sealed record LineRow(
        string Invoice, DateTimeOffset SoldAt, Guid StoreId, string Item, string? Manufacturer, string? Hsn, string Batch, DateOnly? Expiry, decimal Quantity, decimal Mrp, decimal Discount,
        decimal Taxable, decimal Cgst, decimal Sgst, decimal Igst, decimal Net, decimal Returned, decimal Refunded);
}
