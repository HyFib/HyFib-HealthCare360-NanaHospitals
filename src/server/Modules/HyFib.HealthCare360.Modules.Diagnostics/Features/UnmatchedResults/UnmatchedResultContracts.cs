using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;

namespace HyFib.HealthCare360.Modules.Diagnostics.Features.UnmatchedResults;

/// <summary>
/// A result an analyser sent that could not go on a test, as the lab's list shows it: what the analyser said, why the
/// LIS kept it aside, the sample and patient when the barcode is known, and what was done with it.
/// </summary>
public sealed record UnmatchedResultDto(
    Guid Id,
    string InstrumentCode,
    string? SampleBarcode,
    Guid? SampleId,
    Guid? PatientId,
    string? Uhid,
    string? PatientName,
    Guid? LabResultId,
    string? TestName,
    string ChannelCode,
    string Value,
    string? InstrumentUnit,
    string? InstrumentFlags,
    string? InstrumentStatus,
    string? InstrumentComment,
    DateTimeOffset? ResultedAt,
    DateTimeOffset ReceivedAt,
    UnmatchedResultReason Reason,
    string Detail,
    UnmatchedResultStatus Status,
    Guid? AssignedResultId,
    string? DiscardReason,
    string? ResolvedBy,
    DateTimeOffset? ResolvedAt)
{
    /// <summary>
    /// The sample's patient is a restricted (VIP) record the user may not open: the name reads "Restricted patient", their
    /// name and UHID are taken out of a patient mismatch's detail, what the analyser sent staying, and the reading (value,
    /// unit and flags) reads "Restricted record" and the analyser's comment is left out (<c>WorkListPrivacy</c>).
    /// </summary>
    public bool IsRestricted { get; init; }

    /// <summary>
    /// The sample's patient is in a sensitive category the user does not hold: the name and the reading stay, as the patient's
    /// result sheet shows them to the lab; the analyser's comment, free text the bench does not need, is left out.
    /// </summary>
    public bool IsConfidential { get; init; }
}

/// <summary>The result (a test's line on a sample's result sheet) the analyser's value belongs on.</summary>
public sealed record AssignUnmatchedResultRequest(Guid ResultId);

public sealed record DiscardUnmatchedResultRequest(string Reason);

public sealed class AssignUnmatchedResultRequestValidator : AbstractValidator<AssignUnmatchedResultRequest>
{
    public AssignUnmatchedResultRequestValidator() => RuleFor(x => x.ResultId).NotEmpty().WithMessage("Choose the test the result belongs to.");
}

public sealed class DiscardUnmatchedResultRequestValidator : AbstractValidator<DiscardUnmatchedResultRequest>
{
    public DiscardUnmatchedResultRequestValidator() =>
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).WithMessage("Say why the result is set aside (at least 5 characters).")
            .SafeText(UnmatchedLabResult.DiscardReasonLength);
}
