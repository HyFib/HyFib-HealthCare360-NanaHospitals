using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.VendorAccounts;
using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.SupplyChain.Services;

/// <summary>
/// Payments to suppliers (RPT-06): records what the hospital paid and which purchase invoices it settles, and keeps each
/// invoice's balance. Everything a supplier ledger needs (purchases, returns, adjustments, payments) is then in the books.
/// A supplier's payments are recorded one at a time (an advisory lock on the supplier), so two people paying the same
/// invoice cannot both settle it.
/// </summary>
public sealed class VendorPaymentService(HospitalDbContext db, INumberSeries numbers, ICurrentUser currentUser, TimeProvider time)
{
    public async Task<Result<VendorPaymentDto>> RecordAsync(RecordVendorPaymentRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var vendorName = await db.Set<Vendor>().AsNoTracking().Where(v => v.Id == request.VendorId).Select(v => v.Name).FirstOrDefaultAsync(ct);
        if (vendorName is null)
        {
            return Error.Field("vendorId", "Choose a supplier.");
        }

        var today = HospitalClock.Today(time);
        if (request.PaidOn > today)
        {
            return Error.Field("paidOn", "The payment date cannot be in the future.");
        }

        var allocations = request.Allocations ?? [];
        var checkedAmounts = VendorPayment.CheckAllocations(request.Amount, allocations.Select(a => a.Amount).ToList());
        if (checkedAmounts.IsFailure)
        {
            return checkedAmounts.Error!;
        }

        if (allocations.Select(a => a.GoodsReceiptId).Distinct().Count() != allocations.Count)
        {
            return Error.Field("allocations", "Name each invoice once.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"supplychain.vendor_payment:" + request.VendorId.ToString("N")}, 0))", ct);

        var invoiceIds = allocations.Select(a => a.GoodsReceiptId).ToList();
        var open = await OpenInvoicesAsync(request.VendorId, invoiceIds, ct);
        foreach (var allocation in allocations)
        {
            var invoice = open.FirstOrDefault(i => i.GoodsReceiptId == allocation.GoodsReceiptId);
            if (invoice is null)
            {
                return Error.Field("allocations", $"A chosen invoice is not a posted purchase from {vendorName}.");
            }

            if (allocation.Amount > invoice.Outstanding)
            {
                return Error.Rule("vendor_payment.exceeds_invoice",
                    $"Invoice {invoice.VendorInvoiceNumber} has Rs.{Money.FormatInr(invoice.Outstanding)} left to pay; Rs.{Money.FormatInr(allocation.Amount)} was named.");
            }
        }

        var payment = new VendorPayment
        {
            FacilityId = facilityId,
            VendorId = request.VendorId,
            PaidOn = request.PaidOn,
            Mode = request.Mode,
            Reference = string.IsNullOrWhiteSpace(request.Reference) ? null : request.Reference.Trim(),
            Amount = request.Amount,
            Remarks = string.IsNullOrWhiteSpace(request.Remarks) ? null : request.Remarks.Trim(),
            RecordedByUserId = currentUser.UserId,
        };
        payment.Number = await numbers.NextAsync(SupplyChainNumberSeries.VendorPayment, facilityId, ct);
        foreach (var allocation in allocations)
        {
            payment.Allocations.Add(new VendorPaymentAllocation { VendorPaymentId = payment.Id, GoodsReceiptId = allocation.GoodsReceiptId, Amount = allocation.Amount });
        }

        db.Add(payment);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ToDto(payment, vendorName, open);
    }

    public async Task<Result> CancelAsync(Guid id, string reason, CancellationToken ct)
    {
        var payment = await db.Set<VendorPayment>().Include(p => p.Allocations).FirstOrDefaultAsync(p => p.Id == id, ct);
        if (payment is null)
        {
            return Error.NotFound(nameof(VendorPayment), id);
        }

        var cancelled = payment.Cancel(reason.Trim(), time.GetUtcNow());
        if (cancelled.IsSuccess)
        {
            await db.SaveChangesAsync(ct);
        }

        return cancelled;
    }

    /// <summary>
    /// The supplier's posted purchase invoices (goods receipts) with what is left to pay on each, oldest first. With
    /// <paramref name="only"/>, just those invoices (whether or not anything is left, so a payment can be checked).
    /// </summary>
    public async Task<IReadOnlyList<OpenInvoiceDto>> OpenInvoicesAsync(Guid vendorId, IReadOnlyCollection<Guid>? only, CancellationToken ct)
    {
        var receipts = db.Set<GoodsReceiptNote>().AsNoTracking().Where(g => g.VendorId == vendorId && g.Status == GoodsReceiptStatus.Posted);
        if (only is { Count: > 0 })
        {
            receipts = receipts.Where(g => only.Contains(g.Id));
        }

        var rows = await receipts.OrderBy(g => g.ReceivedOn).ThenBy(g => g.Number)
            .Select(g => new { g.Id, g.Number, g.VendorInvoiceNumber, g.VendorInvoiceDate, g.ReceivedOn, g.NetAmount })
            .Take(2_000).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var paid = await (
                from a in db.Set<VendorPaymentAllocation>().AsNoTracking()
                join p in db.Set<VendorPayment>().AsNoTracking() on a.VendorPaymentId equals p.Id
                where p.Status == VendorPaymentStatus.Posted && ids.Contains(a.GoodsReceiptId)
                group a by a.GoodsReceiptId into g
                select new { Id = g.Key, Paid = g.Sum(x => x.Amount) })
            .ToDictionaryAsync(x => x.Id, x => x.Paid, ct);
        var result = rows
            .Select(r => new OpenInvoiceDto(r.Id, r.Number, r.VendorInvoiceNumber, r.VendorInvoiceDate ?? r.ReceivedOn, r.ReceivedOn, r.NetAmount, paid.GetValueOrDefault(r.Id), r.NetAmount - paid.GetValueOrDefault(r.Id)))
            .ToList();
        return only is { Count: > 0 } ? result : result.Where(r => r.Outstanding > 0).ToList();
    }

    public async Task<Result<OpeningBalanceDto>> SetOpeningBalanceAsync(Guid vendorId, SaveOpeningBalanceRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var vendorName = await db.Set<Vendor>().AsNoTracking().Where(v => v.Id == vendorId).Select(v => v.Name).FirstOrDefaultAsync(ct);
        if (vendorName is null)
        {
            return Error.NotFound(nameof(Vendor), vendorId);
        }

        var balance = await db.Set<VendorOpeningBalance>().FirstOrDefaultAsync(b => b.VendorId == vendorId, ct);
        if (balance is null)
        {
            balance = new VendorOpeningBalance { FacilityId = facilityId, VendorId = vendorId };
            db.Add(balance);
        }

        db.SetExpectedVersion(balance, request.Version);
        balance.AsOf = request.AsOf;
        balance.Amount = request.Amount;
        balance.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        await db.SaveChangesAsync(ct);
        return new OpeningBalanceDto(balance.Id, vendorId, vendorName, balance.AsOf, balance.Amount, balance.Note, balance.Version);
    }

    private static VendorPaymentDto ToDto(VendorPayment p, string vendorName, IReadOnlyList<OpenInvoiceDto> invoices) => new(
        p.Id, p.Number, p.VendorId, vendorName, p.PaidOn, p.Mode, p.Reference, p.Amount, p.Unallocated, p.Remarks, p.Status, p.CancelReason,
        p.Allocations.Select(a => new VendorPaymentAllocationDto(
            a.GoodsReceiptId, invoices.FirstOrDefault(i => i.GoodsReceiptId == a.GoodsReceiptId)?.VendorInvoiceNumber ?? string.Empty, a.Amount)).ToList(),
        p.Version);
}
