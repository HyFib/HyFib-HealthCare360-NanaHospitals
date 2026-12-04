using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// How a refund is paid out (MB-05): back the way its money came in. Cash, a card reversal, UPI, a wallet and the payment
/// gateway each return at most what came in that way to the money the refund returns, less what earlier refunds of it paid
/// back that way, so cash never leaves the drawer for a card payment and a reversal never goes to an instrument that did not
/// pay. A bank transfer or an account-payee cheque to the patient may return any of it: a card or UPI payment too old to
/// reverse, or an advance too large to repay in cash.
/// <para>
/// The money a refund returns came in to: the bill's payments (an advance adjusted on it came in as that advance did), or,
/// for a bill of an admission and for its in-patient advance, everything paid in for the stay, its advances and its bills';
/// or the patient advance's own payment.
/// </para>
/// </summary>
internal static class RefundPayouts
{
    /// <summary>Whether <paramref name="mode"/> returns only money that came in that way (not a bank transfer or a cheque).</summary>
    public static bool FollowsPayment(PaymentMode mode) => mode is not (PaymentMode.NetBanking or PaymentMode.Cheque);

    /// <summary>
    /// What came in by each mode to the money <paramref name="refund"/> returns, net of what receipt reversals took back as
    /// never received, less what other refunds of the same money paid back that way; and whether that money is a stay's.
    /// </summary>
    public static async Task<RefundWays> LeftByModeAsync(HospitalDbContext db, Refund refund, CancellationToken ct)
    {
        var stayOf = false;
        var receipts = db.Set<Receipt>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]);
        var refunds = db.Set<Refund>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(r => r.Id != refund.Id && r.Status == RefundStatus.Paid && r.PayoutReversedAt == null && r.Mode != null && r.Mode != PaymentMode.Advance);
        IQueryable<Receipt> paidIn;
        IQueryable<Refund> paidOut;
        if (refund.Purpose == RefundPurpose.Advance)
        {
            var advanceReceipt = await db.Set<PatientAdvance>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(a => a.Id == refund.AdvanceId)
                .Select(a => (Guid?)a.ReceiptId)
                .FirstOrDefaultAsync(ct);
            paidIn = receipts.Where(r => r.Id == advanceReceipt);
            paidOut = refunds.Where(r => r.Purpose == RefundPurpose.Advance && r.AdvanceId == refund.AdvanceId);
        }
        else
        {
            if (await StayOfAsync(db, refund, ct) is { } accountId)
            {
                stayOf = true;
                var bills = db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(b => b.IpAccountId == accountId).Select(b => (Guid?)b.Id);
                paidIn = receipts.Where(r => r.IpAccountId == accountId && (r.Purpose == ReceiptPurpose.Deposit || r.Purpose == ReceiptPurpose.BillPayment));
                paidOut = refunds.Where(r => r.IpAccountId == accountId || bills.Contains(r.BillId));
            }
            else
            {
                paidIn = receipts.Where(r => r.BillId == refund.BillId && r.Purpose == ReceiptPurpose.BillPayment);
                paidOut = refunds.Where(r => r.Purpose == RefundPurpose.Bill && r.BillId == refund.BillId);
            }
        }

        var lines = await paidIn.SelectMany(r => r.Payments, (r, p) => new { p.Id, p.Mode, p.Amount, r.AdvanceId }).ToListAsync(ct);
        var ids = lines.Select(l => l.Id).ToList();
        var reversed = await db.Set<ReceiptReversalLine>().AsNoTracking()
            .Where(l => ids.Contains(l.ReceiptPaymentId))
            .GroupBy(l => l.ReceiptPaymentId)
            .Select(g => new { g.Key, Amount = g.Sum(l => l.Amount) })
            .ToDictionaryAsync(g => g.Key, g => g.Amount, ct);

        // An advance adjusted on the bill came in as the advance did (its receipt has the one payment).
        var advanceIds = lines.Where(l => l.Mode == PaymentMode.Advance && l.AdvanceId != null).Select(l => l.AdvanceId!.Value).Distinct().ToList();
        var advanceModes = advanceIds.Count == 0
            ? []
            : (await (from a in db.Set<PatientAdvance>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                      join p in db.Set<ReceiptPayment>() on a.ReceiptId equals p.ReceiptId
                      where advanceIds.Contains(a.Id)
                      select new { a.Id, p.Mode })
                    .ToListAsync(ct))
                .GroupBy(a => a.Id)
                .ToDictionary(g => g.Key, g => g.First().Mode);

        var left = new Dictionary<PaymentMode, decimal>();
        foreach (var line in lines)
        {
            var mode = line.Mode != PaymentMode.Advance ? line.Mode
                : line.AdvanceId is { } advance && advanceModes.TryGetValue(advance, out var came) ? came
                : (PaymentMode?)null;

            // An IP advance adjusted on a bill is money already counted with the advance; an insurer's settlement is not the patient's.
            if (mode is { } m and not (PaymentMode.Advance or PaymentMode.Insurance))
            {
                left[m] = left.GetValueOrDefault(m) + line.Amount - reversed.GetValueOrDefault(line.Id);
            }
        }

        foreach (var paid in await paidOut.GroupBy(r => r.Mode!.Value).Select(g => new { Mode = g.Key, Amount = g.Sum(r => r.Amount) }).ToListAsync(ct))
        {
            left[paid.Mode] = left.GetValueOrDefault(paid.Mode) - paid.Amount;
        }

        return new RefundWays(left, stayOf);
    }

    /// <summary>
    /// The stay whose money <paramref name="refund"/> returns: its in-patient account for an advance's refund, or the
    /// account of the bill it is for (a stay's bill); null for an out-patient bill or a patient advance.
    /// </summary>
    public static async Task<Guid?> StayOfAsync(HospitalDbContext db, Refund refund, CancellationToken ct) =>
        refund.Purpose switch
        {
            RefundPurpose.Advance => null,
            RefundPurpose.Deposit => refund.IpAccountId,
            _ => refund.IpAccountId
                 ?? await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(b => b.Id == refund.BillId).Select(b => b.IpAccountId).FirstOrDefaultAsync(ct),
        };

    /// <summary>
    /// Holds the payouts of the money <paramref name="refund"/> returns (the stay's, the bill's, or the patient advance's)
    /// until the caller's transaction ends, so two refunds of it are weighed against what came in one after the other.
    /// </summary>
    public static async Task LockAsync(HospitalDbContext db, Refund refund, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Lock a refund's money inside the transaction that pays it out.");
        }

        var scope = refund.Purpose == RefundPurpose.Advance ? $"advance:{refund.AdvanceId:N}"
            : await StayOfAsync(db, refund, ct) is { } stay ? $"stay:{stay:N}"
            : $"bill:{refund.BillId:N}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"billing.refund_money:" + scope}, 0))", ct);
    }

    /// <summary>The ways <paramref name="refund"/> may be paid out, with what is left to pay back each way, as the pay dialog offers them.</summary>
    /// <param name="gatewayReversible">An online payment of this money can be reversed through the gateway for the whole refund.</param>
    public static RefundPayoutWays Ways(Refund refund, RefundWays ways, bool gatewayReversible = true)
    {
        var amount = refund.Amount;
        var cameIn = ways.Left.Where(m => m.Value > 0m && FollowsPayment(m.Key))
            .OrderByDescending(m => m.Value)
            .Select(m => new RefundPayoutWay(m.Key, m.Value, m.Value >= amount && (m.Key != PaymentMode.PaymentGateway || gatewayReversible)))
            .ToList();
        List<RefundPayoutWay> toTheBank = [new(PaymentMode.NetBanking, null, true), new(PaymentMode.Cheque, null, true)];
        var preferred = cameIn.FirstOrDefault(w => w.Covers)?.Mode ?? PaymentMode.NetBanking;
        return new RefundPayoutWays(refund.Id, amount, ways.Stay, [.. cameIn, .. toTheBank], preferred);
    }

    /// <summary>Why <paramref name="refund"/> cannot be paid out by <paramref name="mode"/>, given what came in by each mode; null when it can.</summary>
    /// <param name="stay">The money is a stay's (an admission's advances and bills), so it is named "this admission".</param>
    public static Error? Refusal(Refund refund, PaymentMode mode, IReadOnlyDictionary<PaymentMode, decimal> left, bool stay = false)
    {
        if (!FollowsPayment(mode))
        {
            return null;
        }

        var room = Math.Max(left.GetValueOrDefault(mode), 0m);
        if (refund.Amount <= room)
        {
            return null;
        }

        var what = stay || refund.Purpose == RefundPurpose.Deposit ? "this admission"
            : refund.Purpose == RefundPurpose.Bill ? "this bill"
            : "this advance";
        var cameIn = left.Where(m => m.Value > 0m && FollowsPayment(m.Key)).OrderByDescending(m => m.Value).ToList();
        var covering = cameIn.Where(m => m.Value >= refund.Amount).Select(m => $"{Way(m.Key)} (₹{Money.FormatInr(m.Value)})").ToList();
        var came = room > 0m
            ? $"Only ₹{Money.FormatInr(room)} paid for {what} came {Way(mode)}"
            : $"Nothing paid for {what} came {Way(mode)}";
        var back = covering.Count > 0
            ? $"Pay it back the way it came in: {string.Join(", ", covering)}; or into the patient's bank account, by bank transfer or cheque."
            : cameIn.Count > 0
                ? "A refund is paid out one way, and no single way it came in holds all of it. Reject it and ask for separate refunds of at most "
                  + string.Join(" and ", cameIn.Select(m => $"₹{Money.FormatInr(m.Value)} {Way(m.Key)}"))
                  + ", or pay it into the patient's bank account, by bank transfer or cheque."
                : "Pay it into the patient's bank account, by bank transfer or cheque.";
        return Error.Rule("billing.refund_mode", $"{came}, so the ₹{Money.FormatInr(refund.Amount)} refund cannot go back that way. {back}");
    }

    /// <summary>How money comes in or goes back by <paramref name="mode"/>, in words: "in cash", "by card".</summary>
    private static string Way(PaymentMode mode) => mode switch
    {
        PaymentMode.Cash => "in cash",
        PaymentMode.Card => "by card",
        PaymentMode.Upi => "by UPI",
        PaymentMode.Wallet => "from a wallet",
        PaymentMode.PaymentGateway => "online, through the payment gateway",
        PaymentMode.NetBanking => "by bank transfer",
        PaymentMode.Cheque => "by cheque",
        _ => mode.ToString(),
    };
}

/// <summary>What came in by each mode to the money a refund returns, less what went back that way; and whether it is a stay's.</summary>
public sealed record RefundWays(IReadOnlyDictionary<PaymentMode, decimal> Left, bool Stay);
