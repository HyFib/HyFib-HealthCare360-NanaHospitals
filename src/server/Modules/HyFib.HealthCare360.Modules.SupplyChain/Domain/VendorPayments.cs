namespace HyFib.HealthCare360.Modules.SupplyChain.Domain;

/// <summary>How the hospital paid a supplier.</summary>
public enum VendorPaymentMode
{
    Cash = 0,
    Cheque,
    BankTransfer,
    Upi,
    Other,
}

public enum VendorPaymentStatus
{
    Posted = 0,
    Cancelled,
}

/// <summary>
/// A payment to a supplier (RPT-06): the day it was paid, how, the bank reference and the amount, set against the purchase
/// invoices (posted goods receipts) it settles. What is paid beyond the invoices named is an advance, kept on the
/// supplier's account until it is set against a later invoice. A payment is never edited; a wrong one is cancelled with a
/// reason and entered again, so the supplier ledger always shows what happened.
/// </summary>
public sealed class VendorPayment : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public string Number { get; set; } = string.Empty;
    public Guid VendorId { get; set; }
    public DateOnly PaidOn { get; set; }
    public VendorPaymentMode Mode { get; set; }

    /// <summary>The cheque number, the bank's transfer reference (UTR) or the UPI reference.</summary>
    public string? Reference { get; set; }

    public decimal Amount { get; set; }
    public string? Remarks { get; set; }
    public VendorPaymentStatus Status { get; private set; }
    public Guid? RecordedByUserId { get; set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public string? CancelReason { get; private set; }
    public List<VendorPaymentAllocation> Allocations { get; set; } = [];

    /// <summary>What is paid beyond the invoices it names: an advance on the supplier's account.</summary>
    public decimal Unallocated => Amount - Allocations.Sum(a => a.Amount);

    public Result Cancel(string reason, DateTimeOffset now)
    {
        if (Status != VendorPaymentStatus.Posted)
        {
            return Error.Rule("vendor_payment.cancelled", $"Payment {Number} is already cancelled.");
        }

        Status = VendorPaymentStatus.Cancelled;
        CancelledAt = now;
        CancelReason = reason;
        return Result.Success();
    }

    /// <summary>Checks the amounts of a payment and its allocations before anything is saved.</summary>
    public static Result CheckAllocations(decimal amount, IReadOnlyCollection<decimal> allocations)
    {
        if (amount <= 0)
        {
            return Error.Field("amount", "Enter the amount paid.");
        }

        if (allocations.Any(a => a <= 0))
        {
            return Error.Field("allocations", "Each invoice needs an amount above zero.");
        }

        return allocations.Sum() > amount
            ? Error.Rule("vendor_payment.over_allocated", $"The invoices named take Rs.{Money.FormatInr(allocations.Sum())}, more than the Rs.{Money.FormatInr(amount)} paid.")
            : Result.Success();
    }
}

/// <summary>The part of a payment set against one purchase invoice (a posted goods receipt).</summary>
[AuditedWithParent]
public sealed class VendorPaymentAllocation : Entity
{
    public Guid VendorPaymentId { get; set; }
    public Guid GoodsReceiptId { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>
/// What the hospital owed a supplier when the books were first kept in HC360 (or was owed by it, when negative): the
/// supplier ledger starts from it, counting only what happened on or after <see cref="AsOf"/>. One per supplier per facility.
/// </summary>
public sealed class VendorOpeningBalance : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid VendorId { get; set; }

    /// <summary>The first day the ledger counts movements from.</summary>
    public DateOnly AsOf { get; set; }

    /// <summary>Owed to the supplier (positive) or owed by the supplier, as an advance (negative).</summary>
    public decimal Amount { get; set; }

    public string? Note { get; set; }
}

/// <summary>What a supplier ledger line is.</summary>
public enum SupplierLedgerKind
{
    Opening = 0,
    Purchase,
    PayableIncrease,
    PurchaseReturn,
    PayableReduction,
    Payment,
}

/// <summary>One line of a supplier's account: a debit lowers what is owed, a credit raises it.</summary>
public sealed record SupplierLedgerLine(
    DateOnly Date, SupplierLedgerKind Kind, string Document, string? Reference, decimal Debit, decimal Credit, decimal Balance);

/// <summary>A movement on a supplier's account, before it is put in order.</summary>
public sealed record SupplierMovement(DateOnly Date, SupplierLedgerKind Kind, string Document, string? Reference, decimal Amount);

/// <summary>
/// The supplier ledger: the opening balance, then purchases (credit: more is owed), purchase returns and payments (debit:
/// less is owed) and posted payable adjustments, in date order with a running balance (balance = owed to the supplier).
/// Movements before the opening balance's date are already in it and are left out.
/// </summary>
public static class SupplierLedger
{
    public static IReadOnlyList<SupplierLedgerLine> Build(
        VendorOpeningBalance? opening, IEnumerable<SupplierMovement> movements, DateOnly? from = null)
    {
        var start = opening?.AsOf ?? DateOnly.MinValue;
        var ordered = movements.Where(m => m.Date >= start)
            .OrderBy(m => m.Date).ThenBy(m => (int)m.Kind).ThenBy(m => m.Document, StringComparer.Ordinal)
            .ToList();
        var balance = opening?.Amount ?? 0m;
        var lines = new List<SupplierLedgerLine>();
        if (opening is not null)
        {
            lines.Add(new SupplierLedgerLine(opening.AsOf, SupplierLedgerKind.Opening, "Opening balance", opening.Note, balance < 0 ? -balance : 0m, balance > 0 ? balance : 0m, balance));
        }

        foreach (var m in ordered)
        {
            var credit = IsCredit(m.Kind) ? m.Amount : 0m;
            var debit = IsCredit(m.Kind) ? 0m : m.Amount;
            balance += credit - debit;
            lines.Add(new SupplierLedgerLine(m.Date, m.Kind, m.Document, m.Reference, debit, credit, balance));
        }

        if (from is not { } window)
        {
            return lines;
        }

        // A window starts from the balance carried in: everything before it folds into one line.
        var before = lines.Where(l => l.Date < window).ToList();
        var inside = lines.Where(l => l.Date >= window).ToList();
        if (before.Count == 0)
        {
            return inside;
        }

        var carried = before[^1].Balance;
        return [new SupplierLedgerLine(window, SupplierLedgerKind.Opening, "Balance brought forward", null, carried < 0 ? -carried : 0m, carried > 0 ? carried : 0m, carried), .. inside];
    }

    public static bool IsCredit(SupplierLedgerKind kind) => kind is SupplierLedgerKind.Opening or SupplierLedgerKind.Purchase or SupplierLedgerKind.PayableIncrease;
}
