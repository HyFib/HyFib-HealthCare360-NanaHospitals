using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Services;

namespace HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;

public sealed record PharmacyDocumentCreated(Guid Id, string Number);

public sealed record WardIndentLineInput(Guid ItemId, decimal Quantity, string? Remarks);

/// <param name="AdmissionId">The patient's current admission (the IP account the medicines are charged to).</param>
public sealed record RaiseWardIndentRequest(
    Guid PatientId,
    Guid AdmissionId,
    Guid? VisitId,
    string? WardName,
    string? BedLabel,
    IndentUrgency Urgency,
    Guid? PrescriptionId,
    string? Remarks,
    IReadOnlyList<WardIndentLineInput> Lines);

public sealed record WardIndentListItem(
    Guid Id,
    string Number,
    Guid PatientId,
    string PatientName,
    string Uhid,
    Guid AdmissionId,
    string? WardName,
    string? BedLabel,
    IndentUrgency Urgency,
    WardIndentStatus Status,
    DateTimeOffset RaisedAt,
    string? RaisedBy,
    int LineCount);

/// <param name="MinimumShelfLifeDays">
/// How many days a batch issued for the line must last: an issue against an indent supplies the doses due now, so to the end
/// of tomorrow (<see cref="InpatientPharmacyService.WardMinShelfLifeDays"/>).
/// </param>
public sealed record WardIndentLineDto(
    Guid Id,
    Guid ItemId,
    string ItemName,
    decimal RequestedQuantity,
    decimal IssuedQuantity,
    decimal RemainingQuantity,
    string? Remarks,
    decimal? Available,
    int MinimumShelfLifeDays = 1);

public sealed record WardIndentDetail(
    Guid Id,
    string Number,
    PatientSummary Patient,
    Guid AdmissionId,
    Guid? VisitId,
    string? WardName,
    string? BedLabel,
    IndentUrgency Urgency,
    WardIndentStatus Status,
    DateTimeOffset RaisedAt,
    string? RaisedBy,
    Guid? PrescriptionId,
    string? Remarks,
    string? CancelReason,
    IReadOnlyList<WardIndentLineDto> Lines,
    uint Version);

/// <param name="WardIndentLineId">Line of the ward indent being served (when issuing against an indent).</param>
/// <param name="QueueLineId">Line of the in-patient prescription being served (when issuing against the IP queue).</param>
/// <param name="FormOverrideReason">
/// The pharmacist's clinical reason (at least 10 characters) for issuing a substitute of another dosage form or release than
/// the one prescribed, or one whose form or release cannot be read; audited at Critical. Without it such a line is refused
/// (422 <c>pharmacy.substitution_form_mismatch</c>).
/// </param>
/// <param name="LaterBatchReason">
/// The pharmacist's reason (at least 10 characters) for issuing the batch named while a batch of the medicine in the store that
/// expires earlier, and lasts as long as the issue must, has stock this issue leaves behind; audited. Without it such a line is
/// refused (422 <c>stock.expiry_order</c>, naming the earlier batch).
/// </param>
public sealed record IpIssueLineInput(
    Guid ItemId,
    decimal Quantity,
    Guid? BatchId,
    Guid? WardIndentLineId,
    Guid? QueueLineId,
    string? SubstitutionReason,
    bool PrescriberConsent,
    string? FormOverrideReason = null,
    string? LaterBatchReason = null);

/// <summary>Issue to one admitted patient: against a ward indent, an in-patient prescription, or directly.</summary>
/// <param name="ShortExpiryReason">
/// Why a line goes out from a batch that does not last the days the issue supplies (review finding PH-3), allowed only when
/// nothing in the store lasts that long: without it such an issue is refused (422 <c>ip_issue.short_expiry</c>, naming the
/// batches and the date). Audited, and shown on the issue and the ward slip.
/// </param>
public sealed record IpIssueRequest(
    Guid StoreId,
    Guid? WardIndentId,
    Guid? QueueEntryId,
    Guid? PatientId,
    Guid? AdmissionId,
    Guid? VisitId,
    IReadOnlyList<IpIssueLineInput> Lines,
    bool ConfirmControlledDrugs,
    string? ShortExpiryReason = null);

public sealed record IpIssueCreated(Guid Id, string Number, decimal TotalAmount);

public sealed record IpIssueListItem(
    Guid Id,
    string Number,
    Guid PatientId,
    string PatientName,
    string Uhid,
    Guid AdmissionId,
    Guid? WardIndentId,
    DateTimeOffset IssuedAt,
    decimal TotalAmount,
    int LineCount,
    string? IssuedBy);

public sealed record IpIssueLineDto(
    Guid Id,
    Guid ItemId,
    string ItemName,
    string BatchNumber,
    DateOnly? ExpiryDate,
    decimal Quantity,
    decimal UnitMrp,
    decimal Amount,
    decimal ReturnedQuantity,
    Guid? ChargeId,
    decimal UnitPrice,
    string? ShortExpiryReason = null,
    string? HsnCode = null,
    decimal GstRate = 0m,
    decimal TaxableAmount = 0m,
    decimal CgstAmount = 0m,
    decimal SgstAmount = 0m);

