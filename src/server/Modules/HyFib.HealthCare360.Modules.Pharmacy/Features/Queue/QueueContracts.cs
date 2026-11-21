using HyFib.HealthCare360.Modules.Patients.Features.Downtime;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;

/// <summary>Reason for closing, cancelling or rejecting anything in the pharmacy.</summary>
public sealed record PharmacyReasonRequest(string Reason);

public sealed record QueueListItem(
    Guid Id,
    string PrescriptionNumber,
    Guid PatientId,
    string PatientName,
    string Uhid,
    Gender Gender,
    string? Age,
    string? PrescriberName,
    bool IsInpatient,
    QueueEntryStatus Status,
    int LineCount,
    int OpenLines,
    bool HasControlledDrugs,
    bool IsRefill,
    DateTimeOffset SignedAt,
    DateTimeOffset ReceivedAt,
    int WaitingMinutes,
    bool HasUnacknowledgedOverride = false);

/// <param name="Available">Sellable quantity of the prescribed item in the chosen store (when a store is given).</param>
/// <param name="Schedule">
/// The prescribed item's schedule in the drug master, and <paramref name="IsNdps"/> its NDPS flag: what the dispensing screen
/// marks the medicine with, whatever catalogue permissions the pharmacist holds. <paramref name="IsControlledDrug"/> is the
/// line's own mark, true for Schedule H1 and X as well as NDPS, so it does not tell an antibiotic from a narcotic.
/// </param>
public sealed record QueueLineDto(
    Guid Id,
    Guid PrescriptionLineId,
    Guid? DrugItemId,
    string DrugName,
    string? GenericName,
    string? Strength,
    string? DosageForm,
    string? Route,
    string Dose,
    string Frequency,
    int DurationDays,
    string? Instructions,
    bool IsControlledDrug,
    decimal RequestedQuantity,
    decimal DispensedQuantity,
    decimal RemainingQuantity,
    QueueLineStatus Status,
    decimal? Available,
    decimal? Mrp,
    DateOnly? NearestExpiry,
    DrugSchedule? Schedule,
    bool IsNdps,
    string? SafetyOverride = null,
    string? OverrideAcknowledgedBy = null,
    DateTimeOffset? OverrideAcknowledgedAt = null,
    string? OverrideAcknowledgementNote = null);

public sealed record QueueEntryDetail(
    Guid Id,
    Guid PrescriptionId,
    string PrescriptionNumber,
    PatientSummary Patient,
    Guid? VisitId,
    Guid? AdmissionId,
    Guid PractitionerId,
    string? PrescriberName,
    string? PrescriberRegistrationNumber,
    bool IsInpatient,
    QueueEntryStatus Status,
    DateTimeOffset SignedAt,
    DateTimeOffset ReceivedAt,
    string? CloseReason,
    int RefillsAuthorized,
    int RefillsUsed,
    DateOnly? RefillValidUntil,
    Guid? RefillOfEntryId,
    IReadOnlyList<QueueLineDto> Lines,
    uint Version,
    string? FreeTreatmentReason = null,
    string? SafetyOverrideReason = null,
    DateTimeOffset? DispensedOnPaperAt = null,
    string? PaperSaleNumber = null);

/// <summary>The pharmacist's acknowledgement of a line signed over a blocking safety alert, with what they did (optional).</summary>
public sealed record AcknowledgeOverrideRequest(string? Note);

/// <param name="ItemId">Item handed over — the prescribed one, or a generic equivalent (substitution).</param>
/// <param name="BatchId">Batch scanned at the counter; FEFO when omitted.</param>
/// <param name="PrescriberConsent">The prescriber agreed to the substitution (required for any substitution).</param>
public sealed record DispenseLineRequest(Guid QueueLineId, Guid ItemId, decimal Quantity, Guid? BatchId, string? SubstitutionReason, bool PrescriberConsent);

/// <param name="ConfirmControlledDrugs">Explicit confirmation for Schedule H1/X or narcotic medicines (ERX-06).</param>
/// <param name="Paper">
/// The pharmacy sale number and time written on the paper sale, when this dispensing was done on paper during a downtime
/// and is entered afterwards (docs/modules/downtime.md). The invoice takes that number and time instead of the next
/// number and now. Null for a dispensing made now.
/// </param>
public sealed record DispenseRequest(
    Guid StoreId,
    IReadOnlyList<DispenseLineRequest> Lines,
    string? CounsellingNotes,
    decimal DiscountPercent,
    IReadOnlyList<SalePayment> Payments,
    bool ConfirmControlledDrugs,
    PaperNumber? Paper = null);

/// <summary>
/// A prescription that was dispensed on paper during a downtime, so the queue stops offering it. <paramref name="At"/> is
/// the time on the paper; <paramref name="InvoiceNumber"/> the invoice (downtime sale number) the paper sale was entered
/// under, when it has been; without it, say in the <paramref name="Note"/> where the paper is.
/// </summary>
public sealed record DispensedOnPaperRequest(DateTimeOffset At, string? InvoiceNumber, string? Note);

