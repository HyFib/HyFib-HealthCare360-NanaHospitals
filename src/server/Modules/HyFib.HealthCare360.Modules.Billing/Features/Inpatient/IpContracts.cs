using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;

namespace HyFib.HealthCare360.Modules.Billing.Features.Inpatient;

public sealed record IpAccountListItem(
    Guid Id,
    Guid AdmissionId,
    string AdmissionNumber,
    Guid PatientId,
    string? Uhid,
    string? PatientName,
    PayerType PayerType,
    string? PayerName,
    IpAccountStatus Status,
    DateTimeOffset AdmittedAt,
    DateTimeOffset? DischargedAt,
    decimal EstimatedAmount,
    decimal DepositBalance,
    bool HasPackage,
    decimal? SurgeryEstimate,
    uint Version);

/// <param name="PendingPlan">The payer and plan asked for the stay, waiting for a second person.</param>
/// <param name="DischargeApprovedDues">
/// The dues management's standing approval to discharge with dues was given for: it covers the dues up to this much
/// (null with no approval, or one recorded before the amount was kept).
/// </param>
/// <param name="PendingPackage">The package asked for the stay, waiting for a second person.</param>
public sealed record IpAccountDetail(
    Guid Id,
    Guid AdmissionId,
    string AdmissionNumber,
    Guid PatientId,
    string? Uhid,
    string? PatientName,
    Guid VisitId,
    PayerType PayerType,
    Guid? PayerId,
    string? PayerName,
    Guid? TariffPlanId,
    string? TariffPlanName,
    Guid? PolicyId,
    Guid? AttendingPractitionerId,
    string? AttendingPractitionerName,
    Guid? BedServiceItemId,
    string? BedServiceCode,
    DateTimeOffset AdmittedAt,
    DateTimeOffset? DischargeInitiatedAt,
    DateTimeOffset? DischargedAt,
    IpAccountStatus Status,
    decimal EstimatedAmount,
    decimal DepositReceived,
    decimal DepositAdjusted,
    decimal DepositRefunded,
    decimal DepositBalance,
    Guid? PackageId,
    string? PackageName,
    bool DischargeWithDuesApproved,
    string? DischargeApprovalReason,
    string? Notes,
    uint Version,
    string? FreeTreatmentReason = null,
    Guid? PayerPlanId = null,
    PendingStayPlan? PendingPlan = null,
    decimal? DischargeApprovedDues = null,
    PendingStayPackage? PendingPackage = null,
    decimal? SurgeryEstimate = null);

/// <summary>
/// Changes the payer/tariff of an admission (for example cash converted to cashless mid-stay). With
/// <paramref name="RepriceUnbilledCharges"/> the unbilled services are re-priced on the new tariff. No
/// <paramref name="TariffPlanId"/> means the payer's plan; another plan than the payer's waits for a second person, and
/// <paramref name="Reason"/> is for them.
/// </summary>
public sealed record UpdateIpAccountRequest(
    decimal EstimatedAmount,
    PayerType PayerType,
    Guid? PayerId,
    Guid? TariffPlanId,
    Guid? PolicyId,
    bool RepriceUnbilledCharges,
    string? Notes,
    uint Version,
    string? Reason = null);

/// <summary>The approximate cost of the surgery the family was told, for the stay's advance receipts; none or zero removes it.</summary>
public sealed record SurgeryEstimateRequest(decimal? Amount, uint Version);

public sealed class SurgeryEstimateRequestValidator : AbstractValidator<SurgeryEstimateRequest>
{
    public SurgeryEstimateRequestValidator() =>
        RuleFor(x => x.Amount!.Value).NonNegativeAmount().When(x => x.Amount is not null).OverridePropertyName("amount");
}

/// <remarks><c>Reason</c> goes with the approval request a package choice raises; the approver reads it.</remarks>
public sealed record AssignPackageRequest(Guid? PackageId, uint Version, string? Reason = null);

public sealed class AssignPackageRequestValidator : AbstractValidator<AssignPackageRequest>
{
    public AssignPackageRequestValidator()
    {
        RuleFor(x => x.PackageId).OptionalId();
        RuleFor(x => x.Version).SeenVersion();
        RuleFor(x => x.Reason).SafeText(300);
    }
}

public sealed record RunningBillCategory(ServiceCategory Category, int Items, decimal Gross, decimal Discount, decimal Tax, decimal Net);

public sealed record RunningBillDay(DateOnly Date, int Items, decimal Net);

public sealed record RunningBillLine(
    Guid ChargeId,
    DateTimeOffset ServiceDate,
    string ServiceCode,
    string Description,
    ServiceCategory Category,
    decimal Quantity,
    decimal UnitPrice,
    decimal NetAmount,
    ChargeStatus Status,
    Guid? BillId,
    string? PractitionerName,
    bool IsReturn,
    DeviceDetails? Device = null,
    bool CancelNeedsApproval = false,
    DateTimeOffset? CancellationAskedAt = null,
    BillHead Head = BillHead.General);

public sealed record PackageLineStatus(Guid ChargeId, string ServiceCode, string Description, decimal Gross, decimal Covered, decimal Excess);

/// <summary>Package vs actuals: what the package absorbs, the excess billed separately and the hospital's gain/loss.</summary>
public sealed record PackageStatus(
    Guid PackageId,
    string Code,
    string Name,
    decimal PackagePrice,
    decimal Actuals,
    decimal Covered,
    decimal Excess,
    decimal Variance,
    IReadOnlyList<PackageLineStatus> Lines);

