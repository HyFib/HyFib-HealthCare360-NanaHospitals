namespace HyFib.HealthCare360.Modules.Billing.Domain;

public enum IpAccountStatus
{
    Open = 0,
    DischargeInitiated,
    Discharged,

    /// <summary>Discharged and fully settled.</summary>
    Closed,

    /// <summary>The admission was cancelled (made in error); any advance still held must be refunded.</summary>
    Cancelled,
}

/// <summary>
/// The in-patient billing account (IPB-01..08), opened automatically when a patient is admitted. It fixes the tariff
/// and payer for the stay, tracks the advance (deposit) balance and the current bed class used for room-category
/// pricing, and carries the package and any management approval to discharge with dues.
/// </summary>
public sealed class IpAccount : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid AdmissionId { get; set; }
    public string AdmissionNumber { get; set; } = string.Empty;
    public Guid PatientId { get; set; }
    public Guid VisitId { get; set; }
    public PayerType PayerType { get; set; }
    public Guid? PayerId { get; set; }
    public Guid? TariffPlanId { get; set; }
    public Guid? PolicyId { get; set; }
    public Guid? AttendingPractitionerId { get; set; }
    public Guid? WardId { get; set; }
    public Guid? BedId { get; set; }

    /// <summary>Service item of the current bed (BED-GEN, BED-PVT…): selects the tariff's bed-class multiplier.</summary>
    public Guid? BedServiceItemId { get; set; }

    public DateTimeOffset AdmittedAt { get; set; }
    public DateTimeOffset? DischargeInitiatedAt { get; set; }
    public DateTimeOffset? DischargedAt { get; set; }
    public string? DischargeType { get; set; }
    public IpAccountStatus Status { get; set; }

    /// <summary>Cost estimate given to the patient/insurer at admission.</summary>
    public decimal EstimatedAmount { get; set; }

    /// <summary>
    /// The approximate cost of the surgery the family was told, printed on the stay's advance receipts with what they have
    /// paid so far (Nana Hospitals, 22 Dec 2026). None when no surgery was estimated.
    /// </summary>
    public decimal? SurgeryEstimate { get; private set; }

    public decimal DepositReceived { get; set; }
    public decimal DepositAdjusted { get; set; }
    public decimal DepositRefunded { get; set; }
    public Guid? PackageId { get; set; }
    public DateTimeOffset? PackageAssignedAt { get; set; }
    public bool DischargeWithDuesApproved { get; set; }
    public Guid? DischargeApprovedBy { get; set; }
    public string? DischargeApprovalReason { get; set; }
    public DateTimeOffset? DischargeApprovedAt { get; set; }

    /// <summary>
    /// What the stay owed when management approved discharging it with dues (its unbilled services and the patient's due on
    /// its bills): the approval covers the dues up to this much. Null for an approval recorded before the amount was kept.
    /// </summary>
    public decimal? DischargeApprovedDues { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public string? CancelReason { get; set; }
    public string? Notes { get; set; }

    public decimal DepositBalance => DepositReceived - DepositAdjusted - DepositRefunded;

    /// <summary>Sets the surgery estimate; none or zero removes it.</summary>
    public void EstimateSurgery(decimal? amount) => SurgeryEstimate = amount > 0 ? Money.Round(amount.Value) : null;

    public bool IsActive => Status is IpAccountStatus.Open or IpAccountStatus.DischargeInitiated;

    public static IpAccount Open(PatientAdmitted admitted, Guid? payerId, Guid? tariffPlanId, Guid? policyId) => new()
    {
        FacilityId = admitted.FacilityId,
        AdmissionId = admitted.AdmissionId,
        AdmissionNumber = admitted.AdmissionNumber,
        PatientId = admitted.PatientId,
        VisitId = admitted.VisitId,
        PayerType = admitted.PayerType,
        PayerId = payerId,
        TariffPlanId = tariffPlanId,
        PolicyId = policyId,
        AttendingPractitionerId = admitted.AdmittingPractitionerId,
        WardId = admitted.WardId,
        BedId = admitted.BedId,
        BedServiceItemId = admitted.BedServiceItemId,
        AdmittedAt = admitted.AdmittedAt,
        Status = IpAccountStatus.Open,
    };

    public Result RecordDeposit(decimal amount)
    {
        if (amount <= 0)
        {
            return Error.Rule("billing.amount_invalid", "Enter an amount greater than zero.");
        }

        if (Status is IpAccountStatus.Closed or IpAccountStatus.Cancelled)
        {
            return Error.Rule("billing.ip_account_closed", "This in-patient account is closed.");
        }

        DepositReceived += amount;
        return Result.Success();
    }

    /// <summary>
    /// The admission was cancelled. The account stops accepting advances and packages; services other modules already
    /// charged stay billable (a final bill can still be prepared) and any advance is refunded through the normal flow.
    /// </summary>
    public void CancelAdmission(string reason, DateTimeOffset at)
    {
        if (Status is IpAccountStatus.Closed or IpAccountStatus.Cancelled)
        {
            return;
        }

        Status = IpAccountStatus.Cancelled;
        CancelledAt = at;
        CancelReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
    }

    public Result AdjustDeposit(decimal amount) => Consume(amount, adjust: true);

    public Result RefundDeposit(decimal amount) => Consume(amount, adjust: false);

    /// <summary>Puts an adjustment back into the advance (the bill it paid was cancelled, or the payment is undone).</summary>
    public void ReverseAdjustment(decimal amount) => DepositAdjusted = Math.Max(DepositAdjusted - Math.Max(amount, 0m), 0m);

    /// <summary>
    /// An advance received never arrived (a receipt reversal): the account holds that much less. Only an unused balance
    /// can go: the bills it paid are undone first, and a refund paid from it is recorded as not paid out first.
    /// </summary>
    public Result ReverseDeposit(decimal amount)
    {
        if (amount <= 0)
        {
            return Error.Rule("billing.amount_invalid", "Enter an amount greater than zero.");
        }

        if (amount > DepositBalance)
        {
            return Error.Rule(
                "billing.reversal_exceeds_held",
                $"The advance of admission {AdmissionNumber} holds ₹{Money.FormatInr(Math.Max(DepositBalance, 0m))}: ₹{Money.FormatInr(DepositRefunded)} of it was refunded. " +
                "If a refund was not paid out, record that first.");
        }

        DepositReceived -= amount;
        return Result.Success();
    }

    /// <summary>A refund recorded as paid out of the advance was not paid: the account holds that money again.</summary>
    public Result ReverseDepositRefund(decimal amount)
    {
        if (amount <= 0 || amount > DepositRefunded)
        {
            return Error.Rule("billing.refund_reversal_exceeds", $"The advance of admission {AdmissionNumber} has ₹{Money.FormatInr(DepositRefunded)} of refunds recorded.");
        }

        DepositRefunded -= amount;
        return Result.Success();
    }

    /// <summary>
    /// A settled account owes again, or holds money to refund again (a reversal): it is discharged, not closed, until it
    /// is settled again.
    /// </summary>
    public void ReopenSettlement()
    {
        if (Status == IpAccountStatus.Closed)
        {
            Status = IpAccountStatus.Discharged;
        }
    }

    public void MoveToBed(Guid? bedId, Guid? bedServiceItemId)
    {
        BedId = bedId ?? BedId;
        BedServiceItemId = bedServiceItemId ?? BedServiceItemId;
    }

    public void MarkDischargeInitiated(DateTimeOffset at)
    {
        if (Status == IpAccountStatus.Open)
        {
            Status = IpAccountStatus.DischargeInitiated;
        }

        DischargeInitiatedAt ??= at;
    }

    /// <summary>
    /// The discharge was revoked: the stay goes on, so the account is open again (and not settled while the patient is
    /// in a bed), and an approval to discharge with dues is withdrawn: it was given for that discharge, and the dues grow
    /// with the stay, so the next discharge needs one of its own. A discharged, closed or cancelled account is left as it
    /// is. True when an approval was withdrawn.
    /// </summary>
    public bool ReopenAfterRevokedDischarge()
    {
        if (Status != IpAccountStatus.DischargeInitiated)
        {
            return false;
        }

        Status = IpAccountStatus.Open;
        DischargeInitiatedAt = null;
        return WithdrawDischargeWithDues();
    }

    /// <summary>
    /// The stay's charges change in this unit of work (a service charged, cancelled, returned or priced again) while
    /// management's approval to discharge it with dues stands and the patient is admitted: the approval is checked against
    /// the dues once the unit of work has committed (<see cref="StayChargesChanged"/>), as the clearance counts them then, so
    /// a charge reversed and charged again for less, in either order, leaves it. Raised once a unit of work.
    /// </summary>
    public void ChargesChanged()
    {
        if (DischargeWithDuesApproved && IsActive && !DomainEvents.OfType<StayChargesChanged>().Any())
        {
            Raise(new StayChargesChanged(Id));
        }
    }

    /// <summary>
    /// Checks management's approval to discharge with dues against what the stay owes now (<paramref name="duesNow"/>, as the
    /// clearance counts it): it covers the dues it was given for (<see cref="DischargeApprovedDues"/>), and is withdrawn once
    /// they are exceeded, as a revoked discharge withdraws it, so the discharge waits for a new approval given for the dues as
    /// they are then. An approval recorded before its amount was kept covers any, as it did. Only while the patient is
    /// admitted: after, the approval has served its purpose. True when it was withdrawn.
    /// </summary>
    public bool RecheckDischargeWithDues(decimal duesNow) =>
        DischargeWithDuesApproved && IsActive && DischargeApprovedDues is { } covered && duesNow > covered && WithdrawDischargeWithDues();

    private bool WithdrawDischargeWithDues()
    {
        var withdrawn = DischargeWithDuesApproved;
        DischargeWithDuesApproved = false;
        DischargeApprovedBy = null;
        DischargeApprovalReason = null;
        DischargeApprovedAt = null;
        DischargeApprovedDues = null;
        return withdrawn;
    }

    public void MarkDischarged(DateTimeOffset at, string? dischargeType)
    {
        if (Status is not (IpAccountStatus.Closed or IpAccountStatus.Cancelled))
        {
            Status = IpAccountStatus.Discharged;
        }

        DischargedAt = at;
        DischargeType = dischargeType;
    }

    public void Close()
    {
        if (Status == IpAccountStatus.Discharged)
        {
            Status = IpAccountStatus.Closed;
        }
    }

    public Result AssignPackage(Guid? packageId, DateTimeOffset now)
    {
        if (!IsActive)
        {
            return Error.Rule("billing.ip_account_inactive", "Packages can be changed only while the patient is admitted.");
        }

        PackageId = packageId;
        PackageAssignedAt = packageId is null ? null : now;
        return Result.Success();
    }

    /// <summary>
    /// Management approval to discharge although dues remain (recorded against the approver), for the dues the stay has now
    /// (<paramref name="dues"/>): dues grown past them since withdraw it (<see cref="RecheckDischargeWithDues"/>), as a revoked
    /// discharge does.
    /// </summary>
    public Result ApproveDischargeWithDues(Guid approverId, string reason, decimal dues, DateTimeOffset now)
    {
        if (Status == IpAccountStatus.Closed)
        {
            return Error.Rule("billing.ip_account_closed", "This in-patient account is already closed.");
        }

        DischargeWithDuesApproved = true;
        DischargeApprovedBy = approverId;
        DischargeApprovalReason = reason.Trim();
        DischargeApprovedAt = now;
        DischargeApprovedDues = Money.Round(Math.Max(dues, 0m));
        return Result.Success();
    }

    private Result Consume(decimal amount, bool adjust)
    {
        if (amount <= 0)
        {
            return Error.Rule("billing.amount_invalid", "Enter an amount greater than zero.");
        }

        if (amount > DepositBalance)
        {
            return Error.Rule("billing.deposit_insufficient", $"The advance balance is ₹{Money.FormatInr(Math.Max(DepositBalance, 0m))}.");
        }

        if (adjust)
        {
            DepositAdjusted += amount;
        }
        else
        {
            DepositRefunded += amount;
        }

        return Result.Success();
    }
}

