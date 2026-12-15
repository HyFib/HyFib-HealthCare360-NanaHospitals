using HyFib.HealthCare360.Modules.Billing.Domain;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// Hands back in cash, at a counter outside billing, what a patient paid for something that came back
/// (<see cref="IReturnRefunds"/>): an IP pharmacy ward return of medicine an interim or final bill charged, and the patient
/// paid, at a self-pay rate no payer or package shared. The returns go on a self-pay bill of returns of their own
/// (<see cref="CashReturnsNote"/>), finalized under the next IP bill number, and a refund of it is paid out in cash at once:
/// asked by the person who asked at the counter, approved by the signed-in user (a second person, as the caller's approval
/// made sure), with no cashier shift (the counter's day takes it, <see cref="ShiftService"/>). Cash goes back only as far as
/// cash came in for the stay (<see cref="RefundPayouts"/>); the rest is the billing desk's, by bank transfer or cheque.
/// </summary>
public sealed class ReturnRefundService(
    HospitalDbContext db,
    BillService bills,
    RefundService refunds,
    IAuditLogger audit,
    ICurrentUser currentUser,
    TimeProvider time) : IReturnRefunds
{
    /// <summary>What a bill of returns handed back in cash at a counter says of itself.</summary>
    internal const string CashReturnsNote = "Returns handed back in cash at the pharmacy counter.";

    public async Task<IReadOnlyDictionary<string, ReturnRefundStanding>> StandingsAsync(
        string sourceModule, IReadOnlyCollection<string> sourceReferences, CancellationToken cancellationToken)
    {
        if (sourceReferences.Count == 0)
        {
            return new Dictionary<string, ReturnRefundStanding>();
        }

        var credits = await CreditsAsync(sourceModule, sourceReferences, tracked: false, cancellationToken);
        var standings = await StandAsync(credits, cancellationToken);
        return credits.ToDictionary(c => c.SourceReference, c => standings[c.Id]);
    }

    public async Task<Result<ReturnRefundReceipt>> RefundInCashAsync(ReturnRefundRequest request, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Hand returns back in cash inside the transaction that approves it.");
        }

        if (currentUser.UserId is not { } approverId)
        {
            return BillingDb.SignInRequired;
        }

        if (approverId == request.RequestedBy)
        {
            return Error.Rule("billing.refund_self_approval", "Someone other than the person who asked approves a refund.");
        }

        var credits = await CreditsAsync(request.SourceModule, request.SourceReferences, tracked: true, cancellationToken);
        if (credits.Count == 0 || credits.Count != request.SourceReferences.Distinct().Count())
        {
            return Error.Rule("billing.return_refund_unknown", "Billing has no return of these medicines to refund.");
        }

        if (credits.Select(c => c.AdmissionId).Distinct().ToList() is not [{ } admissionId])
        {
            return Error.Rule("billing.return_refund_stays", "A refund is for the returns of one stay.");
        }

        var standings = await StandAsync(credits, cancellationToken);
        if (standings.Values.FirstOrDefault(s => s.State != ReturnRefundState.Refundable) is { } held)
        {
            return Error.Rule("billing.return_not_refundable", held.Reason ?? "This return cannot be handed back in cash.");
        }

        var account = await db.Set<IpAccount>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .FirstOrDefaultAsync(a => a.AdmissionId == admissionId, cancellationToken);
        if (account is null)
        {
            return Error.NotFound(nameof(IpAccount), admissionId);
        }

        // The returns go on a self-pay bill of their own: what the patient paid for them, at the sale's rate less its discount,
        // is refundable there, and the stay's other bills, and the payer's share of any, stay as they are.
        var bill = Bill.Draft(
            account.FacilityId, BillType.InPatient, false, account.PatientId, account.VisitId, admissionId, account.Id,
            BillPayerTerms.SelfPay(account.PayerType, account.TariffPlanId));
        bill.Notes = CashReturnsNote;
        db.Add(bill);
        await BillPlaceOfSupply.ApplyAsync(db, bill, cancellationToken);
        await BillFreeTreatment.ApplyAsync(db, bill, cancellationToken);
        await bills.AttachAsync(bill, credits, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        var finalized = await bills.FinalizeAsync(bill.Id, bill.Version, cancellationToken);
        if (finalized.IsFailure)
        {
            return finalized.Error!;
        }

        var amount = bill.RefundableAmount;
        if (amount <= 0m)
        {
            return Error.Rule("billing.return_refund_nothing", "Nothing paid for these returns is left to hand back.");
        }

        // The approver approved an amount; the bill of returns must come to it, or nothing is paid.
        if (request.Amount is { } asked && asked != amount)
        {
            return Error.Rule("approval.stale",
                $"The returns now come to ₹{Money.FormatInr(amount)}, not the ₹{Money.FormatInr(asked)} that was approved, so nothing was paid.");
        }

        var refund = await refunds.StageRequestAsync(
            bill.FacilityId, RefundPurpose.Bill, bill.PatientId, bill.Id, bill.IpAccountId, amount, request.Reason, cancellationToken);
        refund.RequestedBy = request.RequestedBy;
        refund.RequestedByName = request.RequestedByName;
        var now = time.GetUtcNow();
        var approved = refund.Approve(approverId, $"Approved at the {request.Counter.ToLowerInvariant()} counter", now);
        if (approved.IsFailure)
        {
            return approved.Error!;
        }

        // Cash goes back only as far as cash came in for the stay, weighed one payout after another.
        await RefundPayouts.LockAsync(db, refund, cancellationToken);
        var ways = await RefundPayouts.LeftByModeAsync(db, refund, cancellationToken);
        var cashLeft = Math.Max(ways.Left.GetValueOrDefault(PaymentMode.Cash), 0m);
        if (amount > cashLeft)
        {
            return Error.Rule("billing.return_refund_cash",
                cashLeft > 0m
                    ? $"Only ₹{Money.FormatInr(cashLeft)} paid for this admission came in cash, so the ₹{Money.FormatInr(amount)} cannot be handed back from the counter. The billing desk can refund it the way it was paid."
                    : $"Nothing paid for this admission came in cash, so the ₹{Money.FormatInr(amount)} cannot be handed back from the counter. The billing desk can refund it the way it was paid.");
        }

        var paid = refund.MarkPaid(PaymentMode.Cash, null, approverId, null, request.Counter, now);
        if (paid.IsFailure)
        {
            return paid.Error!;
        }

        var applied = bill.ApplyRefund(amount);
        if (applied.IsFailure)
        {
            return applied.Error!;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, "billing.refund.paid",
            $"Paid refund {refund.RefundNumber} of ₹{Money.FormatInr(amount)} in cash at the {request.Counter} counter for returns on bill {bill.BillNumber}")
        {
            PatientId = refund.PatientId,
            EntityType = nameof(Refund),
            EntityId = refund.Id.ToString(),
            Severity = AuditSeverity.Warning,
        });
        await db.SaveChangesAsync(cancellationToken);
        return new ReturnRefundReceipt(refund.Id, refund.RefundNumber, bill.Id, bill.BillNumber!, amount, now);
    }

    private async Task<List<Charge>> CreditsAsync(string sourceModule, IReadOnlyCollection<string> references, bool tracked, CancellationToken ct)
    {
        var refs = references.Distinct().ToList();
        var query = db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(c => c.SourceModule == sourceModule && refs.Contains(c.SourceReference) && c.Quantity < 0m && c.Status != ChargeStatus.Cancelled);
        return await (tracked ? query : query.AsNoTracking()).ToListAsync(ct);
    }

    /// <summary>Where the money for each return stands, by the charge's id (<see cref="ReturnRefundState"/>).</summary>
    private async Task<Dictionary<Guid, ReturnRefundStanding>> StandAsync(IReadOnlyList<Charge> credits, CancellationToken ct)
    {
        var chargedOn = await ReturnCreditService.BillsOfReturnedAsync(db, credits, ct);
        var billIds = credits.Where(c => c.BillId is not null).Select(c => c.BillId!.Value)
            .Concat(chargedOn.Values.Where(b => b is not null).Select(b => b!.Value))
            .Distinct()
            .ToList();
        var held = billIds.Count == 0
            ? []
            : await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().Include(b => b.Lines)
                .Where(b => billIds.Contains(b.Id))
                .ToDictionaryAsync(b => b.Id, ct);
        var cashBills = held.Values.Where(b => b.Notes == CashReturnsNote).Select(b => (Guid?)b.Id).ToList();
        var paidBack = cashBills.Count == 0
            ? []
            : (await db.Set<Refund>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                    .Where(r => cashBills.Contains(r.BillId) && r.Status == RefundStatus.Paid)
                    .ToListAsync(ct))
                .GroupBy(r => r.BillId!.Value)
                .ToDictionary(g => g.Key, g => g.OrderBy(r => r.PaidAt).First());

        static bool Finalized(Bill bill) => bill.Status is BillStatus.Finalized or BillStatus.PartiallyPaid or BillStatus.Paid;

        var standings = new Dictionary<Guid, ReturnRefundStanding>();
        var refundable = new List<Charge>();
        foreach (var credit in credits)
        {
            ReturnRefundStanding Stand(ReturnRefundState state, string? reason, decimal amount = 0m) =>
                new(credit.SourceReference, state, amount, reason, null, null, null);

            Bill? On(Guid? billId) => billId is { } id && held.TryGetValue(id, out var bill) && bill.Status != BillStatus.Cancelled ? bill : null;

            var on = credit.Status == ChargeStatus.Billed || credit.BillId is not null ? On(credit.BillId) : null;
            if (on is not null)
            {
                standings[credit.Id] = on.Notes == CashReturnsNote && Finalized(on) && paidBack.TryGetValue(on.Id, out var refund)
                    ? new ReturnRefundStanding(credit.SourceReference, ReturnRefundState.Refunded, PaidBackFor(on, refund, credit.Id), null, refund.RefundNumber, on.BillNumber, refund.PaidAt)
                    : Stand(ReturnRefundState.AtTheBillingDesk, on.Status == BillStatus.Draft
                        ? "This return is on a bill the billing desk is preparing; it comes off that bill or is refunded there."
                        : "This return is on a bill already; the billing desk refunds any balance there.");
                continue;
            }

            if (credit.ReturnOfChargeId is not { } original || !chargedOn.TryGetValue(original, out var originalBillId))
            {
                standings[credit.Id] = Stand(ReturnRefundState.AtTheBillingDesk, "Billing cannot tell which bill charged this medicine; the billing desk settles it.");
                continue;
            }

            var sale = On(originalBillId);
            if (sale is null || !Finalized(sale))
            {
                standings[credit.Id] = Stand(ReturnRefundState.OffTheBill, "The medicine is not billed yet, so its return comes off the patient's bill.");
            }
            else if (ReturnCredits.CreditedOnTheBill(sale))
            {
                standings[credit.Id] = Stand(ReturnRefundState.ToThePayer, "A payer or a package shared the bill that charged it, so the return is credited on the bill.");
            }
            else if (sale.DueAmount > 0m)
            {
                standings[credit.Id] = Stand(ReturnRefundState.AtTheBillingDesk, $"Bill {sale.BillNumber} that charged it is not fully paid yet, so the billing desk settles the return with it.");
            }
            else
            {
                refundable.Add(credit);
            }
        }

        // What each refundable return is worth on a bill of returns of its own: its price less its share of the sale's discounts,
        // valued as that bill values it (BillService.AttachAsync, BillTotalsCalculator), to the paisa; the bill rounds the total.
        if (refundable.Count > 0)
        {
            var shares = await ReturnCreditService.DiscountSharesAsync(db, Guid.Empty, refundable, ct);
            var totals = BillTotalsCalculator.Calculate(
                [.. refundable.Select(c => new BillLineInput(
                    c.GrossAmount, 0m, c.DiscountPercent, shares.GetValueOrDefault(c.Id), c.IsDiscountAllowed, c.TaxRate, true))],
                BillDiscountInput.None,
                SplitTerms.SelfPay);
            for (var i = 0; i < refundable.Count; i++)
            {
                var credit = refundable[i];
                standings[credit.Id] = new ReturnRefundStanding(
                    credit.SourceReference, ReturnRefundState.Refundable, Math.Max(-totals.Lines[i].Net, 0m), null, null, null, null);
            }
        }

        return standings;
    }

    /// <summary>
    /// The part of a paid cash refund that one return line had: the line's value on the bill of returns, with what the bill's
    /// rounding added or took left on its largest line, so a return's lines add up to the cash handed back.
    /// </summary>
    private static decimal PaidBackFor(Bill bill, Refund refund, Guid chargeId)
    {
        var lines = bill.Lines.Where(l => l.Quantity < 0m).Select(l => (l.ChargeId, Amount: -l.NetAmount)).ToList();
        var at = lines.FindIndex(l => l.ChargeId == chargeId);
        if (at < 0)
        {
            return 0m;
        }

        var largest = lines.IndexOf(lines.MaxBy(l => l.Amount));
        var rest = refund.Amount - lines.Sum(l => l.Amount);
        return lines[at].Amount + (at == largest ? rest : 0m);
    }
}
