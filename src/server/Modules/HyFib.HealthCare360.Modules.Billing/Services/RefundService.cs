using System.Globalization;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Numbering;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// Refunds, credit notes and write-offs (MB-05, OPB-06, IPB-08). A refund is requested, approved by a second person and
/// only then paid out (cash from the open shift, bank/UPI with a reference, or reversed through the payment gateway).
/// A credit note or write-off is asked for by one person and issued when an approver, another person, approves it
/// (<see cref="CreditNoteApproval"/>); both are audited.
/// </summary>
public sealed class RefundService(
    HospitalDbContext db,
    INumberSeries numbers,
    ShiftService shifts,
    INotificationService notifications,
    IAuditLogger audit,
    IApprovals approvals,
    IServiceProvider services,
    IEInvoiceQueue einvoices,
    ICurrentUser currentUser,
    TimeProvider time,
    ILogger<RefundService> logger,
    DoctorFeeService fees,
    PatientAccessGuard guard)
{
    public async Task<Result<Guid>> RequestAsync(RequestRefundRequest request, CancellationToken ct)
    {
        await using var transaction = await db.BeginOwnedTransactionAsync(ct);
        Refund refund;
        if (request.BillId is { } billId)
        {
            var bill = await db.Set<Bill>().FirstOrDefaultAsync(b => b.Id == billId, ct);
            if (bill is null)
            {
                return Error.NotFound(nameof(Bill), billId);
            }

            var available = bill.RefundableAmount - await OutstandingForBillAsync(billId, ct);
            if (request.Amount > available)
            {
                return Error.Rule("billing.refund_exceeds", $"Only ₹{Money.FormatInr(Math.Max(available, 0m))} can be refunded on this bill.");
            }

            refund = await StageRequestAsync(bill.FacilityId, RefundPurpose.Bill, bill.PatientId, bill.Id, bill.IpAccountId, request.Amount, request.Reason, ct);
        }
        else if (request.AdvanceId is { } advanceId)
        {
            var advance = await db.Set<PatientAdvance>().FirstOrDefaultAsync(a => a.Id == advanceId, ct);
            if (advance is null)
            {
                return Error.NotFound(nameof(PatientAdvance), advanceId);
            }

            var available = advance.Balance - await OutstandingForAdvanceAsync(advanceId, ct);
            if (request.Amount > available)
            {
                return Error.Rule("billing.refund_exceeds", $"Only ₹{Money.FormatInr(Math.Max(available, 0m))} of the advance can be refunded.");
            }

            refund = await StageRequestAsync(
                advance.FacilityId, RefundPurpose.Advance, advance.PatientId, null, null, request.Amount, request.Reason, ct, advanceId: advance.Id);
        }
        else
        {
            var accountId = request.IpAccountId!.Value;
            var account = await db.Set<IpAccount>().FirstOrDefaultAsync(a => a.Id == accountId, ct);
            if (account is null)
            {
                return Error.NotFound(nameof(IpAccount), accountId);
            }

            var available = account.DepositBalance - await OutstandingForAccountAsync(accountId, ct);
            if (request.Amount > available)
            {
                return Error.Rule("billing.refund_exceeds", $"Only ₹{Money.FormatInr(Math.Max(available, 0m))} of the advance can be refunded.");
            }

            refund = await StageRequestAsync(account.FacilityId, RefundPurpose.Deposit, account.PatientId, null, account.Id, request.Amount, request.Reason, ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await NotifyApproversAsync(refund, ct);
        return refund.Id;
    }

    public async Task<Result> ApproveAsync(Guid id, string? remarks, CancellationToken ct)
    {
        var refund = await db.Set<Refund>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (refund is null)
        {
            return Error.NotFound(nameof(Refund), id);
        }

        if (currentUser.UserId is not { } approverId)
        {
            return BillingDb.SignInRequired;
        }

        var approved = refund.Approve(approverId, remarks, time.GetUtcNow());
        if (approved.IsFailure)
        {
            return approved;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, "billing.refund.approved", $"Approved refund {refund.RefundNumber} of ₹{Money.FormatInr(refund.Amount)}")
        {
            PatientId = refund.PatientId,
            EntityType = nameof(Refund),
            EntityId = refund.Id.ToString(),
            Severity = AuditSeverity.Warning,
        });
        await db.SaveChangesAsync(ct);
        await NotifyRequesterAsync(refund, "Refund approved", ct);
        return Result.Success();
    }

    public async Task<Result> RejectAsync(Guid id, string reason, CancellationToken ct)
    {
        var refund = await db.Set<Refund>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (refund is null)
        {
            return Error.NotFound(nameof(Refund), id);
        }

        if (currentUser.UserId is not { } approverId)
        {
            return BillingDb.SignInRequired;
        }

        var rejected = refund.Reject(approverId, reason, time.GetUtcNow());
        if (rejected.IsFailure)
        {
            return rejected;
        }

        await db.SaveChangesAsync(ct);
        await NotifyRequesterAsync(refund, "Refund rejected", ct);
        return Result.Success();
    }

    /// <summary>
    /// Pays out an approved refund and reduces the bill's refundable balance, the IP advance or the patient advance. The money
    /// goes back the way it came in (<see cref="RefundPayouts"/>): in cash, by card, UPI, wallet or the payment gateway only
    /// as far as it came in that way; by bank transfer or cheque, any of it.
    /// </summary>
    public async Task<Result> PayAsync(Guid id, PayRefundRequest request, CancellationToken ct)
    {
        var refund = await db.Set<Refund>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (refund is null)
        {
            return Error.NotFound(nameof(Refund), id);
        }

        if (refund.Status != RefundStatus.Approved)
        {
            return Error.Rule("billing.refund_not_approved", "Only approved refunds can be paid out.");
        }

        if (request.Mode is not (PaymentMode.Cash or PaymentMode.PaymentGateway) && string.IsNullOrWhiteSpace(request.Reference))
        {
            return Error.Field("reference", "Enter the transfer, reversal or cheque reference.");
        }

        // The money goes back the way it came in: cash only for cash paid, a reversal only to what paid (RefundPayouts). Payouts
        // of the same money (a stay's, a bill's, an advance's) are weighed and saved one after the other.
        await using var transaction = await db.BeginOwnedTransactionAsync(ct);
        await RefundPayouts.LockAsync(db, refund, ct);
        if (RefundPayouts.FollowsPayment(request.Mode)
            && await RefundPayouts.LeftByModeAsync(db, refund, ct) is var ways
            && RefundPayouts.Refusal(refund, request.Mode, ways.Left, ways.Stay) is { } wrongWay)
        {
            return wrongWay;
        }

        var shift = request.Mode == PaymentMode.Cash ? await shifts.RequireOpenShiftAsync(ct) : Result<CashierShift?>.Ok(await shifts.CurrentAsync(ct));
        if (shift.IsFailure)
        {
            return shift.Error!;
        }

        Bill? bill = null;
        IpAccount? account = null;
        PatientAdvance? advance = null;
        switch (refund.Purpose)
        {
            case RefundPurpose.Bill:
                bill = await db.Set<Bill>().FirstAsync(b => b.Id == refund.BillId, ct);
                if (refund.Amount > bill.RefundableAmount)
                {
                    return Error.Rule("billing.refund_exceeds", $"Only ₹{Money.FormatInr(bill.RefundableAmount)} is refundable on this bill now.");
                }

                break;

            case RefundPurpose.Advance:
                advance = await db.Set<PatientAdvance>().FirstAsync(a => a.Id == refund.AdvanceId, ct);
                if (refund.Amount > advance.Balance)
                {
                    return Error.Rule("billing.advance_insufficient", $"The advance balance is ₹{Money.FormatInr(Math.Max(advance.Balance, 0m))}.");
                }

                break;

            default:
                account = await db.Set<IpAccount>().FirstAsync(a => a.Id == refund.IpAccountId, ct);
                if (refund.Amount > account.DepositBalance)
                {
                    return Error.Rule("billing.deposit_insufficient", $"The advance balance is ₹{Money.FormatInr(account.DepositBalance)}.");
                }

                break;
        }

        var reference = request.Reference;
        if (request.Mode == PaymentMode.PaymentGateway)
        {
            var reversal = await RefundThroughGatewayAsync(refund, ct);
            if (reversal.IsFailure)
            {
                return reversal.Error!;
            }

            // Paid out in HC360 now; the reconciliation job follows it until the bank confirms it (or it fails).
            reference = reversal.Value.RefundId;
            refund.StartGatewayRefund(reversal.Value.RefundId, reversal.Value.Payment, time.GetUtcNow());
        }

        var paid = refund.MarkPaid(request.Mode, reference, currentUser.UserId, shift.Value?.Id, shift.Value?.Counter, time.GetUtcNow());
        if (paid.IsFailure)
        {
            return paid;
        }

        var applied = bill is not null ? bill.ApplyRefund(refund.Amount)
            : advance is not null ? advance.Refund(refund.Amount)
            : account!.RefundDeposit(refund.Amount);
        if (applied.IsFailure)
        {
            return applied;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, "billing.refund.paid", $"Paid refund {refund.RefundNumber} of ₹{Money.FormatInr(refund.Amount)} by {request.Mode}")
        {
            PatientId = refund.PatientId,
            EntityType = nameof(Refund),
            EntityId = refund.Id.ToString(),
            Severity = AuditSeverity.Warning,
        });

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (refund.GatewayRefundId is not null)
        {
            // The gateway has already returned the money; make the reconciliation trail impossible to miss.
            logger.LogCritical(ex, "Gateway refund {GatewayRefundId} for {RefundNumber} succeeded but could not be recorded", refund.GatewayRefundId, refund.RefundNumber);
            throw;
        }

        await transaction.CommitAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// Asks for a credit note or write-off on a finalized bill. Nothing changes until an approver, someone other than the
    /// person asking, approves it; it is then issued on the bill as it is now, or not at all
    /// (<see cref="IssueApprovedCreditNoteAsync"/>). A credit note names the services it corrects, and must when the bill
    /// carries GST (<see cref="CreditedLinesAsync"/>); the approver sees the GST it takes off each.
    /// </summary>
    public async Task<Result<ApprovalRequestDto>> RequestCreditNoteAsync(Guid billId, IssueCreditNoteRequest request, CancellationToken ct)
    {
        var bill = await db.Set<Bill>().AsNoTracking().Include(b => b.Lines).FirstOrDefaultAsync(b => b.Id == billId, ct);
        if (bill is null)
        {
            return Error.NotFound(nameof(Bill), billId);
        }

        if (request.Kind == CreditNoteKind.PayerReturn)
        {
            return Error.Rule("billing.credit_returns_on_the_bill", "Returns are credited with the bill's returns credit, which works out the payer's share.");
        }

        var amount = Money.Round(request.Amount);
        var creditable = request.Kind == CreditNoteKind.PayerShare ? await PayerCreditableAsync(bill, amount, ct) : bill.CanCredit(amount);
        if (creditable.IsFailure)
        {
            return creditable.Error!;
        }

        var lines = request.Lines?.Select(l => new CreditNoteLinePayload(l.BillLineId, Money.Round(l.Amount))).ToList();
        var credited = await CreditedLinesAsync(bill, request.Kind, lines, ct);
        if (credited.IsFailure)
        {
            return credited.Error!;
        }

        var what = CreditNoteApproval.Words(request.Kind);
        var timeBarred = GstTimeBarred(bill);
        var details = request.Kind == CreditNoteKind.PayerShare
            ? new List<ApprovalDetail>
            {
                new("Bill", bill.BillNumber ?? bill.Id.ToString()),
                new("Payer's share", $"₹{Money.FormatInr(bill.PayerAmount + bill.PayerDebitAmount)}"),
                new("Settled by the payer", $"₹{Money.FormatInr(bill.PayerSettledAmount)}"),
                new("Disallowed by the payer", $"₹{Money.FormatInr(bill.PayerDisallowedAmount)}"),
                new("Already credited to the payer", $"₹{Money.FormatInr(await PayerCreditedAsync(bill.Id, ct))}"),
                new(what, $"₹{Money.FormatInr(amount)}"),
            }
            : new List<ApprovalDetail>
            {
                new("Bill", bill.BillNumber ?? bill.Id.ToString()),
                new("Patient's share", $"₹{Money.FormatInr(bill.PatientAmount)}"),
                new("Paid", $"₹{Money.FormatInr(bill.PaidAmount)}"),
                new("Already credited", $"₹{Money.FormatInr(bill.CreditAmount)}"),
                new("Balance due", $"₹{Money.FormatInr(bill.DueAmount)}"),
                new(what, $"₹{Money.FormatInr(amount)}"),
            };
        var gst = 0m;
        foreach (var (line, before, lineAmount) in credited.Value)
        {
            var share = timeBarred
                ? new GstShare(lineAmount, 0m, 0m, 0m)
                : GstCreditNotes.Share(line.NetAmount, line.TaxableAmount, before, lineAmount, bill.IsInterState);
            gst += share.Gst;
            details.Add(new(Shorten(line.Description), share.Gst == 0m
                ? $"₹{Money.FormatInr(lineAmount)}"
                : $"₹{Money.FormatInr(lineAmount)}, of it GST ₹{Money.FormatInr(share.Gst)} at {line.TaxRate.ToString("0.##", CultureInfo.InvariantCulture)}%"));
        }

        if (credited.Value.Count > 0)
        {
            details.Add(new("GST credited", timeBarred
                ? $"None: the bill's GST could be reduced until {LastDayText(bill)} (CGST Act s.34(2))"
                : $"₹{Money.FormatInr(gst)}"));
        }

        return await approvals.RequestAsync(
            CreditNoteApproval.KindOf(request.Kind),
            new ApprovalSubject(nameof(Bill), bill.Id, bill.Version, bill.FacilityId, bill.PatientId),
            new CreditNotePayload(bill.Id, request.Kind, amount, request.Reason.Trim(), lines is { Count: > 0 } ? lines : null),
            $"{what} of ₹{Money.FormatInr(amount)} on bill {bill.BillNumber}",
            details,
            request.Reason,
            ct);
    }

    /// <summary>
    /// Issues an approved credit note or write-off, in the approval's transaction (the approval saves and commits). It is
    /// issued only on the bill as it was asked for: a bill paid, refunded or credited since was approved for a balance it
    /// no longer has. The person who asked and the approver are both kept on the note. A credit note takes the taxable value
    /// and the GST off each line it names at the line's rate, unless the time to reduce the bill's GST has passed.
    /// </summary>
    internal async Task<Result<string>> IssueApprovedCreditNoteAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<CreditNotePayload>(approval.Payload);
        var bill = await db.Set<Bill>().Include(b => b.Lines).FirstOrDefaultAsync(b => b.Id == asked.BillId, ct);
        if (bill is null)
        {
            return Error.NotFound(nameof(Bill), asked.BillId);
        }

        // The note changes the patient's account: issued only by an approver who may open the record, as asking was (EHR-07).
        // A refusal leaves the request waiting for one who may.
        var access = await guard.EnsureCanOpenAsync(bill.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        if (bill.Version != approval.SubjectVersion)
        {
            return Error.Rule("approval.stale",
                $"Bill {bill.BillNumber} changed after this was asked for (a payment, a refund or another credit). Ask again, against the bill as it is now.");
        }

        var lines = await CreditedLinesAsync(bill, asked.Kind, asked.Lines, ct);
        if (lines.IsFailure)
        {
            return lines.Error!;
        }

        // A payer credit note lowers the payer's invoice for what it already did not pay (the settlement's deduction): the
        // patient owes the same. Anything else lowers what the patient owes.
        var credited = asked.Kind == CreditNoteKind.PayerShare ? await PayerCreditableAsync(bill, asked.Amount, ct) : bill.ApplyCredit(asked.Amount);
        if (credited.IsFailure)
        {
            return credited.Error!;
        }

        var note = new CreditNote
        {
            FacilityId = bill.FacilityId,

            // A write-off is no GST credit note: it takes a number of its own series, so the credit notes' series that
            // GSTR-1 table 13 reports has no gaps.
            Number = await numbers.NextAsync(asked.Kind == CreditNoteKind.WriteOff ? BillingNumberSeries.WriteOff : BillingNumberSeries.CreditNote, bill.FacilityId, ct),
            Kind = asked.Kind,
            BillId = bill.Id,
            PatientId = bill.PatientId,
            Amount = asked.Amount,
            Reason = asked.Reason,
            RequestedBy = approval.RequestedBy,
            RequestedByName = approval.RequestedByName,
            IssuedBy = currentUser.UserId,
            IssuedByName = currentUser.DisplayName ?? currentUser.UserName,
            IssuedAt = time.GetUtcNow(),
        };
        var timeBarred = GstTimeBarred(bill);
        foreach (var (line, before, amount) in lines.Value)
        {
            note.Credit(line, before, amount, bill.IsInterState, timeBarred);
        }

        db.Add(note);
        if (asked.Kind != CreditNoteKind.WriteOff)
        {
            // What the note credits comes off the doctors' shares of what it credits (a write-off is a bad debt: they stand).
            await fees.FollowCreditsAsync(bill, ct);
        }

        if (asked.Kind is CreditNoteKind.CreditNote or CreditNoteKind.PayerShare && note.Lines.Count > 0 && !timeBarred && bill.TaxAmount != 0
            && bill.PayerId is not null)
        {
            // A credit note on a B2B bill is an e-invoice too (GST rule 48(4)): its IRN is asked for once it is issued.
            await einvoices.QueueAsync(CreditNoteEInvoiceSource.Key, note.Id, note.FacilityId, BillingTime.LocalDate(note.IssuedAt), ct);
        }

        var gst = note.Lines.Count == 0 ? string.Empty
            : timeBarred ? $"; GST not reduced: the time for it ended on {LastDayText(bill)} (CGST Act s.34(2))"
            : $"; GST ₹{Money.FormatInr(note.GstAmount)} on {note.Lines.Count} service{(note.Lines.Count == 1 ? string.Empty : "s")}";
        if (asked.Kind == CreditNoteKind.PayerShare)
        {
            // The bill's version moves with the note, so a second payer credit asked against the bill as it was is stale.
            db.Entry(bill).State = EntityState.Modified;
        }

        var issuedAction = asked.Kind switch
        {
            CreditNoteKind.WriteOff => "billing.bill.written_off",
            CreditNoteKind.PayerShare => "billing.payer_credit_note.issued",
            _ => "billing.credit_note.issued",
        };
        audit.Add(new AuditEntry(AuditCategories.Data, issuedAction,
            $"{note.Number}: ₹{Money.FormatInr(note.Amount)} on bill {bill.BillNumber}{gst} — {note.Reason} (asked for by {note.RequestedByName}, approved by {note.IssuedByName})")
        {
            PatientId = bill.PatientId,
            EntityType = nameof(Bill),
            EntityId = bill.Id.ToString(),
            Severity = AuditSeverity.Warning,
        });
        return note.Number;
    }

    /// <summary>
    /// The bill lines a credit note corrects, each with what earlier credit notes took off it and what this one takes:
    /// lines of this bill, charged (not a return), and not credited beyond their value. A credit note on a bill with GST
    /// must name them, since the GST it takes off is each line's own; a write-off names none.
    /// </summary>
    private async Task<Result<IReadOnlyList<(BillLine Line, decimal Before, decimal Amount)>>> CreditedLinesAsync(
        Bill bill, CreditNoteKind kind, IReadOnlyList<CreditNoteLinePayload>? asked, CancellationToken ct)
    {
        if (asked is not { Count: > 0 })
        {
            if (kind is CreditNoteKind.CreditNote or CreditNoteKind.PayerShare && bill.TaxAmount != 0m)
            {
                return Error.Field("lines",
                    "Name the services this credit note corrects, with the amount on each: the bill carries GST, and the GST credited is each service's own.");
            }

            return Result<IReadOnlyList<(BillLine, decimal, decimal)>>.Ok([]);
        }

        if (kind == CreditNoteKind.WriteOff)
        {
            return Error.Field("lines", "A write-off is of the balance due, not of services: leave out the lines.");
        }

        var ids = asked.Select(l => l.BillLineId).ToList();
        var before = await db.Set<CreditNoteLine>().AsNoTracking()
            .Where(l => ids.Contains(l.BillLineId))
            .GroupBy(l => l.BillLineId)
            .Select(g => new { g.Key, Amount = g.Sum(l => l.Amount) })
            .ToDictionaryAsync(g => g.Key, g => g.Amount, ct);
        var lines = new List<(BillLine, decimal, decimal)>();
        foreach (var (item, index) in asked.Select((item, index) => (item, index)))
        {
            var line = bill.Lines.FirstOrDefault(l => l.Id == item.BillLineId);
            if (line is null)
            {
                return Error.Field($"lines[{index}].billLineId", "This service is not on the bill.");
            }

            if (kind == CreditNoteKind.PayerShare && !line.IsPayerPayable)
            {
                return Error.Rule("billing.credit_not_payer_payable", $"The payer does not pay for {line.Description}, so its credit note is not the payer's.");
            }

            if (line.Quantity < 0 || line.NetAmount <= 0m)
            {
                return Error.Rule("billing.credit_exceeds_line", $"{line.Description} comes to nothing on this bill, so it cannot be credited.");
            }

            var credited = before.GetValueOrDefault(line.Id);
            var left = line.NetAmount - credited;
            if (item.Amount > left)
            {
                return Error.Rule("billing.credit_exceeds_line", left <= 0m
                    ? $"{line.Description} is already credited in full."
                    : $"At most ₹{Money.FormatInr(left)} can be credited on {line.Description}.");
            }

            lines.Add((line, credited, item.Amount));
        }

        return lines;
    }

    /// <summary>
    /// A payer credit note: on a finalized bill with a payer, of at most what the payer's settlements disallowed less what
    /// earlier payer credit notes credited.
    /// </summary>
    private async Task<Result> PayerCreditableAsync(Bill bill, decimal amount, CancellationToken ct)
    {
        if (amount <= 0)
        {
            return Error.Rule("billing.amount_invalid", "Enter an amount greater than zero.");
        }

        if (bill.Status is not (BillStatus.Finalized or BillStatus.PartiallyPaid or BillStatus.Paid) || !bill.HasPayer)
        {
            return Error.Rule("billing.bill_not_creditable", "A payer credit note applies to a finalized bill with a payer.");
        }

        var left = bill.PayerDisallowedAmount - await PayerCreditedAsync(bill.Id, ct);
        return amount > left
            ? Error.Rule("billing.payer_credit_exceeds", left <= 0m
                ? "The payer has not settled this bill for less than billed, or its shortfall is already credited: record the settlement and its deductions first."
                : $"At most ₹{Money.FormatInr(left)} can be credited to the payer: what its settlements disallowed, less earlier payer credit notes.")
            : Result.Success();
    }

    /// <summary>
    /// What payer credit notes already took off the payer's invoice: of deductions, and of its share of returns (which
    /// counts in what it will not pay, <see cref="Bill.ApplyPayerCredit"/>, and is credited once).
    /// </summary>
    private Task<decimal> PayerCreditedAsync(Guid billId, CancellationToken ct) =>
        db.Set<CreditNote>().Where(c => c.BillId == billId && (c.Kind == CreditNoteKind.PayerShare || c.Kind == CreditNoteKind.PayerReturn)).SumAsync(c => c.Amount, ct);

    /// <summary>The date the bill was invoiced, from which the time to reduce its GST runs.</summary>
    private static DateOnly BillDate(Bill bill) => BillingTime.LocalDate(bill.FinalizedAt ?? bill.CreatedAt);

    private bool GstTimeBarred(Bill bill) => BillingTime.Today(time) > GstCreditNotes.LastDay(BillDate(bill));

    private static string LastDayText(Bill bill) => GstCreditNotes.LastDay(BillDate(bill)).ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    private static string Shorten(string text) => text.Length <= 60 ? text : text[..59] + "…";

    /// <summary>
    /// Creates a refund request inside the caller's transaction (number allocated there). Without a signed-in user (a
    /// system request, for example a cancelled prepaid appointment) any holder of the approve permission may approve it.
    /// The caller saves.
    /// </summary>
    internal async Task<Refund> StageRequestAsync(
        Guid facilityId, RefundPurpose purpose, Guid patientId, Guid? billId, Guid? ipAccountId, decimal amount, string reason, CancellationToken ct,
        Guid? advanceId = null)
    {
        var number = await numbers.NextAsync(BillingNumberSeries.Refund, facilityId, ct);
        var refund = Refund.Request(
            facilityId, number, purpose, patientId, billId, ipAccountId, amount, reason, currentUser.UserId, currentUser.DisplayName ?? currentUser.UserName, time.GetUtcNow());
        refund.AdvanceId = advanceId;
        db.Add(refund);
        return refund;
    }

    /// <summary>
    /// Returns an advance adjusted on a cancelled bill to the IP deposit or the patient advance it came from (immediately
    /// complete, no money moves). The caller saves.
    /// </summary>
    internal async Task<Refund> StageAdvanceReturnAsync(Bill bill, decimal amount, string reason, CancellationToken ct, Guid? advanceId = null)
    {
        var number = await numbers.NextAsync(BillingNumberSeries.Refund, bill.FacilityId, ct);
        var refund = Refund.ReturnToAdvance(bill.FacilityId, number, bill.PatientId, bill.Id, bill.IpAccountId, amount, reason, currentUser.UserId, time.GetUtcNow());
        refund.AdvanceId = advanceId;
        db.Add(refund);
        return refund;
    }

    internal async Task<decimal> OutstandingForAdvanceAsync(Guid advanceId, CancellationToken ct) =>
        await db.Set<Refund>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(r => r.AdvanceId == advanceId && r.Purpose == RefundPurpose.Advance && (r.Status == RefundStatus.Requested || r.Status == RefundStatus.Approved))
            .SumAsync(r => r.Amount, ct)
        + db.Set<Refund>().Local
            .Where(r => r.AdvanceId == advanceId && r.Purpose == RefundPurpose.Advance && r.IsOutstanding && db.Entry(r).State == EntityState.Added)
            .Sum(r => r.Amount);

    internal Task<decimal> OutstandingForBillAsync(Guid billId, CancellationToken ct) =>
        db.Set<Refund>()
            .Where(r => r.BillId == billId && r.Purpose == RefundPurpose.Bill && (r.Status == RefundStatus.Requested || r.Status == RefundStatus.Approved))
            .SumAsync(r => r.Amount, ct);

    internal Task<decimal> OutstandingForAccountAsync(Guid ipAccountId, CancellationToken ct) =>
        db.Set<Refund>()
            .Where(r => r.IpAccountId == ipAccountId && r.Purpose == RefundPurpose.Deposit && (r.Status == RefundStatus.Requested || r.Status == RefundStatus.Approved))
            .SumAsync(r => r.Amount, ct);

    private async Task<Result<(string RefundId, GatewayPaymentRef Payment)>> RefundThroughGatewayAsync(Refund refund, CancellationToken ct)
    {
        var gateway = services.GetService<IPaymentGateway>();
        if (gateway is null)
        {
            return Error.Rule("billing.gateway_not_configured", "No payment gateway is configured. Refund by another mode.");
        }

        var payment = await GatewayPaymentForAsync(refund, ct);
        if (payment is null)
        {
            return Error.Rule("billing.gateway_payment_missing", "No online payment large enough to reverse was found. Refund by another mode.");
        }

        // Keyed by the refund: a second click while the first request is still out gets the same gateway refund. It goes
        // to the gateway that took the payment, even after the facility has switched gateways.
        var result = await gateway.RefundAsync(
            payment, refund.Amount, refund.Reason, refund.GatewayIdempotencyKey, refund.FacilityId, ct);
        if (!result.Success || string.IsNullOrWhiteSpace(result.RefundId))
        {
            return Error.Rule("billing.gateway_refund_failed", result.Error ?? "The payment gateway declined the refund.");
        }

        return (result.RefundId, payment);
    }

    /// <summary>
    /// The online payment a gateway refund reverses: an online patient advance (appointment prepayment) on its own
    /// payment; bills and IP advances on the latest paid payment link or checkout large enough to cover the refund, of the
    /// bill or of its stay (the stay's advances and bills: the money a stay's refund is weighed against, RefundPayouts).
    /// <paramref name="alreadyPaidOut"/> is set when the refund is sent again after the gateway failed it, so its amount
    /// already counts against the advance.
    /// </summary>
    internal async Task<GatewayPaymentRef?> GatewayPaymentForAsync(Refund refund, CancellationToken ct, bool alreadyPaidOut = false)
    {
        if (refund.Purpose == RefundPurpose.Advance)
        {
            return await db.Set<PatientAdvance>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(a => a.Id == refund.AdvanceId && a.Amount - a.RefundedAmount + (alreadyPaidOut ? refund.Amount : 0m) >= refund.Amount)
                .Select(a => new GatewayPaymentRef(a.Provider, a.GatewayPaymentId, a.GatewayOrderId))
                .FirstOrDefaultAsync(ct);
        }

        var stay = await RefundPayouts.StayOfAsync(db, refund, ct);
        var stayBills = db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(b => stay != null && b.IpAccountId == stay).Select(b => (Guid?)b.Id);
        return await db.Set<GatewayOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(o => o.FacilityId == refund.FacilityId)
            .Where(o => (refund.BillId != null && o.BillId == refund.BillId) || (stay != null && (o.IpAccountId == stay || stayBills.Contains(o.BillId))))
            .Where(o => o.Status == GatewayOrderStatus.Paid && o.GatewayPaymentId != null && o.PaidAmount >= refund.Amount)
            .OrderByDescending(o => o.PaidAt)
            .Select(o => new GatewayPaymentRef(o.Provider, o.GatewayPaymentId!, o.OrderId))
            .FirstOrDefaultAsync(ct);
    }

    internal Task NotifyApproversAsync(Refund refund, CancellationToken ct) =>
        notifications.NotifyPermissionHoldersAsync(
            BillingPermissions.RefundsApprove,
            refund.FacilityId,
            "Refund awaiting approval",
            $"{refund.RefundNumber}: ₹{Money.FormatInr(refund.Amount)} — {refund.Reason}",
            $"/billing/refunds/{refund.Id}",
            "billing",
            "warning",
            ct);

    private Task NotifyRequesterAsync(Refund refund, string title, CancellationToken ct) =>
        refund.RequestedBy is { } requester
            ? notifications.NotifyUsersAsync([requester], title, $"{refund.RefundNumber}: ₹{Money.FormatInr(refund.Amount)}", $"/billing/refunds/{refund.Id}", "billing", "info", ct)
            : Task.CompletedTask;
}