/// <summary>
/// The charges of a stay whose discharge with dues management approved changed in this unit of work: once it has committed,
/// billing checks the approval against the stay's dues as the clearance counts them (<see cref="IpAccount.RecheckDischargeWithDues"/>).
/// </summary>
public sealed record StayChargesChanged(Guid AccountId) : DomainEvent;

/// <summary>Billing position of one admission, as needed for discharge clearance.</summary>
/// <param name="UnbilledAmount">What the services not on a finalized bill come to, each at its own net amount.</param>
/// <param name="ReturnsToCreditCount">
/// Returns that came back after a final bill a payer or a package shared: they are credited on it, not billed, so they
/// are not among the unbilled services and hold nothing up.
/// </param>
/// <param name="ReturnsToCreditAmount">What those returns came to as charged, GST included (a positive amount).</param>
/// <param name="DischargeApprovedDues">
/// The dues management's approval to discharge with dues was given for (<see cref="IpAccount.DischargeApprovedDues"/>), while
/// the patient is admitted; null when none stands, once the patient has left (the approval has served its purpose), or for one
/// recorded before the amount was kept.
/// </param>
/// <param name="UnbilledOwed">
/// What the patient will owe for the services not on a finalized bill, as their bills will make the patient owe it: those a
/// draft bill holds at that draft's patient amount (its package cover and payer share applied), and the others at their own
/// net amounts, with the stay's package applied to them while no draft final bill has applied it: the services it covers
/// count as its price, once, never as both. Null where it is not worked out: the services at their own net amounts.
/// </param>
public sealed record AdmissionBillingPosition(
    int UnbilledCount,
    decimal UnbilledAmount,
    bool HasAnyCharges,
    bool HasFinalBill,
    decimal PatientDue,
    decimal DepositBalance,
    bool DischargeWithDuesApproved,
    int ReturnsToCreditCount = 0,
    decimal ReturnsToCreditAmount = 0m,
    decimal? DischargeApprovedDues = null,
    decimal? UnbilledOwed = null)
{
    /// <summary>
    /// Every service is on a finalized bill, and none of them is the final bill: a self-paying stay billed in parts whose
    /// interim bills took everything. It needs no final bill, which would hold nothing.
    /// </summary>
    public bool BilledOnInterimBills => HasAnyCharges && UnbilledCount == 0 && !HasFinalBill;

    /// <summary>
    /// What the stay owes as the clearance counts it, the one measure of its dues (the approval's amount, its re-check and
    /// the clearance alike): what the patient will owe for its services not on a finalized bill (<see cref="UnbilledOwed"/>),
    /// and the patient's due on its bills.
    /// </summary>
    public decimal Outstanding => Money.Round((UnbilledOwed ?? UnbilledAmount) + PatientDue);

    /// <summary>
    /// Management's approval to discharge with dues stands and covers what the stay owes: no more than the dues it was given
    /// for. Dues grown past them, by a service charged (which withdraws the approval once it has committed) or by anything else
    /// (a receipt reversed as not received, a part-paid bill cancelled), are not covered. An approval recorded before its
    /// amount was kept covers what the stay owes.
    /// </summary>
    public bool ApprovalCoversDues => DischargeWithDuesApproved && !(Outstanding > DischargeApprovedDues);
}