public sealed record WardReturnLineDto(Guid IpIssueLineId, string ItemName, string BatchNumber, decimal Quantity, decimal CreditAmount, bool Restocked, ChargeReversal ChargeReversal);

/// <param name="Refund">Whether what the patient paid for the return can be handed back in cash at the counter, or was.</param>
public sealed record WardReturnDto(
    Guid Id, string Number, DateTimeOffset ReturnedAt, string Reason, decimal CreditAmount, IReadOnlyList<WardReturnLineDto> Lines, WardReturnRefundDto? Refund = null);

/// <summary>
/// Where the money for a ward return stands (<see cref="IReturnRefunds"/>): <see cref="ReturnRefundState.Refundable"/> for
/// <see cref="Amount"/> in cash at the counter, <see cref="ReturnRefundState.Refunded"/> under <see cref="RefundNumber"/>, or
/// settled another way, said in <see cref="Reason"/>.
/// </summary>
public sealed record WardReturnRefundDto(
    ReturnRefundState State, decimal Amount, string? Reason, string? RefundNumber, string? BillNumber, DateTimeOffset? RefundedAt);

/// <param name="Pending">A ward return with a line not restocked, or a cash refund of one, waiting for a second pharmacist: nothing is credited, written off or paid yet.</param>
/// <param name="Seller">
/// The pharmacy's own registration the issue was made under: the issue is then its tax invoice to the patient, collected on
/// the IP bill, and its slip prints as one. Null for an issue under the hospital's GSTIN.
/// </param>
public sealed record IpIssueDetail(
    Guid Id,
    string Number,
    Guid StoreId,
    PatientSummary Patient,
    Guid AdmissionId,
    Guid? WardIndentId,
    Guid? QueueEntryId,
    DateTimeOffset IssuedAt,
    string? IssuedBy,
    decimal TotalAmount,
    IReadOnlyList<IpIssueLineDto> Lines,
    IReadOnlyList<WardReturnDto> Returns,
    IReadOnlyList<PendingApproval>? Pending = null,
    PharmacySeller? Seller = null);

/// <param name="Restock">Sealed, in-date returns go back on the shelf; opened or damaged ones are only credited.</param>
public sealed record WardReturnLineInput(Guid IpIssueLineId, decimal Quantity, bool Restock);

/// <summary>A return from the ward; one with a line not restocked is a write-off, and waits for a second pharmacist.</summary>
public sealed record WardReturnRequest(IReadOnlyList<WardReturnLineInput> Lines, string Reason);

public sealed record WardReturnCreated(Guid Id, string Number, decimal CreditAmount);

public sealed class RaiseWardIndentRequestValidator : AbstractValidator<RaiseWardIndentRequest>
{
    public RaiseWardIndentRequestValidator()
    {
        RuleFor(x => x.PatientId).NotEmpty();
        RuleFor(x => x.AdmissionId).NotEmpty();
        RuleFor(x => x.WardName).SafeText(100);
        RuleFor(x => x.BedLabel).MaximumLength(32);
        RuleFor(x => x.Remarks).SafeText(1000);
        RuleFor(x => x.Lines).NotEmpty().WithMessage("Add at least one item.")
            .Must(l => l.Count <= 60)
            .Must(l => l.Select(x => x.ItemId).Distinct().Count() == l.Count).WithMessage("Each item can appear only once.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.ItemId).NotEmpty();
            line.RuleFor(l => l.Quantity).GreaterThan(0);
            line.RuleFor(l => l.Remarks).SafeText(300);
        });
    }
}

public sealed class IpIssueRequestValidator : AbstractValidator<IpIssueRequest>
{
    public IpIssueRequestValidator()
    {
        RuleFor(x => x.StoreId).NotEmpty();
        RuleFor(x => x)
            .Must(x => x.WardIndentId is not null || x.QueueEntryId is not null || (x.PatientId is not null && x.AdmissionId is not null))
            .WithName("admissionId").WithMessage("Issue against a ward indent, an in-patient prescription, or choose the admitted patient.");
        RuleFor(x => x.Lines).NotEmpty().WithMessage("Choose what to issue.").Must(l => l.Count <= 100);
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.ItemId).NotEmpty();
            line.RuleFor(l => l.Quantity).GreaterThan(0);
            line.RuleFor(l => l.SubstitutionReason).SafeText(300);
            line.RuleFor(l => l.FormOverrideReason).OverrideReason("issuing another dosage form or release");
            line.RuleFor(l => l.LaterBatchReason).LaterBatchReason();
        });
        RuleFor(x => x.ShortExpiryReason).SafeText(300);
    }
}

public sealed class WardReturnRequestValidator : AbstractValidator<WardReturnRequest>
{
    public WardReturnRequestValidator()
    {
        RuleFor(x => x.Lines).NotEmpty().WithMessage("Choose what is being returned.")
            .Must(l => l.Select(x => x.IpIssueLineId).Distinct().Count() == l.Count).WithMessage("Enter each medicine once.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.IpIssueLineId).NotEmpty();
            line.RuleFor(l => l.Quantity).GreaterThan(0);
        });
        RuleFor(x => x.Reason).NotEmpty().SafeText(300);
    }
}