/// <param name="Note">What the desk should know of the approval: one under another policy of the patient with the payer than the stay's.</param>
public sealed record InsuranceEstimate(Guid? PayerId, string? PayerName, decimal? CoverageLimit, decimal CoPayPercent, decimal PayerShare, decimal PatientShare, string? Note = null);

/// <summary>The IP running bill (IPB-02): every service so far by category and by day, with deposits and estimates.</summary>
/// <param name="PharmacyCredits">
/// The pharmacy counter's credit bills of the stay still owed: in none of the amounts here, which are the hospital's.
/// </param>
public sealed record RunningBill(
    Guid IpAccountId,
    string AdmissionNumber,
    IpAccountStatus Status,
    IReadOnlyList<RunningBillCategory> ByCategory,
    IReadOnlyList<RunningBillDay> ByDate,
    IReadOnlyList<RunningBillLine> Lines,
    decimal GrossTotal,
    decimal DiscountTotal,
    decimal TaxTotal,
    decimal NetTotal,
    decimal UnbilledNet,
    decimal BilledNet,
    decimal EstimatedPatientPayable,
    decimal PaidOnBills,
    decimal DepositBalance,
    decimal EstimatedBalance,
    decimal EstimatedAmount,
    PackageStatus? Package,
    InsuranceEstimate? Insurance,
    decimal ReturnsNet,
    string? FreeTreatmentReason = null,
    IReadOnlyList<CounterCreditBill>? PharmacyCredits = null);

public sealed record CreateInterimBillRequest(DateOnly? UpTo);

/// <summary>An interim bill covers services already given: up to today at the latest (the hospital's day).</summary>
public sealed class CreateInterimBillRequestValidator : AbstractValidator<CreateInterimBillRequest>
{
    public CreateInterimBillRequestValidator(TimeProvider time) =>
        RuleFor(x => x.UpTo).LessThanOrEqualTo(_ => BillingTime.Today(time)).WithMessage("Bill up to today or an earlier day.");
}

/// <summary>
/// A final settlement: the final bill it followed (none for a stay whose interim bills took every service, or with no
/// services), the advance adjusted against the open bills, what is still due, and the refund requested of what is left.
/// </summary>
public sealed record SettlementResult(Guid? FinalBillId, decimal AdvanceAdjusted, decimal RemainingDue, Guid? RefundId, decimal RefundRequested);

/// <summary>
/// Management's approval to discharge with dues, made on the account as it was read (<see cref="Version"/>): a discharge
/// revoked since then withdrew any approval, and an approval from the screen as it was then is refused (REL-04).
/// </summary>
public sealed record ApproveDischargeWithDuesRequest(string Reason, uint Version);

/// <param name="ReturnsToCreditCount">
/// Returns that came back after a final bill a payer or a package shared, waiting to be credited on it
/// (<paramref name="FinalBillId"/>) rather than billed; they hold nothing up.
/// </param>
/// <param name="DischargeWithDuesApproved">
/// Management's approval to discharge with dues stands and covers what the stay owes now. One given for less than the stay
/// has come to owe (a receipt reversed, a part-paid bill cancelled since) does not: the stay is not cleared, and the
/// approval may be given again for the dues as they are.
/// </param>
/// <param name="ReturnsToCreditCount">
/// Returns that came back after a final bill a payer or a package shared, waiting to be credited on it
/// (<paramref name="FinalBillId"/>) rather than billed; they hold nothing up.
/// </param>
/// <param name="ReturnsToCreditAmount">What those returns came to as charged, GST included.</param>
/// <param name="FinalBillId">The stay's finalized final bill, if it has one.</param>
/// <param name="DischargeApprovedDues">The dues the standing approval to discharge with dues was given for, if one stands.</param>
public sealed record ClearanceDto(
    bool Cleared,
    decimal Outstanding,
    string? Reason,
    int UnbilledCount,
    decimal UnbilledAmount,
    bool HasFinalBill,
    decimal PatientDue,
    decimal DepositBalance,
    bool DischargeWithDuesApproved,
    bool BilledOnInterimBills,
    int ReturnsToCreditCount = 0,
    decimal ReturnsToCreditAmount = 0m,
    Guid? FinalBillId = null,
    decimal? DischargeApprovedDues = null);

public sealed class UpdateIpAccountRequestValidator : AbstractValidator<UpdateIpAccountRequest>
{
    public UpdateIpAccountRequestValidator()
    {
        RuleFor(x => x.EstimatedAmount).NonNegativeAmount();
        RuleFor(x => x.PayerType).IsInEnum();
        RuleFor(x => x.PayerId).NotNull()
            .When(x => x.PayerType is PayerType.Insurance or PayerType.Corporate or PayerType.GovernmentScheme)
            .WithMessage("Choose the insurer, corporate or scheme.");
        RuleFor(x => x.Notes).SafeText(1000);
        RuleFor(x => x.Reason).SafeText(500);
    }
}

public sealed class ApproveDischargeWithDuesRequestValidator : AbstractValidator<ApproveDischargeWithDuesRequest>
{
    public ApproveDischargeWithDuesRequestValidator()
    {
        RuleFor(x => x.Reason).Reason();
        RuleFor(x => x.Version).SeenVersion();
    }
}