/// <summary>
/// Discharge billing clearance (IPB-07): every IP charge is on a finalized bill (the final bill, or the interim bills of a
/// self-paying stay billed in parts when they took everything) and the patient's share is settled (the payer share is
/// covered by the pre-authorisation, see the bill split) — or management approved a discharge with dues, for no less than
/// the stay owes. The outstanding amount tells the ward how much is still to be collected.
/// </summary>
public static class DischargeClearanceRules
{
    public static DischargeClearance Evaluate(AdmissionBillingPosition position)
    {
        var outstanding = position.Outstanding;
        if (position.ApprovalCoversDues)
        {
            return new DischargeClearance(true, outstanding, outstanding > 0 ? "Discharge with dues approved by management." : null);
        }

        // Approved for less than the stay owes now: the approval does not cover the rest, which waits for a new one.
        if (position.DischargeWithDuesApproved && position.DischargeApprovedDues is { } approved)
        {
            return new DischargeClearance(false, outstanding,
                $"Discharge with dues was approved for ₹{Money.FormatInr(approved)}; the stay owes ₹{Money.FormatInr(outstanding)} now. It needs a new approval.");
        }

        if (!position.HasAnyCharges)
        {
            return new DischargeClearance(true, 0m, null);
        }

        if (position.UnbilledCount > 0)
        {
            return new DischargeClearance(false, outstanding,
                $"{position.UnbilledCount} service(s) worth ₹{Money.FormatInr(position.UnbilledAmount)} are not on a finalized bill yet.");
        }

        if (position.PatientDue > 0)
        {
            var advance = position.DepositBalance > 0 ? $" An advance of ₹{Money.FormatInr(position.DepositBalance)} can be adjusted." : string.Empty;
            return new DischargeClearance(false, outstanding, $"₹{Money.FormatInr(position.PatientDue)} is due from the patient.{advance}");
        }

        // Returns waiting to be credited on the final bill owe the patient nothing more: billing credits them there.
        return new DischargeClearance(true, 0m, position.ReturnsToCreditCount > 0
            ? position.ReturnsToCreditCount == 1
                ? $"A return worth ₹{Money.FormatInr(position.ReturnsToCreditAmount)} waits to be credited on the final bill."
                : $"{position.ReturnsToCreditCount} returns worth ₹{Money.FormatInr(position.ReturnsToCreditAmount)} wait to be credited on the final bill."
            : null);
    }
}
