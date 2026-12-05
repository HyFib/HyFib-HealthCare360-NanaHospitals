using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

/// <summary>What the report knows of an item master row (the names and codes reports print).</summary>
internal sealed record ItemCard(Guid Id, string Name, string? Manufacturer, string? Hsn, Guid? CategoryId, string BaseUnit)
{
    public string NameOrUnknown => string.IsNullOrEmpty(Name) ? "Unknown item" : Name;
}

/// <summary>The stock the pharmacy's MIS and stock reports read: batches on hand, the stock ledger and the item master's cards.</summary>
internal static class StockBooks
{
    /// <summary>Batches with stock on hand in the chosen store (and of the chosen item), at this moment.</summary>
    public static IQueryable<StockBatch> OnHand(ReportContext ctx)
    {
        var (storeId, itemId) = (ctx.Args.StoreId, ctx.Args.ItemId);
        return ctx.Db.Set<StockBatch>().NotRemoved().AsNoTracking()
            .Where(b => b.QuantityOnHand > 0 && (storeId == null || b.StoreId == storeId) && (itemId == null || b.ItemId == itemId));
    }

    /// <summary>Every movement of the stock ledger of the chosen store (and item), whenever it happened.</summary>
    public static IQueryable<StockLedgerEntry> Ledger(ReportContext ctx)
    {
        var (storeId, itemId) = (ctx.Args.StoreId, ctx.Args.ItemId);
        return ctx.Db.Set<StockLedgerEntry>().AsNoTracking().Where(e => (storeId == null || e.StoreId == storeId) && (itemId == null || e.ItemId == itemId));
    }

    /// <summary>The movements of the report's period.</summary>
    public static IQueryable<StockLedgerEntry> LedgerInPeriod(ReportContext ctx)
    {
        var (start, end) = (ctx.Args.Start, ctx.Args.End);
        return Ledger(ctx).Where(e => e.OccurredAt >= start && e.OccurredAt < end);
    }

    /// <summary>The item cards of <paramref name="ids"/>; a removed item still has its name.</summary>
    public static async Task<Dictionary<Guid, ItemCard>> CardsAsync(ReportContext ctx, IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.OfType<Guid>().Distinct().ToList();
        var cards = await ctx.LookupAsync(
            PurchaseBooks.Items(ctx).Where(i => list.Contains(i.Id)).Select(i => new ItemCard(i.Id, i.Name, i.Manufacturer, i.HsnCode, i.CategoryId, i.BaseUnit)), ct);
        return cards.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>The plain-language name of a stock movement.</summary>
    public static string MovementLabel(StockMovementType type) => type switch
    {
        StockMovementType.Grn => "Goods received",
        StockMovementType.Issue => "Issued to a department",
        StockMovementType.TransferIn => "Transfer in",
        StockMovementType.TransferOut => "Transfer out",
        StockMovementType.Return => "Returned to stock",
        StockMovementType.Adjustment => "Stock adjustment",
        StockMovementType.Sale => "Sale",
        StockMovementType.Dispense => "Dispensed",
        StockMovementType.Consumption => "Consumed",
        StockMovementType.ExpiryWriteOff => "Expiry write-off",
        StockMovementType.Opening => "Opening stock",
        StockMovementType.PurchaseReturn => "Returned to supplier",
        _ => Labels.Humanize(type.ToString()),
    };

    /// <summary>A store's location as the reports print it: the free text on the store, or a plain "not recorded".</summary>
    public static string LocationOf(string? location) => string.IsNullOrWhiteSpace(location) ? "Location not recorded" : location.Trim();

    /// <summary>A manufacturer's name as the item master has it written, trimmed and case-folded, so "cipla" and "Cipla " are one maker.</summary>
    public static string ManufacturerKey(string? manufacturer) => string.IsNullOrWhiteSpace(manufacturer) ? string.Empty : manufacturer.Trim().ToLowerInvariant();
}

/// <summary>An item's stock in one store against its levels (<see cref="StockLevels"/>).</summary>
internal sealed record StockLevel(Guid StoreId, Item Item, decimal OnHand, decimal Cost, decimal OnOrderUnits, ReorderLevels Levels);

/// <summary>A store's item that is at or below its reorder level or under its minimum.</summary>
internal sealed record DeficitRow(StockLevel Level, decimal Shortfall, decimal ToOrder, decimal ToOrderUnits);

/// <summary>A store's item held above its maximum.</summary>
internal sealed record SurplusRow(StockLevel Level, decimal Excess, decimal ExcessValue);

/// <summary>
/// Items against their stock levels, store by store: the store's own levels where it has set them, else the item master's
/// (<see cref="ReorderCalculator.LevelsFor"/>, as the reorder list uses). An item is looked at in a store that holds, or has
/// held, stock of it, or has levels of its own for it: a store that never carried an item is not short of it.
/// </summary>
internal static class StockLevels
{
    private sealed record Pair(Guid StoreId, Guid ItemId, decimal OnHand, decimal Cost);

    private sealed record Ordered(Guid StoreId, Guid ItemId, decimal Pending);