public sealed class DispensedOnPaperRequestValidator : AbstractValidator<DispensedOnPaperRequest>
{
    public DispensedOnPaperRequestValidator(TimeProvider time)
    {
        RuleFor(x => x.At).Must(at => at <= time.GetUtcNow() + BackEntryService.ClockTolerance)
            .WithMessage("The time on the paper cannot be in the future.");
        RuleFor(x => x.InvoiceNumber).MaximumLength(24).Matches("^[A-Za-z0-9/-]+$").WithMessage("Enter the number as it is printed.")
            .When(x => !string.IsNullOrWhiteSpace(x.InvoiceNumber));
        RuleFor(x => x.Note).SafeText(200);
        RuleFor(x => x.Note).NotEmpty().WithMessage("Enter the sale number from the paper, or say where the paper sale is kept.")
            .When(x => string.IsNullOrWhiteSpace(x.InvoiceNumber));
    }
}

/// <param name="OverrideReason">
/// The clinical reason (at least 10 characters) for recording refills in the name of a doctor whose medical council
/// registration has lapsed (refill.prescriber_registration_lapsed); audited at Critical. Not needed otherwise.
/// </param>
public sealed record AuthorizeRefillsRequest(int Refills, DateOnly ValidUntil, string Note, string? OverrideReason = null);

/// <summary>Approves a refill request; <see cref="OverrideReason"/> as for <see cref="AuthorizeRefillsRequest"/>.</summary>
public sealed record ApproveRefillRequest(string? OverrideReason = null);

public sealed class ApproveRefillRequestValidator : AbstractValidator<ApproveRefillRequest>
{
    public ApproveRefillRequestValidator()
    {
        RuleFor(x => x.OverrideReason).SafeText(1000);
        RuleFor(x => x.OverrideReason).Must(r => r!.Trim().Length >= 10).When(x => !string.IsNullOrWhiteSpace(x.OverrideReason))
            .WithMessage("Give the clinical reason for going ahead (at least 10 characters).");
    }
}

public sealed class PharmacyReasonRequestValidator : AbstractValidator<PharmacyReasonRequest>
{
    public PharmacyReasonRequestValidator() => RuleFor(x => x.Reason).NotEmpty().SafeText(300);
}

/// <summary>
/// One payment of a split bill; card and UPI need the slip / transaction reference for reconciliation, unless the payment was
/// taken on the hospital's terminal, which reports the reference itself.
/// </summary>
public sealed class SalePaymentValidator : AbstractValidator<SalePayment>
{
    public SalePaymentValidator()
    {
        RuleFor(x => x.Amount).GreaterThan(0).PrecisionScale(18, 2, true).WithMessage("Use at most 2 decimal places.");
        RuleFor(x => x.Reference).MaximumLength(64);
        RuleFor(x => x.Reference).NotEmpty().When(x => x.Mode is PaymentMode.Card or PaymentMode.Upi && x.TerminalSaleId is null)
            .WithMessage("Enter the card slip or UPI transaction reference.");
        RuleFor(x => x.TerminalSaleId).Null().When(x => x.Mode is not (PaymentMode.Card or PaymentMode.Upi))
            .WithMessage("Only a card or UPI payment is taken on the terminal.");
    }

    /// <summary>Whether no terminal sale is named by two payments of the request.</summary>
    public static bool EachTerminalSaleOnce(IReadOnlyList<SalePayment> payments) =>
        payments.Where(p => p.TerminalSaleId is not null).Select(p => p.TerminalSaleId).Distinct().Count() == payments.Count(p => p.TerminalSaleId is not null);
}

public sealed class DispenseRequestValidator : AbstractValidator<DispenseRequest>
{
    public DispenseRequestValidator(TimeProvider time)
    {
        RuleFor(x => x.StoreId).NotEmpty();
        RuleFor(x => x.Paper!).SetValidator(new PaperNumberValidator(time)).OverridePropertyName("paper").When(x => x.Paper is not null);
        RuleFor(x => x.Lines).NotEmpty().WithMessage("Choose what to dispense.").Must(l => l.Count <= 100);
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.QueueLineId).NotEmpty();
            line.RuleFor(l => l.ItemId).NotEmpty();
            line.RuleFor(l => l.Quantity).GreaterThan(0);
            line.RuleFor(l => l.SubstitutionReason).SafeText(300);
        });
        RuleFor(x => x.CounsellingNotes).SafeText(2000);
        RuleFor(x => x.DiscountPercent).InclusiveBetween(0, 100);
        RuleFor(x => x.Payments).Must(p => p.Count <= 6).WithMessage("Split the bill into at most 6 payments.");
        RuleForEach(x => x.Payments).SetValidator(new SalePaymentValidator());
        RuleFor(x => x.Payments).Must(SalePaymentValidator.EachTerminalSaleOnce).WithMessage("Each terminal payment can be recorded once.");
    }
}

public sealed class AcknowledgeOverrideRequestValidator : AbstractValidator<AcknowledgeOverrideRequest>
{
    public AcknowledgeOverrideRequestValidator() => RuleFor(x => x.Note).SafeText(500);
}

public sealed class AuthorizeRefillsRequestValidator : AbstractValidator<AuthorizeRefillsRequest>
{
    public AuthorizeRefillsRequestValidator()
    {
        RuleFor(x => x.Refills).InclusiveBetween(0, 12);
        RuleFor(x => x.Note).NotEmpty().SafeText(300).WithMessage("Record who authorised the refills (e.g. \"Dr. Mehta, phone, 25-Sep\").");
        RuleFor(x => x.OverrideReason).SafeText(1000);
        RuleFor(x => x.OverrideReason).Must(r => r!.Trim().Length >= 10).When(x => !string.IsNullOrWhiteSpace(x.OverrideReason))
            .WithMessage("Give the clinical reason for going ahead (at least 10 characters).");
    }
}
