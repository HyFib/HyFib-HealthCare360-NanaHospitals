namespace HyFib.HealthCare360.Modules.Billing.Domain;

public enum BillType
{
    OutPatient = 0,
    InPatient,
}

public enum BillStatus
{
    Draft = 0,
    Finalized,
    PartiallyPaid,
    Paid,
    Cancelled,
    Refunded,
}

/// <summary>Payer terms captured on a bill so its split can be recalculated without further look-ups.</summary>
public sealed record BillPayerTerms(
    PayerType PayerType,
    Guid? PayerId,
    Guid? TariffPlanId,
    Guid? PolicyId,
    Guid? PreAuthorizationId,
    decimal CoPayPercent,
    decimal? CoverageLimit)
{
    public static BillPayerTerms SelfPay(PayerType payerType, Guid? tariffPlanId) => new(payerType, null, tariffPlanId, null, null, 0m, null);

    /// <summary>True when a third party (insurer, TPA, corporate or government scheme) pays part of the bill.</summary>
    public bool HasPayer => PayerId is not null && PayerType is PayerType.Insurance or PayerType.Corporate or PayerType.GovernmentScheme;
}

/// <summary>
/// OP or IP bill (OPB, IPB, MB-05/06). A draft reserves charges and can change freely; finalization allocates a gap-free
/// number and freezes the lines. The patient share and the payer share are tracked separately: <see cref="DueAmount"/>
/// is what the counter collects, while the payer share is recovered through insurance/corporate claims.
/// </summary>
public sealed class Bill : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }

    /// <summary>Allocated at finalization, inside the finalizing transaction, so numbers are gap-free.</summary>
    public string? BillNumber { get; set; }

    public BillType Type { get; set; }

    /// <summary>OP bills: which of the visit's services it holds, the consultation's, the investigations or all of them.</summary>
    public OpBillKind OpKind { get; private set; }

    /// <summary>IP discharge bill; other IP bills are interim bills.</summary>
    public bool IsFinalBill { get; set; }

    public Guid PatientId { get; set; }
    public Guid? VisitId { get; set; }
    public Guid? AdmissionId { get; set; }
    public Guid? IpAccountId { get; set; }
    public PayerType PayerType { get; set; }
    public Guid? PayerId { get; set; }
    public Guid? TariffPlanId { get; set; }
    public Guid? PolicyId { get; set; }
    public Guid? PreAuthorizationId { get; set; }

    /// <summary>
    /// OP bills: the package the visit is billed at (MB-02, OPB). Its line is on the bill, and what it absorbs is each
    /// line's <see cref="BillLine.PackageCoveredAmount"/>. An admission's package is on its IP account instead.
    /// </summary>
    public Guid? PackageId { get; set; }

    public decimal CoPayPercent { get; set; }

    /// <summary>Most the payer covers (pre-auth approval); <c>null</c> = no cap (corporate or scheme credit).</summary>
    public decimal? PayerCoverageLimit { get; set; }

    public decimal? BillDiscountPercent { get; set; }
    public decimal? BillDiscountValue { get; set; }
    public string? DiscountReason { get; set; }
    public Guid? DiscountApprovedBy { get; set; }

    /// <summary>User discount (line + bill level) sanctioned by an approver; finalization re-checks against it.</summary>
    public decimal ApprovedDiscountAmount { get; set; }

    public decimal GrossAmount { get; set; }
    public decimal PackageCoveredAmount { get; set; }
    public decimal TariffDiscountAmount { get; set; }
    public decimal LineDiscountAmount { get; set; }
    public decimal BillDiscountAmount { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal TaxableAmount { get; set; }
    public decimal CgstAmount { get; set; }
    public decimal SgstAmount { get; set; }

    /// <summary>
    /// IGST, on a bill finalized as a supply to another state before every bill took the facility's state as its place of
    /// supply (<see cref="SetPlaceOfSupply"/>); nothing on any other bill.
    /// </summary>
    public decimal IgstAmount { get; set; }

    public decimal TaxAmount { get; set; }

    /// <summary>
    /// The state of supply as its GST code ("33"): the facility's own, whoever pays (IGST Act s.12(3) and s.12(4)); null
    /// while the facility has no GSTIN.
    /// </summary>
    public string? PlaceOfSupply { get; private set; }

    /// <summary>
    /// Taxed as a supply to another state (IGST): only a bill finalized so before every bill was supplied in the facility's
    /// state. Its credit and debit notes take back and add GST as it was charged, as IGST.
    /// </summary>
    public bool IsInterState { get; private set; }

    public decimal RoundOffAmount { get; set; }

    /// <summary>
    /// Why the bill is free of cost by law: its visit's reason (the victim of a sexual offence or an acid attack, BNSS 2023
    /// s.397, and the MLC entry). Every line comes to nothing and nothing is collected; <c>null</c> for a bill charged as usual.
    /// </summary>
    public string? FreeTreatmentReason { get; private set; }

    /// <summary>What the services would have cost, after package cover and tariff concessions, had the treatment not been free.</summary>
    public decimal FreeTreatmentAmount { get; set; }

    public decimal NetAmount { get; set; }
    public decimal PayerAmount { get; set; }
    public decimal PatientAmount { get; set; }
    public decimal CoPayAmount { get; set; }
    public decimal NonPayableAmount { get; set; }

    /// <summary>Patient payments (cash, card, UPI, gateway, advance adjustments).</summary>
    public decimal PaidAmount { get; set; }

    public decimal RefundedAmount { get; set; }

    /// <summary>Credit notes and write-offs that reduce what the patient owes.</summary>
    public decimal CreditAmount { get; set; }

    public decimal DueAmount { get; set; }
    public decimal RefundableAmount { get; set; }
    public decimal PayerSettledAmount { get; set; }

    /// <summary>
    /// What the payer will not pay of its share: its settlements' deductions (a rejected claim's unpaid balance among them),
    /// and its share of returns credited on the bill (<see cref="ApplyPayerCredit"/>).
    /// </summary>
    public decimal PayerDisallowedAmount { get; set; }

    /// <summary>What debit notes (supplementary invoices, CGST Act s.34(3)) added to the patient's share, GST included.</summary>
    public decimal DebitAmount { get; set; }

    /// <summary>What debit notes added to the payer's share, GST included.</summary>
    public decimal PayerDebitAmount { get; set; }
    public BillStatus Status { get; set; }
    public DateTimeOffset? FinalizedAt { get; set; }

    /// <summary>
    /// When a bill written on paper during a downtime was entered: <see cref="FinalizedAt"/> is the time on the paper, so
    /// this is what tells whether it came in after its month's GSTR-1 was filed.
    /// </summary>
    public DateTimeOffset? EnteredFromPaperAt { get; set; }
    public Guid? FinalizedBy { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public Guid? CancelledBy { get; set; }
    public string? CancelReason { get; set; }
    public string? Notes { get; set; }
    public List<BillLine> Lines { get; set; } = [];

    public decimal PayerOutstanding => Math.Max(PayerAmount + PayerDebitAmount - PayerSettledAmount - PayerDisallowedAmount, 0m);

    public bool IsOpenForPayment => (Status is BillStatus.Finalized or BillStatus.PartiallyPaid) && DueAmount > 0;

    public bool HasPayer => GetPayerTerms().HasPayer;

    public BillPayerTerms GetPayerTerms() => new(PayerType, PayerId, TariffPlanId, PolicyId, PreAuthorizationId, CoPayPercent, PayerCoverageLimit);

    public static Bill Draft(
        Guid facilityId, BillType type, bool isFinalBill, Guid patientId, Guid? visitId, Guid? admissionId, Guid? ipAccountId, BillPayerTerms terms)
    {
        var bill = new Bill
        {
            FacilityId = facilityId,
            Type = type,
            IsFinalBill = isFinalBill,
            PatientId = patientId,
            VisitId = visitId,
            AdmissionId = admissionId,
            IpAccountId = ipAccountId,
            Status = BillStatus.Draft,
        };
        bill.ApplyPayerTerms(terms);
        return bill;
    }

    /// <summary>
    /// Says which of its visit's services an OP draft holds. The caller moves the services that no longer belong on it.
    /// </summary>
    public Result HoldOnly(OpBillKind kind)
    {
        if (Status != BillStatus.Draft)
        {
            return NotDraft();
        }

        if (Type != BillType.OutPatient)
        {
            return Error.Rule("billing.use_ip_account", "In-patient services are billed from the IP account.");
        }

        OpKind = kind;
        return Result.Success();
    }

    public Result ApplyPayerTerms(BillPayerTerms terms)
    {
        if (Status != BillStatus.Draft)
        {
            return NotDraft();
        }

        var before = GetPayerTerms();
        PayerType = terms.PayerType;
        PayerId = terms.PayerId;
        TariffPlanId = terms.TariffPlanId;
        PolicyId = terms.PolicyId;
        PreAuthorizationId = terms.PreAuthorizationId;
        CoPayPercent = Math.Clamp(terms.CoPayPercent, 0m, 100m);
        PayerCoverageLimit = terms.CoverageLimit is { } limit ? Math.Max(Money.Round(limit), 0m) : null;
        if (GetPayerTerms() != before)
        {
            LapseDiscountApproval();
        }

        return Result.Success();
    }

    public Result AddCharge(Charge charge, bool isPayerPayable, string? sacCode)
    {
        if (Status != BillStatus.Draft)
        {
            return NotDraft();
        }

        if (charge.PatientId != PatientId)
        {
            return Error.Rule("billing.charge_other_patient", "This service belongs to another patient.");
        }

        var reserved = charge.ReserveFor(Id);
        if (reserved.IsFailure)
        {
            return reserved;
        }

        var order = Lines.Count == 0 ? 1 : Lines.Max(l => l.SortOrder) + 1;
        Lines.Add(BillLine.From(Id, charge, isPayerPayable, sacCode, order));
        LapseDiscountApproval();
        return Result.Success();
    }

    /// <summary>Removes a draft line and returns the id of the charge it carried (the caller releases the charge).</summary>
    public Result<Guid> RemoveLine(Guid lineId)
    {
        if (Status != BillStatus.Draft)
        {
            return NotDraft();
        }

        var line = Lines.FirstOrDefault(l => l.Id == lineId);
        if (line is null)
        {
            return Error.NotFound(nameof(BillLine), lineId);
        }

        Lines.Remove(line);
        LapseDiscountApproval();
        return line.ChargeId;
    }

    /// <summary>Replaces all staff discounts on the draft (line amounts in rupees plus one bill-level discount).</summary>
    public Result SetUserDiscounts(decimal? billPercent, decimal? billAmount, IReadOnlyDictionary<Guid, decimal> lineAmounts, string? reason)
    {
        if (Status != BillStatus.Draft)
        {
            return NotDraft();
        }

        if (FreeTreatmentReason is not null)
        {
            return Error.Rule("billing.free_treatment", "This bill is free of cost by law, so there is nothing to discount.");
        }

        foreach (var line in Lines)
        {
            // A credit keeps the discount its sale had (negative, set when the return was billed): staff set none on it, and
            // the bill discount set here leaves it out (BillTotalsCalculator), so its refund is not cut a second time.
            line.LineDiscountAmount = line.IsDiscountAllowed && line.GrossAmount > 0 && lineAmounts.TryGetValue(line.Id, out var amount)
                ? Math.Max(Money.Round(amount), 0m)
                : line.GrossAmount < 0 ? Math.Min(line.LineDiscountAmount, 0m) : 0m;
        }

        BillDiscountPercent = billPercent is > 0 ? Math.Clamp(billPercent.Value, 0m, 100m) : null;
        BillDiscountValue = BillDiscountPercent is null && billAmount is > 0 ? Money.Round(billAmount.Value) : null;
        DiscountReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        return Result.Success();
    }

    /// <summary>
    /// Records the discount an approver sanctioned on the bill as it is now. It holds for this bill only: once a service is
    /// added or removed, the package cover of a service changes, or the payer or package changes, the bill is not the one
    /// approved, and the sanction lapses (<see cref="LapseDiscountApproval"/>).
    /// </summary>
    public void RecordDiscountApproval(Guid approverId, decimal approvedAmount)
    {
        DiscountApprovedBy = approverId;
        ApprovedDiscountAmount = Math.Max(approvedAmount, 0m);
    }

    /// <summary>
    /// The discount approved for the bill as it was no longer covers it: what the approver saw has changed, so a discount
    /// above the user's own limit needs approving again before the bill is finalized. Staff re-applying the discounts on the
    /// bill as approved keep it.
    /// </summary>
    private void LapseDiscountApproval()
    {
        DiscountApprovedBy = null;
        ApprovedDiscountAmount = 0m;
    }

    /// <summary>
    /// Bills an OP draft at a package, or no longer (<c>null</c>). The caller adds or removes the package's line and
    /// applies its cover.
    /// </summary>
    public Result UsePackage(Guid? packageId)
    {
        if (Status != BillStatus.Draft)
        {
            return NotDraft();
        }

        if (Type != BillType.OutPatient)
        {
            return Error.Rule("billing.use_ip_package", "An admission's package is chosen on its IP account.");
        }

        if (PackageId != packageId)
        {
            LapseDiscountApproval();
        }

        PackageId = packageId;
        return Result.Success();
    }

    /// <summary>
    /// Marks how much of each line the package absorbs (lines not listed are billed in full): the IP account's package
    /// on a final bill, the bill's own on an OP bill. For a credit line the cover is negative: the part of the return
    /// that goes back to the package rather than to the patient.
    /// </summary>
    public void ApplyPackageCoverage(IReadOnlyDictionary<Guid, decimal> coveredByLine)
    {
        var changed = false;
        foreach (var line in Lines)
        {
            var cover = coveredByLine.TryGetValue(line.Id, out var covered)
                ? Math.Clamp(Money.Round(covered), Math.Min(line.GrossAmount, 0m), Math.Max(line.GrossAmount, 0m))
                : 0m;
            changed |= cover != line.PackageCoveredAmount;
            line.PackageCoveredAmount = cover;
        }

        if (changed)
        {
            LapseDiscountApproval();
        }
    }

    /// <summary>
    /// Where the bill is supplied for GST: the facility's own state, whoever pays. Health care is supplied where it is
    /// performed (IGST Act s.12(4)), a room and any service tied to the premises where the hospital stands (s.12(3)), and
    /// what is used in treatment is handed over there; so a payer registered in another state is billed CGST and SGST
    /// like any other, its GSTIN naming it as the buyer only. A draft only; the next <see cref="Recalculate"/> splits the
    /// tax as CGST and SGST.
    /// </summary>
    public void SetPlaceOfSupply(string? facilityState)
    {
        if (Status != BillStatus.Draft)
        {
            return;
        }

        PlaceOfSupply = facilityState;
        IsInterState = false;
    }

    /// <summary>
    /// Bills a draft free of cost by law (BNSS 2023, s.397), or as usual again (<c>null</c>): the visit's reason. Its staff
    /// discounts are cleared, as nothing is left to discount. A draft only; the next <see cref="Recalculate"/> applies it.
    /// </summary>
    public void SetFreeTreatment(string? reason)
    {
        if (Status != BillStatus.Draft)
        {
            return;
        }

        if (FreeTreatmentReason != reason)
        {
            LapseDiscountApproval();
        }

        FreeTreatmentReason = reason;
        if (reason is not null)
        {
            foreach (var line in Lines)
            {
                line.LineDiscountAmount = 0m;
            }

            BillDiscountPercent = null;
            BillDiscountValue = null;
            DiscountReason = null;
        }
    }

    public BillTotals Recalculate()
    {
        var ordered = Lines.OrderBy(l => l.SortOrder).ToList();
        var totals = BillTotalsCalculator.Calculate(
            ordered.Select(l => l.ToInput()).ToList(),
            new BillDiscountInput(BillDiscountPercent, BillDiscountValue),
            new SplitTerms(HasPayer, CoPayPercent, PayerCoverageLimit),
            FreeTreatmentReason is not null);

        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Apply(totals.Lines[i], IsInterState);
        }

        GrossAmount = totals.Gross;
        PackageCoveredAmount = totals.PackageCovered;
        TariffDiscountAmount = totals.TariffDiscount;
        LineDiscountAmount = totals.LineDiscount;
        BillDiscountAmount = totals.BillDiscount;
        DiscountAmount = totals.TotalDiscount;
        TaxableAmount = totals.Taxable;
        CgstAmount = IsInterState ? 0m : totals.Cgst;
        SgstAmount = IsInterState ? 0m : totals.Sgst;
        IgstAmount = IsInterState ? totals.Cgst + totals.Sgst : 0m;
        TaxAmount = totals.Tax;
        RoundOffAmount = totals.RoundOff;
        FreeTreatmentAmount = totals.FreeTreatment;
        NetAmount = totals.Net;
        PayerAmount = totals.PayerAmount;
        PatientAmount = totals.PatientAmount;
        CoPayAmount = totals.CoPay;
        NonPayableAmount = totals.NonPayable;
        UpdateBalances();
        return totals;
    }

    /// <summary>Freezes the bill under its gap-free number and notifies other modules (BillFinalized).</summary>
    public Result Finalize(string billNumber, Guid? userId, DateTimeOffset now)
    {
        if (Status != BillStatus.Draft)
        {
            return NotDraft();
        }

        if (Lines.Count == 0)
        {
            return Error.Rule("billing.bill_empty", "Add at least one service before finalizing the bill.");
        }

        Recalculate();
        BillNumber = billNumber;
        FinalizedAt = now;
        FinalizedBy = userId;
        Status = BillStatus.Finalized;
        Raise(new BillFinalized(Id, billNumber, PatientId, VisitId, AdmissionId, NetAmount, now, FacilityId));

        // A bill born settled (the payer covers it all) is paid as it is finalized: BillPaid follows BillFinalized.
        UpdateBalances();
        return Result.Success();
    }

    /// <summary>
    /// Records a patient payment. Counter payments may not exceed the balance; money that has already been captured
    /// by a POS terminal or the payment gateway is always recorded (<paramref name="allowExcess"/>), and any excess
    /// becomes refundable instead of being lost.
    /// </summary>
    public Result ApplyPayment(decimal amount, bool allowExcess)
    {
        if (amount <= 0)
        {
            return Error.Rule("billing.amount_invalid", "Enter an amount greater than zero.");
        }

        if (Status == BillStatus.Draft)
        {
            return Error.Rule("billing.bill_not_finalized", "Finalize the bill before collecting payment.");
        }

        if (!allowExcess)
        {
            if (!IsOpenForPayment)
            {
                return Error.Rule("billing.bill_not_payable", "This bill has no balance to collect.");
            }

            if (amount > DueAmount)
            {
                return Error.Rule("billing.overpayment", $"The balance on this bill is ₹{Money.FormatInr(DueAmount)}.");
            }
        }

        PaidAmount += amount;
        UpdateBalances();
        return Result.Success();
    }

    /// <summary>Whether a credit note or write-off of <paramref name="amount"/> may be issued on the bill as it is now.</summary>
    public Result CanCredit(decimal amount)
    {
        if (amount <= 0)
        {
            return Error.Rule("billing.amount_invalid", "Enter an amount greater than zero.");
        }

        if (Status is not (BillStatus.Finalized or BillStatus.PartiallyPaid or BillStatus.Paid))
        {
            return Error.Rule("billing.bill_not_creditable", "Credit notes and write-offs apply to finalized bills only.");
        }

        var creditable = PatientAmount + DebitAmount - CreditAmount;
        return amount > creditable
            ? Error.Rule("billing.credit_exceeds", $"At most ₹{Money.FormatInr(Math.Max(creditable, 0m))} can be credited on this bill.")
            : Result.Success();
    }

    public Result ApplyCredit(decimal amount)
    {
        var creditable = CanCredit(amount);
        if (creditable.IsFailure)
        {
            return creditable;
        }

        CreditAmount += amount;
        UpdateBalances();
        return Result.Success();
    }

    /// <summary>
    /// Adds a debit note's amount (GST included) to what the patient or the payer owes on a finalized bill: a paid bill
    /// owes again.
    /// </summary>
    public Result ApplyDebit(decimal amount, bool toPayer)
    {
        if (amount <= 0)
        {
            return Error.Rule("billing.amount_invalid", "Enter an amount greater than zero.");
        }

        if (Status is not (BillStatus.Finalized or BillStatus.PartiallyPaid or BillStatus.Paid))
        {
            return Error.Rule("billing.bill_not_debitable", "Debit notes apply to finalized bills that are not cancelled.");
        }

        if (toPayer && !HasPayer)
        {
            return Error.Rule("billing.no_payer", "This bill has no payer to raise a debit note to.");
        }

        if (toPayer)
        {
            PayerDebitAmount += amount;
        }
        else
        {
            DebitAmount += amount;
            UpdateBalances();
        }

        return Result.Success();
    }

    public Result ApplyRefund(decimal amount)
    {
        if (amount <= 0)
        {
            return Error.Rule("billing.amount_invalid", "Enter an amount greater than zero.");
        }

        if (amount > RefundableAmount)
        {
            return Error.Rule("billing.refund_exceeds", $"Only ₹{Money.FormatInr(RefundableAmount)} is refundable on this bill.");
        }

        RefundedAmount += amount;
        UpdateBalances();
        return Result.Success();
    }

    /// <summary>
    /// Money recorded on the bill that never arrived (a receipt reversal): the bill owes it again, or a cancelled bill
    /// has that much less to refund. Only money the bill still holds can be taken back: a refund paid out of it must be
    /// recorded as not paid out first, if it was not paid. Leaving Paid raises <see cref="BillPaymentReversed"/>.
    /// </summary>
    public Result ReversePayment(decimal amount)
    {
        var reversible = CanReversePayment(amount);
        if (reversible.IsFailure)
        {
            return reversible;
        }

        var wasPaid = Status == BillStatus.Paid;
        PaidAmount -= amount;
        UpdateBalances();
        if (wasPaid && Status != BillStatus.Paid)
        {
            Raise(new BillPaymentReversed(Id, FacilityId));
        }

        return Result.Success();
    }

    /// <summary>Whether <paramref name="amount"/> recorded as paid on the bill can be reversed (<see cref="ReversePayment"/>).</summary>
    public Result CanReversePayment(decimal amount)
    {
        if (amount <= 0)
        {
            return Error.Rule("billing.amount_invalid", "Enter an amount greater than zero.");
        }

        var held = PaidAmount - RefundedAmount;
        return amount > held
            ? Error.Rule(
                "billing.reversal_exceeds_held",
                $"Bill {BillNumber} holds ₹{Money.FormatInr(Math.Max(held, 0m))} of what was paid on it: ₹{Money.FormatInr(RefundedAmount)} was refunded. " +
                "If a refund was not paid out, record that first.")
            : Result.Success();
    }

    /// <summary>What the bill would owe, and have to refund, once <paramref name="amount"/> paid on it is reversed.</summary>
    public (decimal Due, decimal Refundable) BalancesAfterReversal(decimal amount) => Balances(PaidAmount - amount);

    /// <summary>A refund recorded as paid out from the bill was not paid: the bill holds that money again.</summary>
    public Result ReverseRefund(decimal amount)
    {
        if (amount <= 0 || amount > RefundedAmount)
        {
            return Error.Rule("billing.refund_reversal_exceeds", $"Bill {BillNumber} has ₹{Money.FormatInr(RefundedAmount)} of refunds recorded.");
        }

        RefundedAmount -= amount;
        UpdateBalances();
        return Result.Success();
    }

    /// <summary>
    /// Cancels a finalized bill; whatever the patient paid becomes refundable (BillCancelled is raised). Someone other
    /// than whoever finalized it cancels it, as with refunds and discounts: one person cannot bill, collect and undo.
    /// <para>
    /// A cancelled bill is reversed in full: Tally takes back its whole sale and GSTR-1 leaves it out. What was recorded
    /// against the bill since (a credit note or write-off, a debit note, an insurer's settlement or deduction) stays in
    /// the books and the returns, so such a bill is not cancelled (<see cref="AdjustedSinceFinalized"/>): it would be
    /// undone twice. A credit note takes back what remains instead, and what the payer would not pay is charged to the
    /// patient by a patient debit note.
    /// </para>
    /// </summary>
    public Result Cancel(string reason, Guid? userId, DateTimeOffset now)
    {
        if (Status == BillStatus.Draft)
        {
            return Error.Rule("billing.discard_draft", "Draft bills are discarded, not cancelled.");
        }

        if (Status is BillStatus.Cancelled or BillStatus.Refunded)
        {
            return Error.Rule("billing.bill_cancelled", "This bill is already cancelled.");
        }

        if (userId is not null && userId == FinalizedBy)
        {
            return Error.Rule("billing.cancel_own_bill", "You finalized this bill, so someone else must cancel it.");
        }

        if (AdjustedSinceFinalized() is { } adjusted)
        {
            return adjusted;
        }

        Status = BillStatus.Cancelled;
        CancelReason = reason;
        CancelledAt = now;
        CancelledBy = userId;
        UpdateBalances();
        Raise(new BillCancelled(Id, BillNumber ?? string.Empty, FacilityId, PatientId, NetAmount, reason, now));
        return Result.Success();
    }

    /// <summary>
    /// Why the bill can no longer be cancelled: what was recorded against it since it was finalized (a credit note or
    /// write-off, a debit note, an insurer's settlement or deduction; a rejected claim's unpaid balance is a deduction);
    /// <c>null</c> when nothing was. Payments are not among them: a cancellation makes them refundable.
    /// </summary>
    public Error? AdjustedSinceFinalized()
    {
        var recorded = new List<string>();
        if (CreditAmount > 0)
        {
            recorded.Add($"credit notes or write-offs of ₹{Money.FormatInr(CreditAmount)}");
        }

        if (DebitAmount + PayerDebitAmount > 0)
        {
            recorded.Add($"debit notes of ₹{Money.FormatInr(DebitAmount + PayerDebitAmount)}");
        }

        if (PayerSettledAmount > 0)
        {
            recorded.Add($"the payer's settlement of ₹{Money.FormatInr(PayerSettledAmount)}");
        }

        if (PayerDisallowedAmount > 0)
        {
            recorded.Add($"₹{Money.FormatInr(PayerDisallowedAmount)} the payer will not pay");
        }

        if (recorded.Count == 0)
        {
            return null;
        }

        var what = recorded.Count == 1 ? recorded[0] : string.Join(", ", recorded[..^1]) + " and " + recorded[^1];
        var recover = PayerDisallowedAmount > 0
            ? " To recover from the patient a share the payer would not pay (a rejected claim's, say), take it off the payer's invoice with a payer credit note and charge it to the patient with a patient debit note."
            : string.Empty;
        return Error.Rule("billing.bill_adjusted",
            $"Bill {BillNumber} has {what} recorded against it, and cancelling it would reverse the whole bill again in the books and the GST returns. " +
            $"Issue a credit note for what remains instead.{recover}");
    }

    /// <summary>
    /// Takes <paramref name="amount"/> off what the payer owes, for its share of a return credited on the bill
    /// (<see cref="ReturnCredits"/>): the payer no longer pays for what came back. It counts with what the payer will not
    /// pay (<see cref="PayerDisallowedAmount"/>), so the payer's outstanding, its claim and the receivables fall with it.
    /// </summary>
    public Result ApplyPayerCredit(decimal amount)
    {
        if (amount <= 0)
        {
            return Error.Rule("billing.amount_invalid", "Enter an amount greater than zero.");
        }

        if (Status is not (BillStatus.Finalized or BillStatus.PartiallyPaid or BillStatus.Paid))
        {
            return Error.Rule("billing.bill_not_creditable", "Credit notes apply to finalized bills only.");
        }

        if (!HasPayer)
        {
            return Error.Rule("billing.no_payer", "This bill has no payer to credit.");
        }

        if (amount > PayerOutstanding)
        {
            return Error.Rule("billing.payer_credit_exceeds_owed",
                $"The payer owes ₹{Money.FormatInr(PayerOutstanding)} on bill {BillNumber}, less than its ₹{Money.FormatInr(amount)} share of what came back. " +
                "Its claim was settled already: what it overpaid is taken up with it through the claim desk.");
        }

        PayerDisallowedAmount += amount;
        return Result.Success();
    }

    /// <summary>Insurer/TPA/corporate settlement against the payer share (disallowed = deductions written off).</summary>
    public Result ApplyPayerSettlement(decimal settled, decimal disallowed)
    {
        if (settled < 0 || disallowed < 0 || settled + disallowed <= 0)
        {
            return Error.Rule("billing.amount_invalid", "Enter the settled and disallowed amounts.");
        }

        if (settled + disallowed > PayerOutstanding)
        {
            return Error.Rule("billing.payer_settlement_exceeds", $"The payer owes ₹{Money.FormatInr(PayerOutstanding)} on this bill.");
        }

        PayerSettledAmount += settled;
        PayerDisallowedAmount += disallowed;
        return Result.Success();
    }

    private (decimal Due, decimal Refundable) Balances(decimal paid)
    {
        var cancelled = Status is BillStatus.Cancelled or BillStatus.Refunded;
        var owed = cancelled ? 0m : PatientAmount + DebitAmount - CreditAmount;
        var balance = owed - (paid - RefundedAmount);
        return (Math.Max(balance, 0m), Math.Max(-balance, 0m));
    }

    /// <summary>
    /// Works out what is due and refundable, and the status. Any move to Paid raises <see cref="BillPaid"/>, whatever
    /// settled the patient's share: a payment, an advance adjusted, the payer's cover at finalization, a credit note or a
    /// write-off clearing the balance. A bill that owes again and is settled again raises it again.
    /// </summary>
    private void UpdateBalances()
    {
        var wasPaid = Status == BillStatus.Paid;
        var netPaid = PaidAmount - RefundedAmount;
        (DueAmount, RefundableAmount) = Balances(PaidAmount);

        Status = Status switch
        {
            BillStatus.Draft => BillStatus.Draft,
            BillStatus.Cancelled or BillStatus.Refunded => PaidAmount > 0 && netPaid <= 0 ? BillStatus.Refunded : BillStatus.Cancelled,
            _ => DueAmount == 0 ? BillStatus.Paid : netPaid > 0 ? BillStatus.PartiallyPaid : BillStatus.Finalized,
        };

        if (!wasPaid && Status == BillStatus.Paid)
        {
            Raise(new BillPaid(Id, FacilityId));
        }
    }

    private static Error NotDraft() => Error.Rule("billing.bill_not_draft", "Only draft bills can be changed.");
}