    public static async Task<List<StockLevel>> LoadAsync(ReportContext ctx, CancellationToken ct)
    {
        var storeId = ctx.Args.StoreId;
        var overrides = await ctx.LookupAsync(ctx.Db.Set<StoreItemLevel>().AsNoTracking().Where(l => storeId == null || l.StoreId == storeId), ct);
        var overridden = overrides.Select(l => l.ItemId).Distinct().ToList();
        var pairs = await ctx.ListAsync(
            (from b in ctx.Db.Set<StockBatch>().NotRemoved().AsNoTracking()
             join i in PurchaseBooks.Items(ctx) on b.ItemId equals i.Id
             where (storeId == null || b.StoreId == storeId) && i.IsActive
                   && (i.ReorderLevel > 0 || i.MinimumStock > 0 || i.MaximumStock > 0 || overridden.Contains(i.Id))
             group b by new { b.StoreId, b.ItemId } into g
             select new Pair(g.Key.StoreId, g.Key.ItemId, g.Sum(b => b.QuantityOnHand), g.Sum(b => b.QuantityOnHand * b.PurchaseRate))),
            ct);

        var map = pairs.ToDictionary(p => (p.StoreId, p.ItemId));
        var byStoreItem = overrides.GroupBy(l => (l.StoreId, l.ItemId)).ToDictionary(g => g.Key, g => g.First());
        foreach (var key in byStoreItem.Keys.Where(k => !map.ContainsKey(k)))
        {
            map[key] = new Pair(key.StoreId, key.ItemId, 0m, 0m);
        }

        var itemIds = map.Keys.Select(k => k.ItemId).Distinct().ToList();
        var items = (await ctx.LookupAsync(PurchaseBooks.Items(ctx).Where(i => itemIds.Contains(i.Id) && i.IsActive), ct)).ToDictionary(i => i.Id);
        var ordered = (await ctx.LookupAsync(
                from line in ctx.Db.Set<PurchaseOrderLine>().AsNoTracking()
                join order in ctx.Db.Set<PurchaseOrder>().AsNoTracking() on line.PurchaseOrderId equals order.Id
                where (order.Status == PurchaseOrderStatus.Approved || order.Status == PurchaseOrderStatus.Sent || order.Status == PurchaseOrderStatus.PartiallyReceived)
                      && (storeId == null || order.StoreId == storeId) && itemIds.Contains(line.ItemId)
                group line by new { order.StoreId, line.ItemId } into g
                select new Ordered(g.Key.StoreId, g.Key.ItemId, g.Sum(l => l.Quantity - l.ReceivedQuantity)),
                ct))
            .ToDictionary(o => (o.StoreId, o.ItemId), o => o.Pending);

        return map.Values
            .Where(p => items.ContainsKey(p.ItemId))
            .Select(p => new StockLevel(
                p.StoreId, items[p.ItemId], p.OnHand, p.Cost, ordered.GetValueOrDefault((p.StoreId, p.ItemId)),
                ReorderCalculator.LevelsFor(items[p.ItemId], byStoreItem.GetValueOrDefault((p.StoreId, p.ItemId)))))
            .ToList();
    }

    /// <summary>
    /// The item is short when its stock is under its minimum, or at or under its reorder level. The shortfall is how far it is under
    /// the higher of the two; what to order is the reorder list's own quantity (<see cref="ReorderCalculator"/>: up to the maximum, never
    /// less than the reorder quantity, less what is already on order).
    /// </summary>
    public static DeficitRow? Deficit(StockLevel level)
    {
        var levels = level.Levels;
        if (!((levels.MinimumStock > 0 && level.OnHand < levels.MinimumStock) || (levels.ReorderLevel > 0 && level.OnHand <= levels.ReorderLevel)))
        {
            return null;
        }

        var target = Math.Max(levels.ReorderLevel, levels.MinimumStock);
        var suggestion = ReorderCalculator.Suggest(level.Item, levels with { ReorderLevel = target }, level.OnHand, level.OnOrderUnits);
        return new DeficitRow(level, Math.Max(target - level.OnHand, 0m), suggestion?.Quantity ?? 0m, suggestion?.PurchaseUnits ?? 0m);
    }

    /// <summary>The item is in surplus when it has a maximum and holds more than it; the excess is valued at the cost of what is held.</summary>
    public static SurplusRow? Surplus(StockLevel level)
    {
        var maximum = level.Levels.MaximumStock;
        if (maximum <= 0 || level.OnHand <= maximum)
        {
            return null;
        }

        var excess = level.OnHand - maximum;
        return new SurplusRow(level, excess, level.OnHand == 0 ? 0m : level.Cost * excess / level.OnHand);
    }
}

/// <summary>Where an item was last bought from: the supplier of the latest posted supplier invoice that carried it.</summary>
internal sealed record LastPurchase(Guid ItemId, Guid VendorId, DateOnly ReceivedOn);

internal static class LastSuppliers
{
    private sealed record Candidate(Guid ItemId, Guid VendorId, DateOnly ReceivedOn, DateTimeOffset? PostedAt, string Number);

    /// <summary>The latest purchase of each item (all time, not the period): the latest day received, and on the same day the latest posted.</summary>
    public static async Task<Dictionary<Guid, LastPurchase>> ForAsync(ReportContext ctx, IReadOnlyCollection<Guid> itemIds, CancellationToken ct)
    {
        var ids = itemIds.ToList();
        var all =
            from l in ctx.Db.Set<GoodsReceiptLine>().AsNoTracking()
            join g in ctx.Db.Set<GoodsReceiptNote>().NotRemoved().AsNoTracking() on l.GoodsReceiptNoteId equals g.Id
            where g.Status == GoodsReceiptStatus.Posted && ids.Contains(l.ItemId)
            select new { l.ItemId, g.VendorId, g.ReceivedOn, g.PostedAt, g.Number };
        var rows = await ctx.LookupAsync(
            all.Where(c => !all.Any(o => o.ItemId == c.ItemId && o.ReceivedOn > c.ReceivedOn)).Select(c => new Candidate(c.ItemId, c.VendorId, c.ReceivedOn, c.PostedAt, c.Number)), ct);
        return rows
            .GroupBy(c => c.ItemId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var last = g.OrderByDescending(c => c.PostedAt).ThenByDescending(c => c.Number, StringComparer.Ordinal).First();
                    return new LastPurchase(last.ItemId, last.VendorId, last.ReceivedOn);
                });
    }
}
