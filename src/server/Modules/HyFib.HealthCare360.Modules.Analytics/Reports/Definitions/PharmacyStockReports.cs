using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

/// <summary>RPT-48: stock on hand at the end of a chosen day, by store, item and batch.</summary>
internal sealed class ClosingStockReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "closing-stock",
        "Closing stock",
        ReportCategory.Stock,
        "Stock on hand at the end of the chosen day, by store, item and batch, valued at cost and at MRP.",
        "Stock as at the end of the last day of the chosen period (choose a single day with Custom dates). For today it is the batches on hand now. For an earlier day it is the stock ledger replayed up to the end of that day: " +
        "every movement of each batch added up, batches with nothing left left out. Value at cost = quantity × the batch's purchase rate (excl. GST); value at MRP = quantity × its MRP. A past day is valued at the rate and MRP the batch holds now.",
        Audience.Stock,
        [
            new ReportParameter(ReportKeys.Period, "As at (end of the last day)", ReportParameterKind.Period, Required: true, DefaultValue: ReportPeriods.Today,
                Hint: "Stock is shown as it stood at the end of the last day of the period; choose Custom dates and the same day twice for one day."),
            P.Facility(),
            P.Store(),
            P.Item(),
        ],
        [
            C.Text("store", "Store"),
            C.Text("item", "Item"),
            C.Text("batch", "Batch"),
            C.Date("expiry", "Expiry"),
            C.Dec("quantity", "Quantity"),
            C.Money("rate", "Purchase rate"),
            C.Money("mrp", "MRP"),
            C.Money("valueAtCost", "Value at cost"),
            C.Money("valueAtMrp", "Value at MRP"),
        ],
        null,
        DefaultSort: "store");

    private sealed record Row(Guid StoreId, Guid ItemId, string Batch, DateOnly? Expiry, decimal Quantity, decimal Rate, decimal Mrp);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var asAt = ctx.Args.To;
        List<Row> batches;
        if (asAt >= ctx.Today)
        {
            batches = await ctx.ListAsync(StockBooks.OnHand(ctx).Select(b => new Row(b.StoreId, b.ItemId, b.BatchNumber, b.ExpiryDate, b.QuantityOnHand, b.PurchaseRate, b.Mrp)), ct);
        }
        else
        {
            var end = AnalyticsClock.StartOfDay(asAt.AddDays(1));
            var balances =
                from e in StockBooks.Ledger(ctx)
                where e.OccurredAt < end
                group e by new { e.StoreId, e.ItemId, e.BatchId } into g
                select new { g.Key.StoreId, g.Key.ItemId, g.Key.BatchId, Quantity = g.Sum(e => e.Quantity) };
            batches = await ctx.ListAsync(
                from r in balances
                join b in ctx.Db.Set<StockBatch>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AsNoTracking() on r.BatchId equals b.Id
                where r.Quantity > 0
                select new Row(r.StoreId, r.ItemId, b.BatchNumber, b.ExpiryDate, r.Quantity, b.PurchaseRate, b.Mrp),
                ct);
        }

        var stores = await Names.StoresAsync(ctx, batches.Select(b => (Guid?)b.StoreId), ct);
        var items = await Names.ItemsAsync(ctx, batches.Select(b => (Guid?)b.ItemId), ct);
        var lines = batches
            .Select(b => (Row: b, Store: Labels.Name(stores, b.StoreId), Item: Labels.Name(items, b.ItemId, "Unknown item")))
            .OrderBy(x => x.Store, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Item, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Row.Batch, StringComparer.Ordinal)
            .ToList();
        var cost = lines.Sum(x => x.Row.Quantity * x.Row.Rate);
        var mrp = lines.Sum(x => x.Row.Quantity * x.Row.Mrp);

        return new ReportData(lines.Select(x => new object?[]
        {
            x.Store, x.Item, x.Row.Batch, x.Row.Expiry, x.Row.Quantity, x.Row.Rate, x.Row.Mrp, Figures.Round2(x.Row.Quantity * x.Row.Rate), Figures.Round2(x.Row.Quantity * x.Row.Mrp),
        }).ToList())
        {
            Totals = ["Total", null, null, null, lines.Sum(x => x.Row.Quantity), null, null, Figures.Round2(cost), Figures.Round2(mrp)],
            Notes = [$"Stock as at the end of {AnalyticsClock.FormatDate(asAt)}."],
            Summary =
            [
                new("batches", "Batches", lines.Count, ReportValueType.Integer),
                new("items", "Items", batches.Select(b => b.ItemId).Distinct().Count(), ReportValueType.Integer),
                new("valueAtCost", "Value at cost", Figures.Round2(cost), ReportValueType.Money),
                new("valueAtMrp", "Value at MRP", Figures.Round2(mrp), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>RPT-49: the manual changes to stock, from the stock ledger and the adjustments behind it.</summary>
internal sealed class StockUpdateHistoryReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "stock-update-history",
        "Stock update history",
        ReportCategory.Stock,
        "Every manual change to stock in the period: adjustments and their reasons, stock count variances, expiry write-offs and opening stock, with who raised and who posted them.",
        "From the stock ledger: the movements of the period that are not a purchase, a sale, an issue or a transfer: approved stock adjustments (damage, breakage, loss, theft, count variance, data correction), expiry write-offs and opening stock. " +
        "Change = signed quantity; value = change × the unit cost on the movement. Raised by is the member of staff who asked for the adjustment, posted by the one who approved it. " +
        "Changes to a batch's purchase rate or MRP are not kept as a history by HC360, so they are not listed.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store(), P.Item()],
        [
            C.DateTime("when", "When"),
            C.Text("store", "Store"),
            C.Text("item", "Item"),
            C.Text("batch", "Batch"),
            C.Text("kind", "Change"),
            C.Text("reason", "Reason"),
            C.Dec("quantity", "Quantity change"),
            C.Money("value", "Value at cost"),
            C.Text("document", "Document"),
            C.Text("raisedBy", "Raised by"),
            C.Text("postedBy", "Posted by"),
            C.Note("remarks", "Remarks"),
        ],
        null,
        DefaultSort: "when");

    private sealed record Row(
        DateTimeOffset At, Guid StoreId, Guid ItemId, string Batch, StockMovementType Type, decimal Quantity, decimal UnitCost, string? Document, string? Remarks, Guid? PostedBy, AdjustmentReason? Reason,
        Guid? RaisedBy, Guid? CountId);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var changes = await ctx.ListAsync(
            from e in StockBooks.LedgerInPeriod(ctx)
            where e.MovementType == StockMovementType.Adjustment || e.MovementType == StockMovementType.ExpiryWriteOff || e.MovementType == StockMovementType.Opening
            join a in ctx.Db.Set<StockAdjustment>().NotRemoved().AsNoTracking() on e.ReferenceId equals (Guid?)a.Id into adjustments
            from a in adjustments.DefaultIfEmpty()
            orderby e.OccurredAt, e.Id
            select new Row(
                e.OccurredAt, e.StoreId, e.ItemId, e.BatchNumber, e.MovementType, e.Quantity, e.UnitCost, e.ReferenceNumber, e.Remarks, e.UserId,
                a == null ? (AdjustmentReason?)null : a.Reason, a == null ? null : a.RequestedByUserId, a == null ? null : a.PhysicalCountId),
            ct);
        var stores = await Names.StoresAsync(ctx, changes.Select(c => (Guid?)c.StoreId), ct);
        var items = await Names.ItemsAsync(ctx, changes.Select(c => (Guid?)c.ItemId), ct);
        var users = await Names.UsersAsync(ctx, changes.SelectMany(c => new[] { c.PostedBy, c.RaisedBy }), ct);
        var rows = changes
            .Select(c => new object?[]
            {
                c.At, Labels.Name(stores, c.StoreId), Labels.Name(items, c.ItemId, "Unknown item"), c.Batch,
                c.Type switch
                {
                    StockMovementType.ExpiryWriteOff => "Expiry write-off",
                    StockMovementType.Opening => "Opening stock",
                    _ => c.CountId is not null ? "Stock count variance" : "Stock adjustment",
                },
                c.Reason is { } reason ? Labels.Humanize(reason.ToString()) : null, c.Quantity, Figures.Round2(c.Quantity * c.UnitCost), c.Document,
                c.RaisedBy is { } raised ? Labels.Name(users, raised) : null, c.PostedBy is { } posted ? Labels.Name(users, posted) : null, c.Remarks,
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, null, null, changes.Sum(c => c.Quantity), Figures.Round2(changes.Sum(c => c.Quantity * c.UnitCost)), null, null, null, null],
            Summary =
            [
                new("changes", "Changes", changes.Count, ReportValueType.Integer),
                new("added", "Value added", Figures.Round2(changes.Where(c => c.Quantity > 0).Sum(c => c.Quantity * c.UnitCost)), ReportValueType.Money),
                new("removed", "Value taken out", Figures.Round2(-changes.Where(c => c.Quantity < 0).Sum(c => c.Quantity * c.UnitCost)), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>RPT-50: what the stock on hand is worth, at cost and at MRP, and the margin locked in it.</summary>
internal sealed class StockValuationReport : ReportDefinition
{
    private const string ByItem = "item";
    private const string ByStore = "store";
    private const string ByCategory = "category";

    public override ReportDescriptor Descriptor { get; } = new(
        "stock-valuation",
        "Stock valuation report",
        ReportCategory.Stock,
        "What the stock on hand is worth now, at purchase rate and at MRP, and the margin locked in it, by item, by store or by item category.",
        "Stock on hand now. Value at cost = quantity × the batch's purchase rate (excl. GST); value at MRP = quantity × MRP (GST included, as printed on the pack). " +
        "Margin locked in = MRP with the GST taken out − cost; margin % = margin ÷ MRP excl. GST.",
        Audience.Stock,
        [P.Facility(), P.Store(), P.Item(), P.Choice(ReportKeys.GroupBy, "Show by", [new(ByItem, "Item"), new(ByStore, "Store"), new(ByCategory, "Item category")], ByItem)],
        [
            C.Text("key", "Item"),
            C.Int("batches", "Batches"),
            C.Dec("quantity", "Quantity"),
            C.Money("valueAtCost", "Value at cost"),
            C.Money("valueAtMrp", "Value at MRP"),
            C.Money("margin", "Margin locked in"),
            C.Pct("marginPercent", "Margin %"),
        ],
        new ReportChartHint(ReportChartType.Bar, "key", ["valueAtCost", "valueAtMrp"]),
        DefaultSort: "valueAtCost",
        DefaultSortDescending: true);

    private sealed record Row(Guid? Key, int Batches, decimal Quantity, decimal Cost, decimal Mrp, decimal MrpExGst);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var view = ctx.Args.Text(ReportKeys.GroupBy) ?? ByItem;
        var groups = await ctx.ListAsync(
            (from b in StockBooks.OnHand(ctx)
             join i in PurchaseBooks.Items(ctx) on b.ItemId equals i.Id
             select new
             {
                 Key = view == ByStore ? (Guid?)b.StoreId : view == ByCategory ? i.CategoryId : (Guid?)b.ItemId,
                 b.QuantityOnHand,
                 Cost = b.QuantityOnHand * b.PurchaseRate,
                 Mrp = b.QuantityOnHand * b.Mrp,
                 MrpExGst = b.QuantityOnHand * b.Mrp / (1m + b.GstRate / 100m),
             })
            .GroupBy(x => x.Key)
            .Select(g => new Row(g.Key, g.Count(), g.Sum(x => x.QuantityOnHand), g.Sum(x => x.Cost), g.Sum(x => x.Mrp), g.Sum(x => x.MrpExGst))),
            ct);
        var names = view switch
        {
            ByStore => await Names.StoresAsync(ctx, groups.Select(g => g.Key), ct),
            ByCategory => await Names.ItemCategoriesAsync(ctx, groups.Select(g => g.Key), ct),
            _ => await Names.ItemsAsync(ctx, groups.Select(g => g.Key), ct),
        };
        var rows = groups
            .Select(g => (Row: g, Name: Labels.Name(names, g.Key, view == ByCategory ? "Uncategorised" : "Unknown")))
            .OrderByDescending(x => x.Row.Cost).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new object?[]
            {
                x.Name, x.Row.Batches, x.Row.Quantity, Figures.Round2(x.Row.Cost), Figures.Round2(x.Row.Mrp), Figures.Round2(x.Row.MrpExGst - x.Row.Cost), KpiMath.Percent(x.Row.MrpExGst - x.Row.Cost, x.Row.MrpExGst),
            })
            .ToList();
        var cost = groups.Sum(g => g.Cost);
        var exGst = groups.Sum(g => g.MrpExGst);

        return new ReportData(rows)
        {
            Columns = view == ByItem ? null : [C.Text("key", view == ByStore ? "Store" : "Item category"), .. Descriptor.Columns.Skip(1)],
            Totals = ["Total", groups.Sum(g => g.Batches), groups.Sum(g => g.Quantity), Figures.Round2(cost), Figures.Round2(groups.Sum(g => g.Mrp)), Figures.Round2(exGst - cost), KpiMath.Percent(exGst - cost, exGst)],
            Summary =
            [
                new("valueAtCost", "Value at cost", Figures.Round2(cost), ReportValueType.Money),
                new("valueAtMrp", "Value at MRP", Figures.Round2(groups.Sum(g => g.Mrp)), ReportValueType.Money),
                new("margin", "Margin locked in", Figures.Round2(exGst - cost), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>The stores' stock by store, for the location-wise and the warehouse-wise reports (one source, so they agree).</summary>
internal static class StoreStock
{
    private sealed record Held(Guid StoreId, int Items, int Batches, decimal Cost, decimal Mrp);

    private sealed record StoreInfo(Guid Id, string Name, StoreType Type, string? Location);

    public sealed record Line(string Store, string Type, string Location, int Items, int Batches, decimal Cost, decimal Mrp);

    /// <summary>Every active store of the facility (and any other that holds stock), with what it holds now.</summary>
    public static async Task<List<Line>> LoadAsync(ReportContext ctx, CancellationToken ct)
    {
        var storeId = ctx.Args.StoreId;
        var held = await ctx.ListAsync(
            StockBooks.OnHand(ctx).GroupBy(b => b.StoreId)
                .Select(g => new Held(g.Key, g.Select(b => b.ItemId).Distinct().Count(), g.Count(), g.Sum(b => b.QuantityOnHand * b.PurchaseRate), g.Sum(b => b.QuantityOnHand * b.Mrp))),
            ct);
        var holding = held.Select(h => h.StoreId).ToList();
        var stores = await ctx.LookupAsync(
            ctx.Db.Set<Store>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AsNoTracking()
                .Where(s => (storeId == null || s.Id == storeId) && ((!s.IsDeleted && s.IsActive) || holding.Contains(s.Id)))
                .Select(s => new StoreInfo(s.Id, s.Name, s.Type, s.Location)),
            ct);
        var byStore = held.ToDictionary(h => h.StoreId);
        return stores
            .Select(s =>
            {
                var h = byStore.GetValueOrDefault(s.Id);
                return new Line(s.Name, Labels.Humanize(s.Type.ToString()), StockBooks.LocationOf(s.Location), h?.Items ?? 0, h?.Batches ?? 0, h?.Cost ?? 0m, h?.Mrp ?? 0m);
            })
            .ToList();
    }
}

/// <summary>
/// RPT-51: stock by where the store is. HC360 keeps a free-text location on each store ("Ground floor, Block A") and nothing finer:
/// there is no rack, shelf or bin on a batch, so the report goes no further than the store.
/// </summary>
internal sealed class LocationWiseStockReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "location-wise-stock",
        "Location wise stock report",
        ReportCategory.Stock,
        "The stock the hospital holds, by the location written on each store (for example Ground floor, Block A): the stores there, their items and batches, and the value at cost and at MRP.",
        "Stock on hand now, by the store's Location, as it was typed on the store. Stores with no location are listed together as Location not recorded. HC360 has no rack, shelf or bin on a batch, so stock is not located more finely than its store. " +
        "Items counts the different items in the store; value at cost = quantity × purchase rate; value at MRP = quantity × MRP.",
        Audience.Stock,
        [P.Facility(), P.Store()],
        [
            C.Text("location", "Location"),
            C.Text("store", "Store"),
            C.Text("type", "Store type"),
            C.Int("items", "Items"),
            C.Int("batches", "Batches"),
            C.Money("valueAtCost", "Value at cost"),
            C.Money("valueAtMrp", "Value at MRP"),
        ],
        new ReportChartHint(ReportChartType.Bar, "store", ["valueAtCost"]),
        DefaultSort: "location");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var lines = (await StoreStock.LoadAsync(ctx, ct)).OrderBy(l => l.Location, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Store, StringComparer.OrdinalIgnoreCase).ToList();

        return new ReportData(lines.Select(l => new object?[] { l.Location, l.Store, l.Type, l.Items, l.Batches, Figures.Round2(l.Cost), Figures.Round2(l.Mrp) }).ToList())
        {
            Totals = ["Total", null, null, lines.Sum(l => l.Items), lines.Sum(l => l.Batches), Figures.Round2(lines.Sum(l => l.Cost)), Figures.Round2(lines.Sum(l => l.Mrp))],
            Summary =
            [
                new("locations", "Locations", lines.Select(l => l.Location).Distinct(StringComparer.OrdinalIgnoreCase).Count(), ReportValueType.Integer),
                new("valueAtCost", "Value at cost", Figures.Round2(lines.Sum(l => l.Cost)), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>RPT-52: stock by store.</summary>
internal sealed class WarehouseWiseStockReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "warehouse-wise-stock",
        "Warehouse wise stock report",
        ReportCategory.Stock,
        "The stock each store holds: its items and batches, the value at cost and at MRP, and its share of the hospital's stock.",
        "Stock on hand now, by store (a warehouse is a store: the central store, a pharmacy, a ward sub-store). Items counts the different items in the store; value at cost = quantity × purchase rate; value at MRP = quantity × MRP. " +
        "Share = the store's value at cost against the value at cost of the stores listed.",
        Audience.Stock,
        [P.Facility(), P.Store()],
        [
            C.Text("store", "Store"),
            C.Text("type", "Store type"),
            C.Text("location", "Location"),
            C.Int("items", "Items"),
            C.Int("batches", "Batches"),
            C.Money("valueAtCost", "Value at cost"),
            C.Money("valueAtMrp", "Value at MRP"),
            C.Pct("share", "Share of stock %"),
        ],
        new ReportChartHint(ReportChartType.Pie, "store", ["valueAtCost"]),
        DefaultSort: "valueAtCost",
        DefaultSortDescending: true);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var lines = (await StoreStock.LoadAsync(ctx, ct)).OrderByDescending(l => l.Cost).ThenBy(l => l.Store, StringComparer.OrdinalIgnoreCase).ToList();
        var total = lines.Sum(l => l.Cost);

        return new ReportData(lines.Select(l => new object?[] { l.Store, l.Type, l.Location, l.Items, l.Batches, Figures.Round2(l.Cost), Figures.Round2(l.Mrp), KpiMath.Percent(l.Cost, total) }).ToList())
        {
            Totals = ["Total", null, null, lines.Sum(l => l.Items), lines.Sum(l => l.Batches), Figures.Round2(total), Figures.Round2(lines.Sum(l => l.Mrp)), null],
            Summary =
            [
                new("stores", "Stores", lines.Count, ReportValueType.Integer),
                new("valueAtCost", "Value at cost", Figures.Round2(total), ReportValueType.Money),
                new("valueAtMrp", "Value at MRP", Figures.Round2(lines.Sum(l => l.Mrp)), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>RPT-53: the stock ledger itself.</summary>
internal sealed class StockTransactionReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "stock-transaction",
        "Stock transaction",
        ReportCategory.Stock,
        "Every stock movement of the period, one row each: what moved, the document, the quantity in or out and the item's running balance in the store.",
        "The stock ledger for the period, oldest first. In and out are quantities in base units (tablets, ml); balance = the item's balance in that store (all batches) after the movement; value = quantity × unit cost, negative when stock went out. " +
        "Filter by store and item to follow one item's stock card. Without an item the quantity totals are left blank, since quantities of different items do not add up.",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store(), P.Item()],
        [
            C.DateTime("when", "When"),
            C.Text("store", "Store"),
            C.Text("item", "Item"),
            C.Text("batch", "Batch"),
            C.Text("movement", "Movement"),
            C.Text("document", "Document"),
            C.Text("otherStore", "Other store"),
            C.Dec("quantityIn", "In"),
            C.Dec("quantityOut", "Out"),
            C.Dec("balance", "Balance"),
            C.Money("unitCost", "Unit cost"),
            C.Money("value", "Value"),
            C.Text("by", "By"),
            C.Note("remarks", "Remarks"),
        ],
        null,
        DefaultSort: "when");

    private sealed record Row(
        DateTimeOffset At, Guid StoreId, Guid ItemId, string Batch, StockMovementType Type, string? Document, Guid? OtherStoreId, decimal Quantity, decimal Balance, decimal UnitCost, Guid? UserId, string? Remarks);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var entries = await ctx.ListAsync(
            StockBooks.LedgerInPeriod(ctx).OrderBy(e => e.OccurredAt).ThenBy(e => e.Id)
                .Select(e => new Row(e.OccurredAt, e.StoreId, e.ItemId, e.BatchNumber, e.MovementType, e.ReferenceNumber, e.CounterpartStoreId, e.Quantity, e.BalanceAfter, e.UnitCost, e.UserId,
                    // The ledger's own remark names the camp and its place, which are for the readers of the camps' reports (Audience.Camps).
                    e.ReferenceModule == PharmacyStockReferences.CampIssue ? "Free of cost to a medical camp"
                    : e.ReferenceModule == PharmacyStockReferences.CampReturn ? "Back unused from a medical camp"
                    : e.Remarks)),
            ct);
        var stores = await Names.StoresAsync(ctx, entries.SelectMany(e => new[] { (Guid?)e.StoreId, e.OtherStoreId }), ct);
        var items = await Names.ItemsAsync(ctx, entries.Select(e => (Guid?)e.ItemId), ct);
        var users = await Names.UsersAsync(ctx, entries.Select(e => e.UserId), ct);
        var rows = entries
            .Select(e => new object?[]
            {
                e.At, Labels.Name(stores, e.StoreId), Labels.Name(items, e.ItemId, "Unknown item"), e.Batch, StockBooks.MovementLabel(e.Type), e.Document, e.OtherStoreId is { } other ? Labels.Name(stores, other) : null,
                e.Quantity > 0 ? e.Quantity : null, e.Quantity < 0 ? -e.Quantity : null, e.Balance, e.UnitCost, Figures.Round2(e.Quantity * e.UnitCost), e.UserId is { } user ? Labels.Name(users, user) : null, e.Remarks,
            })
            .ToList();
        var oneItem = ctx.Args.ItemId is not null;

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, null, null, null, oneItem ? entries.Where(e => e.Quantity > 0).Sum(e => e.Quantity) : null, oneItem ? -entries.Where(e => e.Quantity < 0).Sum(e => e.Quantity) : null, null,
                null, Figures.Round2(entries.Sum(e => e.Quantity * e.UnitCost)), null, null],
            Summary =
            [
                new("movements", "Movements", entries.Count, ReportValueType.Integer),
                new("valueIn", "Value in", Figures.Round2(entries.Where(e => e.Quantity > 0).Sum(e => e.Quantity * e.UnitCost)), ReportValueType.Money),
                new("valueOut", "Value out", Figures.Round2(-entries.Where(e => e.Quantity < 0).Sum(e => e.Quantity * e.UnitCost)), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>RPT-54: each product's stock for the period, from opening to closing, with what it sold for and earned.</summary>
internal sealed class ProductAnalysisReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "product-analysis",
        "Product analysis",
        ReportCategory.Stock,
        "For each product in the period: opening stock, what came in (by kind), what went out (by kind), closing stock, and what it sold for and earned.",
        "From the stock ledger, in base units (tablets, ml). Opening = the balance at the start of the first day; closing = the balance at the end of the last day; opening + everything that came in − everything that went out = closing. " +
        "In: purchases, transfers in, returns to stock, positive adjustments, opening stock loaded. Out: sales, issues and consumption (issued to departments, dispensed, consumed), transfers out, returns to suppliers, negative adjustments, expiry write-offs. " +
        "Sales value = taxable value of what was kept after returns; cost = quantity kept × the cost on the invoice line; margin = sales value − cost (as in the Sales margin report).",
        Audience.Stock,
        [P.Period(), P.Facility(), P.Store(), P.Item()],
        [
            C.Text("item", "Item"),
            C.Text("manufacturer", "Manufacturer"),
            C.Dec("opening", "Opening"),
            C.Dec("purchases", "Purchases"),
            C.Dec("transfersIn", "Transfers in"),
            C.Dec("returns", "Returned to stock"),
            C.Dec("adjustmentsUp", "Adjusted up"),
            C.Dec("openingLoads", "Opening stock loaded"),
            C.Dec("sold", "Sold"),
            C.Dec("used", "Issued and consumed"),
            C.Dec("transfersOut", "Transfers out"),
            C.Dec("returnedToSuppliers", "Returned to suppliers"),
            C.Dec("adjustmentsDown", "Adjusted down"),
            C.Dec("writtenOff", "Expiry written off"),
            C.Dec("closing", "Closing"),
            C.Money("salesValue", "Sales (excl. GST)"),
            C.Money("cost", "Cost of sales"),
            C.Money("margin", "Margin"),
        ],
        null,
        DefaultSort: "item");

    private sealed record Balance(Guid ItemId, decimal Quantity);

    private sealed record Moves(
        Guid ItemId, decimal Purchases, decimal TransfersIn, decimal Returns, decimal AdjustmentsUp, decimal OpeningLoads, decimal Sold, decimal Used, decimal TransfersOut, decimal ReturnedToSuppliers,
        decimal AdjustmentsDown, decimal WrittenOff);

    private sealed record Earned(Guid ItemId, decimal Taxable, decimal Cost);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (start, end) = (ctx.Args.Start, ctx.Args.End);
        var opening = await ctx.ListAsync(StockBooks.Ledger(ctx).Where(e => e.OccurredAt < start).GroupBy(e => e.ItemId).Select(g => new Balance(g.Key, g.Sum(e => e.Quantity))), ct);
        var closing = await ctx.ListAsync(StockBooks.Ledger(ctx).Where(e => e.OccurredAt < end).GroupBy(e => e.ItemId).Select(g => new Balance(g.Key, g.Sum(e => e.Quantity))), ct);
        var moves = await ctx.ListAsync(
            StockBooks.LedgerInPeriod(ctx).GroupBy(e => e.ItemId)
                .Select(g => new Moves(
                    g.Key,
                    g.Sum(e => e.MovementType == StockMovementType.Grn ? e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.TransferIn ? e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.Return ? e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.Adjustment && e.Quantity > 0 ? e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.Opening ? e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.Sale ? -e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.Issue || e.MovementType == StockMovementType.Dispense || e.MovementType == StockMovementType.Consumption ? -e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.TransferOut ? -e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.PurchaseReturn ? -e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.Adjustment && e.Quantity < 0 ? -e.Quantity : 0m),
                    g.Sum(e => e.MovementType == StockMovementType.ExpiryWriteOff ? -e.Quantity : 0m))),
            ct);
        var earned = await ctx.ListAsync(
            SalesBooks.CostedLines(ctx).GroupBy(l => l.ItemId).Select(g => new Earned(g.Key, g.Sum(l => l.Taxable), g.Sum(l => l.Cost))), ct);

        var openingBy = opening.ToDictionary(b => b.ItemId, b => b.Quantity);
        var closingBy = closing.ToDictionary(b => b.ItemId, b => b.Quantity);
        var movesBy = moves.ToDictionary(m => m.ItemId);
        var earnedBy = earned.ToDictionary(e => e.ItemId);
        var none = new Moves(Guid.Empty, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
        var ids = openingBy.Keys.Union(closingBy.Keys).Union(movesBy.Keys).Union(earnedBy.Keys).ToList();
        var cards = await StockBooks.CardsAsync(ctx, ids.Select(i => (Guid?)i), ct);

        var lines = ids
            .Select(id =>
            {
                var m = movesBy.GetValueOrDefault(id) ?? none;
                var e = earnedBy.GetValueOrDefault(id);
                return (Id: id, Card: cards.GetValueOrDefault(id), Opening: openingBy.GetValueOrDefault(id), Moves: m, Closing: closingBy.GetValueOrDefault(id), Taxable: e?.Taxable ?? 0m, Cost: e?.Cost ?? 0m);
            })
            .Where(l => l.Opening != 0 || l.Closing != 0 || l.Moves != none with { ItemId = l.Id } || l.Taxable != 0 || l.Cost != 0)
            .OrderBy(l => l.Card?.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var rows = lines
            .Select(l => new object?[]
            {
                l.Card?.NameOrUnknown ?? "Unknown item", l.Card?.Manufacturer, l.Opening, l.Moves.Purchases, l.Moves.TransfersIn, l.Moves.Returns, l.Moves.AdjustmentsUp, l.Moves.OpeningLoads, l.Moves.Sold,
                l.Moves.Used, l.Moves.TransfersOut, l.Moves.ReturnedToSuppliers, l.Moves.AdjustmentsDown, l.Moves.WrittenOff, l.Closing, Figures.Round2(l.Taxable), Figures.Round2(l.Cost), Figures.Round2(l.Taxable - l.Cost),
            })
            .ToList();
        var taxable = lines.Sum(l => l.Taxable);
        var cost = lines.Sum(l => l.Cost);

        return new ReportData(rows)
        {
            Totals = ["Total", null, lines.Sum(l => l.Opening), lines.Sum(l => l.Moves.Purchases), lines.Sum(l => l.Moves.TransfersIn), lines.Sum(l => l.Moves.Returns), lines.Sum(l => l.Moves.AdjustmentsUp),
                lines.Sum(l => l.Moves.OpeningLoads), lines.Sum(l => l.Moves.Sold), lines.Sum(l => l.Moves.Used), lines.Sum(l => l.Moves.TransfersOut), lines.Sum(l => l.Moves.ReturnedToSuppliers),
                lines.Sum(l => l.Moves.AdjustmentsDown), lines.Sum(l => l.Moves.WrittenOff), lines.Sum(l => l.Closing), Figures.Round2(taxable), Figures.Round2(cost), Figures.Round2(taxable - cost)],
            Summary =
            [
                new("products", "Products", lines.Count, ReportValueType.Integer),
                new("sales", "Sales (excl. GST)", Figures.Round2(taxable), ReportValueType.Money),
                new("margin", "Margin", Figures.Round2(taxable - cost), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>The per-store, per-item rows the surplus, deficit, low and excess reports share (one source, so they agree with each other and with the reorder list).</summary>
internal static class LevelReports
{
    public sealed record Supplied(StockLevel Level, string Store, string Supplier, DateOnly? LastReceived);

    public static async Task<(List<StockLevel> Levels, Dictionary<Guid, string> Stores)> LoadAsync(ReportContext ctx, CancellationToken ct)
    {
        var levels = await StockLevels.LoadAsync(ctx, ct);
        var stores = await Names.StoresAsync(ctx, levels.Select(l => (Guid?)l.StoreId), ct);
        return (levels, stores);
    }

    /// <summary>Each item's last supplier, narrowed to the chosen supplier when one is chosen.</summary>
    public static async Task<List<Supplied>> WithSuppliersAsync(ReportContext ctx, IEnumerable<StockLevel> levels, Dictionary<Guid, string> stores, CancellationToken ct)
    {
        var list = levels.ToList();
        var last = await LastSuppliers.ForAsync(ctx, list.Select(l => l.Item.Id).Distinct().ToList(), ct);
        var vendors = await Names.VendorsAsync(ctx, last.Values.Select(v => (Guid?)v.VendorId), ct);
        var vendorId = ctx.Args.VendorId;
        return list
            .Where(l => vendorId == null || (last.TryGetValue(l.Item.Id, out var p) && p.VendorId == vendorId))
            .Select(l =>
            {
                var purchase = last.GetValueOrDefault(l.Item.Id);
                return new Supplied(l, Labels.Name(stores, l.StoreId), purchase is null ? "No purchase recorded" : Labels.Name(vendors, purchase.VendorId), purchase?.ReceivedOn);
            })
            .ToList();
    }
}

/// <summary>RPT-55: items held above their maximum level.</summary>
internal sealed class InventorySurplusReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "inventory-surplus",
        "Overall medicine inventory surplus",
        ReportCategory.Stock,
        "Items each store holds above the maximum level set for it, with the excess and what it is worth.",
        "Per store and item, now. The levels are the store's own where it has set them, else the item master's. An item is in surplus when it has a maximum level and the stock on hand is above it. Excess = on hand − maximum; value of excess = excess × the average cost of what is held. " +
        "Items with no maximum level are never in surplus.",
        Audience.Stock,
        [P.Facility(), P.Store()],
        [
            C.Text("store", "Store"),
            C.Text("item", "Item"),
            C.Dec("onHand", "On hand"),
            C.Dec("maximum", "Maximum level"),
            C.Dec("excess", "Excess"),
            C.Money("excessValue", "Value of excess"),
            C.Money("valueOnHand", "Value on hand"),
        ],
        new ReportChartHint(ReportChartType.Bar, "item", ["excessValue"]),
        DefaultSort: "excessValue",
        DefaultSortDescending: true);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (levels, stores) = await LevelReports.LoadAsync(ctx, ct);
        var surplus = levels.Select(StockLevels.Surplus).OfType<SurplusRow>().OrderByDescending(s => s.ExcessValue).ThenBy(s => s.Level.Item.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var rows = surplus
            .Select(s => new object?[]
            {
                Labels.Name(stores, s.Level.StoreId), s.Level.Item.Name, s.Level.OnHand, s.Level.Levels.MaximumStock, s.Excess, Figures.Round2(s.ExcessValue), Figures.Round2(s.Level.Cost),
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, null, Figures.Round2(surplus.Sum(s => s.ExcessValue)), Figures.Round2(surplus.Sum(s => s.Level.Cost))],
            Summary =
            [
                new("items", "Items in surplus", surplus.Count, ReportValueType.Integer),
                new("excessValue", "Value of excess", Figures.Round2(surplus.Sum(s => s.ExcessValue)), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>RPT-56: items at or below their reorder level, or under their minimum.</summary>
internal sealed class InventoryDeficitReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "inventory-deficit",
        "Overall medicine inventory deficit",
        ReportCategory.Stock,
        "Items each store is short of: at or below the reorder level, or under the minimum, with the shortfall and what to order.",
        "Per store and item, now. The levels are the store's own where it has set them, else the item master's. An item is short when the stock on hand is under its minimum or at or below its reorder level. " +
        "Shortfall = the higher of the two levels − on hand. To order is the reorder list's own quantity: up to the maximum level, never less than the reorder quantity, less what is already on order (approved, sent or part received purchase orders).",
        Audience.Stock,
        [P.Facility(), P.Store()],
        [
            C.Text("store", "Store"),
            C.Text("item", "Item"),
            C.Dec("onHand", "On hand"),
            C.Dec("minimum", "Minimum level"),
            C.Dec("reorderLevel", "Reorder level"),
            C.Dec("shortfall", "Shortfall"),
            C.Dec("onOrder", "On order"),
            C.Dec("toOrder", "To order"),
            C.Dec("toOrderUnits", "To order (purchase units)"),
        ],
        null,
        DefaultSort: "shortfall",
        DefaultSortDescending: true);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (levels, stores) = await LevelReports.LoadAsync(ctx, ct);
        var deficit = levels.Select(StockLevels.Deficit).OfType<DeficitRow>().OrderByDescending(d => d.Shortfall).ThenBy(d => d.Level.Item.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var rows = deficit
            .Select(d => new object?[]
            {
                Labels.Name(stores, d.Level.StoreId), d.Level.Item.Name, d.Level.OnHand, d.Level.Levels.MinimumStock, d.Level.Levels.ReorderLevel, d.Shortfall, d.Level.OnOrderUnits, d.ToOrder, d.ToOrderUnits,
            })
            .ToList();

        return new ReportData(rows)
        {
            Summary =
            [
                new("items", "Items short", deficit.Count, ReportValueType.Integer),
                new("outOfStock", "Out of stock", deficit.Count(d => d.Level.OnHand <= 0), ReportValueType.Integer),
            ],
        };
    }
}

/// <summary>RPT-57: the stock near its expiry, by the supplier it was bought from.</summary>
internal sealed class ExpiryDistributorWiseReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "expiry-distributor-wise",
        "Expiry report - distributor wise",
        ReportCategory.Stock,
        "Batches that are expired or expire within the chosen days, grouped by the supplier (distributor) they were bought from.",
        "The same batches as Near-expiry and expired stock (stock on hand with an expiry date on or before today + N days, expired ones included), each under the supplier of the goods receipt it came in on. A batch that did not come in on a goods receipt (opening stock, a transfer) is listed under Supplier not recorded. " +
        "Value at cost = quantity × purchase rate; value at MRP = quantity × MRP.",
        Audience.Stock,
        [P.Facility(), P.Store(), P.Vendor(), P.Number(ReportKeys.Days, "Expiring within (days)", 90, 7, 365)],
        [
            C.Text("supplier", "Supplier"),
            C.Text("store", "Store"),
            C.Text("item", "Item"),
            C.Text("batch", "Batch"),
            C.Date("expiry", "Expiry"),
            C.Int("daysLeft", "Days left"),
            C.Dec("quantity", "Quantity"),
            C.Money("valueAtCost", "Value at cost"),
            C.Money("valueAtMrp", "Value at MRP"),
            C.Text("status", "Status"),
        ],
        new ReportChartHint(ReportChartType.Bar, "supplier", ["valueAtCost"]),
        DefaultSort: "supplier");

    private sealed record Row(Guid StoreId, Guid ItemId, Guid? VendorId, string Batch, DateOnly Expiry, decimal Quantity, decimal Cost, decimal Mrp, bool IsBlocked);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var today = ctx.Today;
        var vendorId = ctx.Args.VendorId;
        var batches = await ctx.ListAsync(
            NearExpiryStockReport.ExpiringBatches(ctx).Where(b => vendorId == null || b.VendorId == vendorId)
                .OrderBy(b => b.ExpiryDate)
                .Select(b => new Row(b.StoreId, b.ItemId, b.VendorId, b.BatchNumber, b.ExpiryDate!.Value, b.QuantityOnHand, b.QuantityOnHand * b.PurchaseRate, b.QuantityOnHand * b.Mrp, b.IsBlocked)),
            ct);
        var vendors = await Names.VendorsAsync(ctx, batches.Select(b => b.VendorId), ct);
        var stores = await Names.StoresAsync(ctx, batches.Select(b => (Guid?)b.StoreId), ct);
        var items = await Names.ItemsAsync(ctx, batches.Select(b => (Guid?)b.ItemId), ct);
        var lines = batches
            .Select(b => (Row: b, Supplier: b.VendorId is { } v ? Labels.Name(vendors, v) : "Supplier not recorded"))
            .OrderBy(x => x.Supplier, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Row.Expiry).ThenBy(x => x.Row.Batch, StringComparer.Ordinal)
            .ToList();
        var rows = lines
            .Select(x =>
            {
                var daysLeft = x.Row.Expiry.DayNumber - today.DayNumber;
                return new object?[]
                {
                    x.Supplier, Labels.Name(stores, x.Row.StoreId), Labels.Name(items, x.Row.ItemId, "Unknown item"), x.Row.Batch, x.Row.Expiry, daysLeft, x.Row.Quantity,
                    Figures.Round2(x.Row.Cost), Figures.Round2(x.Row.Mrp), NearExpiryStockReport.StatusOf(daysLeft, x.Row.IsBlocked),
                };
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals = ["Total", null, null, null, null, null, lines.Sum(x => x.Row.Quantity), Figures.Round2(lines.Sum(x => x.Row.Cost)), Figures.Round2(lines.Sum(x => x.Row.Mrp)), null],
            Summary =
            [
                new("suppliers", "Suppliers", lines.Select(x => x.Supplier).Distinct().Count(), ReportValueType.Integer),
                new("batches", "Batches", lines.Count, ReportValueType.Integer),
                new("valueAtCost", "Value at cost", Figures.Round2(lines.Sum(x => x.Row.Cost)), ReportValueType.Money),
                new("expired", "Expired value at cost", Figures.Round2(lines.Where(x => x.Row.Expiry < today).Sum(x => x.Row.Cost)), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>RPT-58: stock that has not moved. The same list as Dead and non-moving stock, found under the hospital's name for it.</summary>
internal sealed class NonMovingMedicinesReport : DeadStockReport
{
    public override ReportDescriptor Descriptor { get; } = new(
        "non-moving-medicines",
        "Non moving medicines",
        ReportCategory.Stock,
        "Medicines in stock that have not been issued, sold, dispensed or consumed in the chosen number of days, by value.",
        "Items with stock on hand in a store and no issue, sale, dispense or consumption from that store in the last N days (the same list as Dead and non-moving stock). Value at cost = quantity × purchase rate. Last issued = the latest such movement ever recorded.",
        Audience.Stock,
        [P.Facility(), P.Store(), P.Number(ReportKeys.Days, "No movement for (days)", 90, 15, 730)],
        [
            C.Text("store", "Store"),
            C.Text("item", "Item"),
            C.Dec("quantity", "Quantity"),
            C.Money("valueAtCost", "Value at cost"),
            C.Date("oldestReceipt", "Oldest batch received"),
            C.Date("lastIssued", "Last issued"),
            C.Int("daysIdle", "Days without movement"),
        ],
        new ReportChartHint(ReportChartType.Bar, "item", ["valueAtCost"]),
        DefaultSort: "valueAtCost",
        DefaultSortDescending: true);
}

/// <summary>RPT-59: the short items, by the supplier each was last bought from.</summary>
internal sealed class LowStockSupplierWiseReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "low-stock-supplier-wise",
        "Low stock - supplier wise",
        ReportCategory.Stock,
        "The items each store is short of, grouped by the supplier each was last bought from, with what to order.",
        "The same short items as Overall medicine inventory deficit (under the minimum, or at or below the reorder level), each under the supplier of its latest posted goods receipt. An item never bought is listed under No purchase recorded. " +
        "To order is the reorder list's own quantity, less what is already on order.",
        Audience.Stock,
        [P.Facility(), P.Store(), P.Vendor()],
        [
            C.Text("supplier", "Supplier"),
            C.Text("store", "Store"),
            C.Text("item", "Item"),
            C.Date("lastReceived", "Last bought"),
            C.Dec("onHand", "On hand"),
            C.Dec("reorderLevel", "Reorder level"),
            C.Dec("shortfall", "Shortfall"),
            C.Dec("toOrder", "To order"),
            C.Dec("toOrderUnits", "To order (purchase units)"),
        ],
        null,
        DefaultSort: "supplier");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (levels, stores) = await LevelReports.LoadAsync(ctx, ct);
        var short1 = levels.Select(StockLevels.Deficit).OfType<DeficitRow>().ToList();
        var supplied = await LevelReports.WithSuppliersAsync(ctx, short1.Select(d => d.Level), stores, ct);
        var byLevel = short1.ToDictionary(d => (d.Level.StoreId, d.Level.Item.Id));
        var lines = supplied
            .Select(s => (S: s, D: byLevel[(s.Level.StoreId, s.Level.Item.Id)]))
            .OrderBy(x => x.S.Supplier, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.S.Store, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.S.Level.Item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ReportData(lines.Select(x => new object?[]
        {
            x.S.Supplier, x.S.Store, x.S.Level.Item.Name, x.S.LastReceived, x.S.Level.OnHand, x.S.Level.Levels.ReorderLevel, x.D.Shortfall, x.D.ToOrder, x.D.ToOrderUnits,
        }).ToList())
        {
            Summary =
            [
                new("suppliers", "Suppliers", lines.Select(x => x.S.Supplier).Distinct().Count(), ReportValueType.Integer),
                new("items", "Items short", lines.Count, ReportValueType.Integer),
            ],
        };
    }
}

/// <summary>RPT-60: the items held above their maximum, by the supplier each was last bought from.</summary>
internal sealed class ExcessStockSupplierWiseReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "excess-stock-supplier-wise",
        "Excess stock - supplier wise",
        ReportCategory.Stock,
        "The items each store holds above its maximum level, grouped by the supplier each was last bought from, with the excess and its value.",
        "The same items as Overall medicine inventory surplus (more on hand than the maximum level), each under the supplier of its latest posted goods receipt. An item never bought is listed under No purchase recorded. " +
        "Excess = on hand − maximum; value of excess = excess × the average cost of what is held.",
        Audience.Stock,
        [P.Facility(), P.Store(), P.Vendor()],
        [
            C.Text("supplier", "Supplier"),
            C.Text("store", "Store"),
            C.Text("item", "Item"),
            C.Date("lastReceived", "Last bought"),
            C.Dec("onHand", "On hand"),
            C.Dec("maximum", "Maximum level"),
            C.Dec("excess", "Excess"),
            C.Money("excessValue", "Value of excess"),
        ],
        new ReportChartHint(ReportChartType.Bar, "supplier", ["excessValue"]),
        DefaultSort: "supplier");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (levels, stores) = await LevelReports.LoadAsync(ctx, ct);
        var over = levels.Select(StockLevels.Surplus).OfType<SurplusRow>().ToList();
        var supplied = await LevelReports.WithSuppliersAsync(ctx, over.Select(o => o.Level), stores, ct);
        var byLevel = over.ToDictionary(o => (o.Level.StoreId, o.Level.Item.Id));
        var lines = supplied
            .Select(s => (S: s, O: byLevel[(s.Level.StoreId, s.Level.Item.Id)]))
            .OrderBy(x => x.S.Supplier, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.S.Store, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.S.Level.Item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ReportData(lines.Select(x => new object?[]
        {
            x.S.Supplier, x.S.Store, x.S.Level.Item.Name, x.S.LastReceived, x.S.Level.OnHand, x.S.Level.Levels.MaximumStock, x.O.Excess, Figures.Round2(x.O.ExcessValue),
        }).ToList())
        {
            Totals = ["Total", null, null, null, null, null, null, Figures.Round2(lines.Sum(x => x.O.ExcessValue))],
            Summary =
            [
                new("suppliers", "Suppliers", lines.Select(x => x.S.Supplier).Distinct().Count(), ReportValueType.Integer),
                new("items", "Items in excess", lines.Count, ReportValueType.Integer),
                new("excessValue", "Value of excess", Figures.Round2(lines.Sum(x => x.O.ExcessValue)), ReportValueType.Money),
            ],
        };
    }
}