/// <summary>A service on a bill; a copy of the charge plus the discount, package and tax split computed for the bill.</summary>
public sealed class BillLine : Entity
{
    public Guid BillId { get; set; }
    public Guid ChargeId { get; set; }
    public Guid ServiceItemId { get; set; }
    public string ServiceCode { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public ServiceCategory Category { get; set; }

    /// <summary>Services Accounting Code printed on GST invoices.</summary>
    public string? SacCode { get; set; }

    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal GrossAmount { get; set; }

    /// <summary>Part of the line absorbed by the admission's package (package vs actuals).</summary>
    public decimal PackageCoveredAmount { get; set; }

    public decimal TariffDiscountPercent { get; set; }
    public decimal TariffDiscountAmount { get; set; }
    public decimal LineDiscountAmount { get; set; }
    public decimal BillDiscountShare { get; set; }
    public decimal TaxRate { get; set; }
    public decimal TaxableAmount { get; set; }
    public decimal CgstAmount { get; set; }
    public decimal SgstAmount { get; set; }
    public decimal IgstAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal NetAmount { get; set; }
    public bool IsDiscountAllowed { get; set; }

    /// <summary>False for items the payer never pays for (IRDAI non-payables such as consumables).</summary>
    public bool IsPayerPayable { get; set; } = true;

    /// <summary>For an implant or another device, what the bill prints of it (NPPA): brand, maker, batch, specification, MRP.</summary>
    public DeviceDetails? Device { get; set; }

    /// <summary>
    /// The registration that supplied the line when it is not the hospital's own (<see cref="Charge.SupplierGstin"/>): the
    /// pharmacy's GSTIN for medicines its IP pharmacy issued under its own registration. The bill collects it for the
    /// pharmacy: it is in none of the hospital's GST returns and, in the accounts, is owed to the pharmacy.
    /// </summary>
    public string? SupplierGstin { get; set; }

    public Guid? PractitionerId { get; set; }
    public Guid? DepartmentId { get; set; }
    public DateTimeOffset ServiceDate { get; set; }
    public int SortOrder { get; set; }

    /// <summary>Value staff discounts are measured against on this line.</summary>
    public decimal DiscountableAmount => IsDiscountAllowed ? Math.Max(GrossAmount - PackageCoveredAmount - TariffDiscountAmount, 0m) : 0m;

    public static BillLine From(Guid billId, Charge charge, bool isPayerPayable, string? sacCode, int sortOrder) => new()
    {
        BillId = billId,
        ChargeId = charge.Id,
        ServiceItemId = charge.ServiceItemId,
        ServiceCode = charge.ServiceCode,
        Description = charge.Description,
        Category = charge.Category,
        SacCode = sacCode,
        Quantity = charge.Quantity,
        UnitPrice = charge.UnitPrice,
        GrossAmount = charge.GrossAmount,
        TariffDiscountPercent = charge.DiscountPercent,
        TariffDiscountAmount = charge.DiscountAmount,
        TaxRate = charge.TaxRate,
        IsDiscountAllowed = charge.IsDiscountAllowed,
        IsPayerPayable = isPayerPayable,
        Device = charge.Device,
        SupplierGstin = charge.SupplierGstin,
        PractitionerId = charge.PractitionerId,
        DepartmentId = charge.DepartmentId,
        ServiceDate = charge.ServiceDate,
        SortOrder = sortOrder,
        NetAmount = charge.NetAmount,
    };

    public BillLineInput ToInput() =>
        new(GrossAmount, PackageCoveredAmount, TariffDiscountPercent, LineDiscountAmount, IsDiscountAllowed, TaxRate, IsPayerPayable);

    /// <summary>The line's share of the bill's totals; on an inter-state supply the whole GST is IGST.</summary>
    public void Apply(BillLineResult result, bool interState = false)
    {
        TariffDiscountAmount = result.TariffDiscount;
        LineDiscountAmount = result.LineDiscount;
        BillDiscountShare = result.BillDiscountShare;
        TaxableAmount = result.Taxable;
        CgstAmount = interState ? 0m : result.Cgst;
        SgstAmount = interState ? 0m : result.Sgst;
        IgstAmount = interState ? result.Cgst + result.Sgst : 0m;
        TaxAmount = result.Tax;
        NetAmount = result.Net;
    }
}
