using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;

namespace HyFib.HealthCare360.Modules.Billing.Features.Inpatient;

/// <summary>Records the provisional bill of a stay as sent to its payer now, for <paramref name="Purpose"/>.</summary>
public sealed record RecordProvisionalBillRequest(ProvisionalBillPurpose Purpose);

public sealed class RecordProvisionalBillRequestValidator : AbstractValidator<RecordProvisionalBillRequest>
{
    public RecordProvisionalBillRequestValidator() => RuleFor(x => x.Purpose).IsInEnum();
}

/// <summary>
/// A stay's provisional bill as it prints (blocks 1 to 11 of section 4 of docs/design/insurance-claim-documents.md): the
/// final bill's lines and totals as they would be at <see cref="AsAt"/>, each line under its claim head, with the payer's
/// approvals so far and the earlier provisional bills sent. <see cref="Number"/> is null on a preview; <see cref="Sequence"/>
/// is then the number it would take.
/// </summary>
/// <param name="HfrId">The facility's Health Facility Registry id, printed in the header.</param>
/// <param name="PreparedBy">Who prepared it: the user who previewed or recorded it.</param>
public sealed record ProvisionalBillDto(
    Guid IpAccountId,
    Guid AdmissionId,
    Guid FacilityId,
    string? HfrId,
    string? Number,
    int Sequence,
    ProvisionalBillPurpose Purpose,
    DateTimeOffset AsAt,
    ProvisionalPatient Patient,
    ProvisionalStay Stay,
    ProvisionalCover Cover,
    IReadOnlyList<ProvisionalLine> Lines,
    IReadOnlyList<ProvisionalHead> Heads,
    ProvisionalTotals Totals,
    ProvisionalPatientShare PatientShare,
    BillPackageSummary? Package,
    IReadOnlyList<ProvisionalBillSummary> Earlier,
    string? PreparedBy);

public sealed record ProvisionalPatient(Guid Id, string? Uhid, string? Name, string? Age, Gender? Gender);

/// <summary>
/// The stay as the provisional bill states it. <see cref="Diagnoses"/> and <see cref="Procedures"/> are the medical records
/// department's verified coding (<see cref="CodingVerifiedAt"/>) when there is one; before that, the diagnosis is the
/// pre-auth's (<see cref="PreAuthDiagnosis"/>, as the insurance desk wrote it) and the procedures the pre-auth's.
/// </summary>
/// <param name="ExpectedDischarge">The admission date plus the pre-auth's expected stay, when the pre-auth gave one.</param>
public sealed record ProvisionalStay(
    string AdmissionNumber,
    DateTimeOffset AdmittedAt,
    StayAdmissionKind? AdmissionKind,
    DateTimeOffset? DischargeAdvisedAt,
    DateOnly? ExpectedDischarge,
    IReadOnlyList<StayBedPeriod> Beds,
    StayDays? Days,
    string? Consultant,
    IReadOnlyList<CodedEntry> Diagnoses,
    IReadOnlyList<CodedEntry> Procedures,
    DateTimeOffset? CodingVerifiedAt,
    string? PreAuthDiagnosis);

/// <summary>The payer, the policy (its number masked) and the pre-auth the stay is billed under.</summary>
/// <param name="SumInsured">The policy's sum insured; null when it records none (the policy form saves 0 then).</param>
public sealed record ProvisionalCover(
    Guid PayerId,
    PayerType PayerType,
    string? Payer,
    string? Tpa,
    string? PolicyNumber,
    string? MemberId,
    decimal? SumInsured,
    decimal CoPayPercent,
    string? TariffPlan,
    ProvisionalPreAuth? PreAuth);

/// <summary>
/// The pre-auth: what was asked and approved, and each enhancement. <see cref="ApprovedSoFar"/> is the amount the final bill
/// caps the payer at (D): the final approval once given, else the approval and the enhancements approved; nothing while the
/// pre-auth is not approved.
/// </summary>
public sealed record ProvisionalPreAuth(
    Guid Id,
    string Number,
    PreAuthStatus Status,
    decimal RequestedAmount,
    DateTimeOffset? SubmittedAt,
    decimal ApprovedAmount,
    DateTimeOffset? ApprovedAt,
    string? ApprovalReference,
    IReadOnlyList<ProvisionalEnhancement> Enhancements,
    decimal? FinalApprovedAmount,
    DateTimeOffset? FinalApprovedAt,
    decimal ApprovedSoFar);

public sealed record ProvisionalEnhancement(
    decimal RequestedAmount, DateTimeOffset RequestedAt, EnhancementStatus Status, decimal ApprovedAmount, DateTimeOffset? RespondedAt, string? Reference);

/// <summary>
/// A line of the stay's final bill as it would be now, under its claim head; when the payer's non-payable rules exclude it,
/// why (the rule's note).
/// </summary>
public sealed record ProvisionalLine(BillLineDto Line, ClaimHead Head, string? NonPayableReason);

/// <summary>
/// A head of the cashless request form with its lines' amounts: <see cref="Charges"/> before discounts and package cover,
/// <see cref="Discount"/> (package cover, tariff, line and bill discounts), <see cref="Tax"/>, <see cref="Net"/>, of which
/// <see cref="NonPayable"/>, and <see cref="Presented"/> to the insurer.
/// </summary>
public sealed record ProvisionalHead(
    ClaimHead Head, string Name, string RoomPricing, decimal Charges, decimal Discount, decimal Tax, decimal Net, decimal NonPayable, decimal Presented);

/// <summary>
/// The final bill's totals as staged now, and the provisional bill's: <see cref="NetCharges"/> (A, the lines' net, before the
/// patient's share is rounded), <see cref="NonPayable"/> (B), <see cref="Presented"/> (C = A − B), <see cref="ApprovedSoFar"/>
/// (D) and <see cref="FurtherRequested"/> (E = C − D, never below nothing). A equals the final bill's net less its round-off,
/// and B its non-payable amount.
/// </summary>
public sealed record ProvisionalTotals(
    decimal GrossAmount,
    decimal PackageCoveredAmount,
    decimal TariffDiscountAmount,
    decimal LineDiscountAmount,
    decimal BillDiscountAmount,
    decimal TaxAmount,
    decimal RoundOffAmount,
    decimal FreeTreatmentAmount,
    decimal NetAmount,
    decimal PayerAmount,
    decimal PatientAmount,
    decimal CoPayAmount,
    decimal NonPayableAmount,
    decimal NetCharges,
    decimal NonPayable,
    decimal Presented,
    decimal ApprovedSoFar,
    decimal FurtherRequested);

/// <summary>
/// The estimate of what the family pays, if the insurer approves what is presented: the non-payable items (B) and the co-pay
/// on what is presented (C), less the deposit held. The room-rent proportionate deduction is not estimated: the policy's room
/// and ICU eligibility is not recorded (gap G3).
/// </summary>
public sealed record ProvisionalPatientShare(decimal NonPayable, decimal CoPayPercent, decimal CoPay, decimal Estimated, decimal DepositHeld, decimal Balance);

/// <summary>A provisional bill recorded as sent: its number, purpose, time, totals A to E and the PDF kept.</summary>
public sealed record ProvisionalBillSummary(
    Guid Id,
    string Number,
    int Sequence,
    ProvisionalBillPurpose Purpose,
    DateTimeOffset AsAt,
    decimal NetCharges,
    decimal NonPayable,
    decimal Presented,
    decimal ApprovedSoFar,
    decimal FurtherRequested,
    Guid FileId,
    string FileName,
    Guid? RecordedBy);
