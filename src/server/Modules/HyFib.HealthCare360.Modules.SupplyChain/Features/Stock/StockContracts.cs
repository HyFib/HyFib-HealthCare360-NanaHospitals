using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.SupplyChain.Features.Stock;

/// <summary>Item position in one store (PH-04 "stock per pharmacy store").</summary>
public sealed record StockSummaryRow(
    Guid ItemId,
    string ItemCode,
    string ItemName,
    ItemType Type,
    string BaseUnit,
    decimal OnHand,
    decimal Reserved,
    decimal Available,
    decimal ExpiredQuantity,
    DateOnly? NearestExpiry,
    decimal ValueAtCost,
    decimal ReorderLevel,
    bool BelowReorder,
    decimal BlockedQuantity = 0,
    decimal OnOrder = 0);

/// <summary>One stock-card line: movement in/out with the store balance after it.</summary>
public sealed record LedgerRow(
    Guid Id,
    DateTimeOffset OccurredAt,
    StockMovementType MovementType,
    Guid ItemId,
    string ItemName,
    Guid BatchId,
    string BatchNumber,
    DateOnly? ExpiryDate,
    decimal QuantityIn,
    decimal QuantityOut,
    decimal BalanceAfter,
    decimal BatchBalanceAfter,
    decimal UnitCost,
    string ReferenceModule,
    Guid? ReferenceId,
    string? ReferenceNumber,
    string? Remarks,
    string? UserName,
    Guid? CounterpartStoreId);

/// <summary>
/// The totals of a stock ledger over every movement its filters match. Quantities are in base units, so they add up only
/// for one item (<paramref name="Items"/>); the values, at cost, always do.
/// </summary>
public sealed record LedgerTotals(int Movements, int Items, decimal QuantityIn, decimal QuantityOut, decimal ValueIn, decimal ValueOut);

public sealed record ReservationRow(
    Guid Id,
    Guid ItemId,
    string ItemName,
    Guid BatchId,
    string BatchNumber,
    decimal Quantity,
    decimal Outstanding,
    string ReferenceModule,
    Guid ReferenceId,
    string? ReferenceNumber,
    DateTimeOffset CreatedAt);

/// <param name="Recall">A manufacturer's or regulator's recall (not a local quality hold): released only with a second person's approval.</param>
/// <param name="WholeLot">
/// Hold every row of the lot in the store (the item's batch number, whatever the row's supplier, expiry or MRP, the empty
/// rows too): the same lot from two suppliers is two rows, and a quality hold may be for the lot. A recall always is.
/// </param>
public sealed record BlockBatchRequest(string Reason, bool Recall = false, bool WholeLot = false);

public sealed class BlockBatchRequestValidator : AbstractValidator<BlockBatchRequest>
{
    public BlockBatchRequestValidator() =>
        RuleFor(x => x.Reason).NotEmpty().SafeText(300).WithMessage("Give a reason (recall notice, quality hold…).");
}

/// <param name="Reason">Why the batch may be used again (the recall withdrawn, the batch cleared); needed to release a recall.</param>
public sealed record UnblockBatchRequest(string? Reason);

public sealed class UnblockBatchRequestValidator : AbstractValidator<UnblockBatchRequest>
{
    public UnblockBatchRequestValidator() => RuleFor(x => x.Reason).SafeText(300);
}
