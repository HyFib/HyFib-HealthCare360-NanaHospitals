using System.Globalization;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Identity;

namespace HyFib.HealthCare360.Modules.SupplyChain.Features.Stock;

/// <summary>/api/v1/inventory/stock — stock position, batches, stock card (ledger), reservations and batch holds (INV-04).</summary>
internal static class StockEndpoints
{
    /// <summary>The longest period one download of the stock ledger covers, in days.</summary>
    private const int MaxExportDays = 366;

    private static readonly string[] BatchReaders =
    [
        SupplyChainPermissions.StockRead, SupplyChainPermissions.IndentsIssue, SupplyChainPermissions.Transfers,
        SupplyChainPermissions.Counts, SupplyChainPermissions.GrnReceive, SupplyChainPermissions.AdjustmentsApprove,
    ];

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/inventory/stock").WithTags("Inventory");

        group.MapGet("/", Summary).RequirePermission(SupplyChainPermissions.StockRead);
        group.MapGet("/batches", Batches).RequireAnyPermission(BatchReaders);
        group.MapGet("/ledger", Ledger).RequirePermission(SupplyChainPermissions.StockRead);
        group.MapGet("/ledger/totals", LedgerTotal).RequirePermission(SupplyChainPermissions.StockRead);
        group.MapGet("/ledger/export", LedgerExport).RequirePermission(SupplyChainPermissions.StockRead);
        group.MapGet("/reservations", Reservations).RequireAnyPermission(BatchReaders);
        group.MapPost("/batches/{id:guid}/block", Block)
            .RequireAnyPermission(SupplyChainPermissions.ItemsManage, SupplyChainPermissions.AdjustmentsApprove)
            .WithValidation<BlockBatchRequest>();
        group.MapPost("/batches/{id:guid}/unblock", Unblock)
            .RequireAnyPermission(SupplyChainPermissions.ItemsManage, SupplyChainPermissions.AdjustmentsApprove)
            .WithValidation<UnblockBatchRequest>();
    }

    /// <summary>
    /// The store's stock, item by item. Available is usable stock: not reserved, not expired and not in a blocked batch (a
    /// recall, a quality hold). An item is below its reorder level by the reorder report's rule (<see cref="ReorderCalculator"/>):
    /// active, with a level, and its usable stock plus what is still due on the store's open purchase orders at or under it.
    /// Filtered to items below reorder, an item with no stock left at all is listed too, as the reorder report lists it.
    /// </summary>
    private static async Task<IResult> Summary(
        Guid storeId, [AsParameters] PageQuery query, ItemType? type, bool? belowReorder, HospitalDbContext db, TimeProvider time, CancellationToken ct)
    {
        var page = query.ToRequest();
        var today = HospitalClock.Today(time);
        var items = db.Set<Item>().AsNoTracking().Search(page.SearchTerm);
        if (type is not null)
        {
            items = items.Where(i => i.Type == type);
        }

        // The store's batches with stock, and what is still due on its approved, sent or part-received orders (in purchase
        // units), each summed per item as a correlated sub-query EF can translate.
        var batches = db.Set<StockBatch>().AsNoTracking().Where(b => b.StoreId == storeId && b.QuantityOnHand > 0);
        var pending =
            from line in db.Set<PurchaseOrderLine>()
            join order in db.Set<PurchaseOrder>() on line.PurchaseOrderId equals order.Id
            where order.StoreId == storeId
                  && (order.Status == PurchaseOrderStatus.Approved || order.Status == PurchaseOrderStatus.Sent || order.Status == PurchaseOrderStatus.PartiallyReceived)
                  && line.Quantity > line.ReceivedQuantity
            select line;

        // The store's own reorder level for an item overrides the item's (StoreItemLevel).
        var levels = db.Set<StoreItemLevel>().AsNoTracking().Where(l => l.StoreId == storeId);
        var listOutOfStock = belowReorder == true;
        var rows = items
            .Select(i => new
            {
                i.Id,
                i.Code,
                i.Name,
                i.Type,
                i.BaseUnit,
                ReorderLevel = levels.Where(l => l.ItemId == i.Id).Select(l => (decimal?)l.ReorderLevel).FirstOrDefault() ?? i.ReorderLevel,
                i.IsActive,
                HasStock = batches.Any(b => b.ItemId == i.Id),
                OnHand = batches.Where(b => b.ItemId == i.Id).Sum(b => (decimal?)b.QuantityOnHand) ?? 0m,
                Reserved = batches.Where(b => b.ItemId == i.Id).Sum(b => (decimal?)b.QuantityReserved) ?? 0m,
                Expired = batches.Where(b => b.ItemId == i.Id).Sum(b => (decimal?)(b.ExpiryDate < today ? b.QuantityOnHand : 0m)) ?? 0m,
                Blocked = batches.Where(b => b.ItemId == i.Id).Sum(b => (decimal?)(b.IsBlocked && !(b.ExpiryDate < today) ? b.QuantityOnHand : 0m)) ?? 0m,
                Usable = batches.Where(b => b.ItemId == i.Id).Sum(b => (decimal?)(!b.IsBlocked && (b.ExpiryDate == null || b.ExpiryDate >= today) && b.QuantityOnHand > b.QuantityReserved
                    ? b.QuantityOnHand - b.QuantityReserved
                    : 0m)) ?? 0m,
                Value = batches.Where(b => b.ItemId == i.Id).Sum(b => (decimal?)(b.QuantityOnHand * b.PurchaseRate)) ?? 0m,
                NearestExpiry = batches.Where(b => b.ItemId == i.Id).Min(b => b.ExpiryDate),
                OnOrder = (pending.Where(l => l.ItemId == i.Id).Sum(l => (decimal?)(l.Quantity - l.ReceivedQuantity)) ?? 0m) * i.PurchaseUnitFactor,
            });
        rows = rows.Where(r => r.HasStock || (listOutOfStock && r.IsActive && r.ReorderLevel > 0));
        if (belowReorder == true)
        {
            rows = rows.Where(r => r.IsActive && r.ReorderLevel > 0 && r.Usable + r.OnOrder <= r.ReorderLevel);
        }

        var result = await rows.OrderBy(r => r.Name).ToPagedResultAsync(page, ct);
        return TypedResults.Ok(result.Map(r => new StockSummaryRow(r.Id, r.Code, r.Name, r.Type, r.BaseUnit, r.OnHand, r.Reserved, r.Usable, r.Expired,
            r.NearestExpiry, Money.Round(r.Value), r.ReorderLevel, ReorderCalculator.IsDue(r.IsActive, r.ReorderLevel, r.Usable, r.OnOrder), r.Blocked, r.OnOrder)));
    }

    private static async Task<IResult> Batches(Guid storeId, Guid itemId, bool? includeEmpty, StockService stock, CancellationToken ct) =>
        TypedResults.Ok(await stock.GetBatchesAsync(storeId, itemId, includeEmpty == true, ct));

    /// <summary>Stock card: every movement with the running balance. Dates are local (IST) calendar dates.</summary>
    private static async Task<IResult> Ledger(
        [AsParameters] PageQuery query,
        Guid? storeId,
        Guid? itemId,
        DateOnly? from,
        DateOnly? to,
        StockMovementType? movement,
        HospitalDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var entries = Movements(db, Period(from, to, time), storeId, itemId, movement, page.SearchTerm);
        var ordered = page.Desc ? entries.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id) : entries.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id);
        var result = await ordered
            .Select(e => new LedgerRow(
                e.Id, e.OccurredAt, e.MovementType, e.ItemId,
                db.Set<Item>().Where(i => i.Id == e.ItemId).Select(i => i.Name).FirstOrDefault() ?? string.Empty,
                e.BatchId, e.BatchNumber, e.ExpiryDate, e.Quantity > 0 ? e.Quantity : 0m, e.Quantity < 0 ? -e.Quantity : 0m, e.BalanceAfter,
                e.BatchBalanceAfter, e.UnitCost, e.ReferenceModule, e.ReferenceId, e.ReferenceNumber, e.Remarks,
                db.Set<User>().Where(u => u.Id == e.UserId).Select(u => u.DisplayName).FirstOrDefault(),
                e.CounterpartStoreId))
            .ToPagedResultAsync(page, ct);
        return TypedResults.Ok(result);
    }

    /// <summary>What came in and went out over every movement the ledger's filters match, not only the page on screen.</summary>
    private static async Task<IResult> LedgerTotal(
        Guid? storeId, Guid? itemId, DateOnly? from, DateOnly? to, StockMovementType? movement, string? search,
        HospitalDbContext db, TimeProvider time, CancellationToken ct)
    {
        var entries = Movements(db, Period(from, to, time), storeId, itemId, movement, search);
        var items = await entries.Select(e => e.ItemId).Distinct().CountAsync(ct);
        var sums = await entries
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Movements = g.Count(),
                In = g.Sum(e => e.Quantity > 0 ? e.Quantity : 0m),
                Out = g.Sum(e => e.Quantity < 0 ? -e.Quantity : 0m),
                ValueIn = g.Sum(e => e.Quantity > 0 ? e.Quantity * e.UnitCost : 0m),
                ValueOut = g.Sum(e => e.Quantity < 0 ? -e.Quantity * e.UnitCost : 0m),
            })
            .FirstOrDefaultAsync(ct);
        return TypedResults.Ok(sums is null
            ? new LedgerTotals(0, 0, 0m, 0m, 0m, 0m)
            : new LedgerTotals(sums.Movements, items, sums.In, sums.Out, Money.Round(sums.ValueIn), Money.Round(sums.ValueOut)));
    }

    /// <summary>
    /// The ledger as a file for Excel (CSV), oldest first with its totals: every movement the filters match, a year at most.
    /// Names no patient (the document's number does not either); the download is written in the audit trail.
    /// </summary>
    private static async Task<IResult> LedgerExport(
        Guid? storeId, Guid? itemId, DateOnly? from, DateOnly? to, StockMovementType? movement, string? search,
        HospitalDbContext db, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var period = Period(from, to, time);
        if (period.To.DayNumber - period.From.DayNumber > MaxExportDays)
        {
            return Error.Field("from", "Download at most one year at a time.").ToProblem();
        }

        var lines = await Movements(db, period, storeId, itemId, movement, search)
            .OrderBy(e => e.OccurredAt).ThenBy(e => e.Id)
            .Select(e => new StockLedgerFile.Line(
                e.OccurredAt,
                db.Set<Store>().Where(s => s.Id == e.StoreId).Select(s => s.Name).FirstOrDefault(),
                db.Set<Item>().Where(i => i.Id == e.ItemId).Select(i => i.Code).FirstOrDefault(),
                db.Set<Item>().Where(i => i.Id == e.ItemId).Select(i => i.Name).FirstOrDefault(),
                db.Set<Item>().Where(i => i.Id == e.ItemId).Select(i => i.BaseUnit).FirstOrDefault(),
                e.BatchNumber, e.ExpiryDate, e.MovementType,
                db.Set<Store>().Where(s => s.Id == e.CounterpartStoreId).Select(s => s.Name).FirstOrDefault(),
                e.Quantity, e.BalanceAfter, e.UnitCost, e.ReferenceNumber,
                db.Set<User>().Where(u => u.Id == e.UserId).Select(u => u.DisplayName).FirstOrDefault(),
                e.Remarks))
            .ToListAsync(ct);
        await audit.WriteAsync(new AuditEntry(AuditCategories.Data, "stock_ledger.exported",
            string.Create(CultureInfo.InvariantCulture, $"Stock ledger downloaded ({period.From:yyyy-MM-dd} to {period.To:yyyy-MM-dd}, {lines.Count} movements)"))
        {
            Details = new { storeId, itemId, movement, search },
        }, ct);
        return TypedResults.File(
            StockLedgerFile.Build(lines), "text/csv; charset=utf-8",
            string.Create(CultureInfo.InvariantCulture, $"stock-ledger-{period.From:yyyyMMdd}-{period.To:yyyyMMdd}.csv"));
    }

    // The last 30 days when no dates are given.
    private static (DateOnly From, DateOnly To) Period(DateOnly? from, DateOnly? to, TimeProvider time)
    {
        var today = HospitalClock.Today(time);
        return (from ?? today.AddDays(-30), to ?? today);
    }

    /// <summary>The movements of the period the ledger's filters match; the search is a whole document or batch number.</summary>
    private static IQueryable<StockLedgerEntry> Movements(
        HospitalDbContext db, (DateOnly From, DateOnly To) period, Guid? storeId, Guid? itemId, StockMovementType? movement, string? search)
    {
        var (start, end) = HospitalClock.Range(period.From, period.To);
        var entries = db.Set<StockLedgerEntry>().AsNoTracking().Where(e => e.OccurredAt >= start && e.OccurredAt < end);
        if (storeId is not null)
        {
            entries = entries.Where(e => e.StoreId == storeId);
        }

        if (itemId is not null)
        {
            entries = entries.Where(e => e.ItemId == itemId);
        }

        if (movement is not null)
        {
            entries = entries.Where(e => e.MovementType == movement);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var upper = search.Trim().ToUpperInvariant();
            entries = entries.Where(e => e.ReferenceNumber == upper || e.BatchNumber == upper);
        }

        return entries;
    }

    private static async Task<IResult> Reservations(Guid storeId, Guid? itemId, HospitalDbContext db, CancellationToken ct)
    {
        var reservations = db.Set<StockReservation>().AsNoTracking().Where(r => r.StoreId == storeId && r.Status == ReservationStatus.Active);
        if (itemId is not null)
        {
            reservations = reservations.Where(r => r.ItemId == itemId);
        }

        var rows = await (
                from r in reservations
                join i in db.Set<Item>() on r.ItemId equals i.Id
                join b in db.Set<StockBatch>() on r.BatchId equals b.Id
                orderby r.CreatedAt
                select new ReservationRow(r.Id, r.ItemId, i.Name, r.BatchId, b.BatchNumber, r.Quantity,
                    r.Quantity - r.ConsumedQuantity - r.ReleasedQuantity, r.ReferenceModule, r.ReferenceId, r.ReferenceNumber, r.CreatedAt))
            .ToListAsync(ct);
        return TypedResults.Ok(rows);
    }

    /// <summary>
    /// Quality hold / recall: the batch is excluded from every allocation until unblocked (explicitly audited). Placed on a
    /// batch held after a cold-chain excursion, it is a hold of its own beside that one, which it never erases. A recall, and
    /// a hold asked for the whole lot (<see cref="BlockBatchRequest.WholeLot"/>), holds every row of the lot in the store, the
    /// empty ones too: the same lot bought from another supplier is a row of its own, which would otherwise stay issuable.
    /// The lot is the item's batch number, whatever the row's expiry or MRP, as the recall trace finds it; stock of the lot
    /// that comes in later is held with it (<see cref="StockService.ReceiveAsync"/>).
    /// </summary>
    private static async Task<IResult> Block(Guid id, BlockBatchRequest request, HospitalDbContext db, StockService stock, IAuditLogger audit, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var batch = await LockedBatchAsync(id, db, stock, ct);
        if (batch is null)
        {
            return Error.NotFound(nameof(StockBatch), id).ToProblem();
        }

        // The lot's rows share the batch's (store, item) lock, taken above. A recall is for the lot, always.
        var wholeLot = request.WholeLot || request.Recall;
        List<StockBatch> rows = wholeLot
            ? await db.Set<StockBatch>()
                .Where(b => b.StoreId == batch.StoreId && b.ItemId == batch.ItemId && b.BatchNumber == batch.BatchNumber)
                .ToListAsync(ct)
            : [batch];
        foreach (var row in rows)
        {
            var result = row.Block(request.Reason, request.Recall);
            if (result.IsFailure)
            {
                return result.Error!.ToProblem();
            }

            audit.Add(new AuditEntry(AuditCategories.Data, "stock_batch.blocked",
                $"Batch {row.BatchNumber} {(row.IsRecalled ? "recalled" : "blocked")}: {row.BlockReason}")
            {
                EntityType = nameof(StockBatch),
                EntityId = row.Id.ToString(),
                Severity = AuditSeverity.Warning,
                Details = new { recall = row.IsRecalled, wholeLot, rowAskedFor = batch.Id },
            });
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// The batch (of the signed-in user's facility), read under its (store, item) lock in the caller's transaction: stock
    /// movements and a cold-chain quarantine take the same lock to change it, so a hold placed or released here neither
    /// fails their save nor is lost to it.
    /// </summary>
    private static async Task<StockBatch?> LockedBatchAsync(Guid id, HospitalDbContext db, StockService stock, CancellationToken ct)
    {
        var located = await db.Set<StockBatch>().AsNoTracking().Where(b => b.Id == id).Select(b => new { b.StoreId, b.ItemId }).FirstOrDefaultAsync(ct);
        if (located is null)
        {
            return null;
        }

        await stock.LockAsync([(located.StoreId, located.ItemId)], ct);
        return await db.Set<StockBatch>().FirstOrDefaultAsync(b => b.Id == id, ct);
    }

    /// <summary>
    /// A quality hold is released at once. A recalled batch is released only when a second person agrees (202, MAKER-CHECKER
    /// slice 13): it goes back on the shelf to be sold, dispensed and issued to patients. A batch held after a cold-chain
    /// excursion is not released here while any excursion's hold on it waits for its decision (usable, with evidence and a
    /// second person, or discard), whatever its own hold is: its quality hold or recall stays too. A batch decided discard is
    /// never released while it has stock left of what was discarded; once written off (the discard spent), it is, and stock
    /// of the same lot received into it later is not held for the discard. Under the batch's (store, item) lock.
    /// </summary>
    private static async Task<IResult> Unblock(
        Guid id, UnblockBatchRequest request, HospitalDbContext db, StockService stock, IAuditLogger audit, RecallReleaseApprovals recalls, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var batch = await LockedBatchAsync(id, db, stock, ct);
        if (batch is null)
        {
            return Error.NotFound(nameof(StockBatch), id).ToProblem();
        }

        var coldHolds = await db.Set<ColdChainBatchHold>().AsNoTracking().Where(h => h.BatchId == id).ToListAsync(ct);
        if (coldHolds.Exists(h => h.Status == ColdChainHoldStatus.Pending))
        {
            return Error.Rule("stock.cold_chain_hold",
                $"Batch {batch.BatchNumber} is held after a cold-chain excursion. Decide it on the excursion first: usable (with evidence, approved by a second person) or discard.").ToProblem();
        }

        if (ColdChainBatchHold.KeepsBlocked(batch, coldHolds))
        {
            return Error.Rule("stock.cold_chain_discarded",
                $"Batch {batch.BatchNumber} was discarded after a cold-chain excursion. It is written off, never used again.").ToProblem();
        }

        // Every excursion's hold decided, and none keeps it (a discarded batch written off): the cold-chain hold goes with the rest.
        batch.LiftColdChainHold();
        if (batch.IsRecalled)
        {
            // The request is saved in this transaction (IApprovals joins it), with the lock still held.
            var asked = await recalls.AskAsync(batch, request.Reason, ct);
            if (asked.IsFailure)
            {
                return asked.Error!.ToProblem();
            }

            await transaction.CommitAsync(ct);
            return TypedResults.Accepted($"/api/v1/approvals/{asked.Value.Id}", asked.Value);
        }

        batch.Unblock();
        audit.Add(new AuditEntry(AuditCategories.Data, "stock_batch.unblocked", $"Batch {batch.BatchNumber} released for use")
        {
            EntityType = nameof(StockBatch),
            EntityId = batch.Id.ToString(),
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return TypedResults.NoContent();
    }
}
