using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;

namespace HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;

public sealed record WorklistItem(
    Guid SampleId,
    string Barcode,
    Guid LabOrderId,
    string AccessionNumber,
    Guid PatientId,
    string Uhid,
    string PatientName,
    string? Age,
    Gender Gender,
    PatientClass PatientClass,
    OrderPriority Priority,
    LabSection Section,
    SampleStatus Status,
    DateTimeOffset? ReceivedAt,
    int Pending,
    int Entered,
    int Verified,
    int Critical,
    IReadOnlyList<string> Tests);

public sealed record SusceptibilityDto(string Antibiotic, SusceptibilityInterpretation Interpretation, string? Mic);

/// <summary>
/// One analyte line on the result-entry / verification sheet, with the reference interval for this patient. An
/// analyser's result carries what the analyser said (<see cref="InstrumentUnit"/>, <see cref="InstrumentFlags"/>,
/// <see cref="InstrumentStatus"/>, <see cref="InstrumentComment"/>, and its own word for an answer read as one of the
/// test's, <see cref="InstrumentValue"/>) and, when it was not auto-validated, why (<see cref="HeldReasons"/>). A result
/// HC360 calculates (<see cref="Formula"/>, N7) says whether its value was calculated (<see cref="IsCalculated"/>): its
/// first held reason is then the formula with the inputs it was worked from, for the verifier.
/// </summary>
public sealed record ResultSheetLine(
    Guid ResultId,
    Guid LabOrderItemId,
    string OrderedTest,
    Guid LabTestId,
    string TestCode,
    string TestName,
    string? GroupName,
    int DisplayOrder,
    LabResultType ResultType,
    LabResultStatus Status,
    string? Value,
    string? Unit,
    int Decimals,
    IReadOnlyList<string> Options,
    ResultFlag? Flag,
    bool IsCritical,
    string? ReferenceText,
    decimal? PreviousValue,
    DateTimeOffset? PreviousResultAt,
    decimal? DeltaPercent,
    bool DeltaExceeded,
    bool AutoValidated,
    string? InstrumentCode,
    string? InstrumentUnit,
    string? InstrumentFlags,
    string? InstrumentStatus,
    string? InstrumentComment,
    IReadOnlyList<string> HeldReasons,
    string? Method,
    string? Remarks,
    string? Organism,
    string? ColonyCount,
    IReadOnlyList<SusceptibilityDto> Susceptibilities,
    DateTimeOffset? EnteredAt,
    DateTimeOffset? VerifiedAt,
    bool HasCriticalCall,
    uint Version,
    string? InstrumentValue = null)
{
    /// <summary>The value was calculated by HC360 from other results of the order and sample, never verified automatically.</summary>
    public bool IsCalculated { get; init; }

    /// <summary>The analyser's result came for a tube whose number may have been mistyped (a notice is in <see cref="HeldReasons"/>): never verified in bulk.</summary>
    public bool TubeNumberNotice { get; init; }

    /// <summary>The formula that fills this analyte ("Total protein − Albumin"); null for one that is measured.</summary>
    public string? Formula { get; init; }

    /// <summary>
    /// A value the result sheet fills in for a person to confirm before saving (the FiO2: 21, room air); null for most
    /// tests. The server never stores it, nor calculates from it, until it is entered.
    /// </summary>
    public string? SuggestedValue { get; init; }
}

public sealed record ResultSheet(
    Guid SampleId,
    string Barcode,
    SampleStatus SampleStatus,
    Guid LabOrderId,
    string AccessionNumber,
    Guid PatientId,
    string Uhid,
    string PatientName,
    string AgeSex,
    string? ClinicalNotes,
    IReadOnlyList<ResultSheetLine> Lines);

public sealed record ResultEntry(
    Guid ResultId,
    string? Value,
    string? Remarks,
    string? Organism,
    string? ColonyCount,
    IReadOnlyList<SusceptibilityDto>? Susceptibilities);

public sealed record EnterResultsRequest(IReadOnlyList<ResultEntry> Entries);

/// <summary>
/// Pathologist sign-off. <see cref="QcOverrideReason"/> is needed only when QC is failing for an assay;
/// <see cref="CriticalCall"/> only when a critical result has no documented call yet; <see cref="Release"/> releases
/// the verified tests straight away (one step instead of two at the reporting desk). When an analyser's result came for a
/// tube whose number may have been mistyped, every result waiting on that tube (<see cref="ResultSheetLine.TubeNumberNotice"/>)
/// is verified only when its id is in <see cref="AcknowledgedTubeNumberNoticeIds"/>: the results whose notice the sheet
/// showed the pathologist. The sample's own result sheet sends them; a bulk verification does not. Each is audited.
/// </summary>
public sealed record VerifyResultsRequest(
    IReadOnlyList<Guid> ResultIds, string? QcOverrideReason, CriticalCallDetails? CriticalCall, bool Release,
    IReadOnlyList<Guid>? AcknowledgedTubeNumberNoticeIds = null);

public sealed record VerificationOutcome(int Verified, int CriticalCallsRecorded, int QcOverrides, IReadOnlyList<Guid> ReleasedItemIds);

public sealed record ReopenResultRequest(string Reason);

public sealed record CriticalCallDto(
    Guid Id,
    DiagnosticKind Kind,
    Guid PatientId,
    string Uhid,
    string PatientName,
    string Finding,
    string InformedPersonName,
    string? InformedPersonRole,
    CommunicationMethod Method,
    DateTimeOffset InformedAt,
    bool ReadBackConfirmed,
    string? CalledBy,
    string? Notes,
    Guid? LabResultId,
    Guid? ImagingStudyId,
    Guid? CardiologyStudyId);

/// <summary>Shared by lab, radiology and cardiology sign-off requests.</summary>
public sealed class CriticalCallDetailsValidator : AbstractValidator<CriticalCallDetails>
{
    public CriticalCallDetailsValidator()
    {
        RuleFor(x => x.InformedPersonName).NotEmpty().WithMessage("Enter who was informed.").MaximumLength(200);
        RuleFor(x => x.InformedPersonRole).MaximumLength(100);
        RuleFor(x => x.Method).IsInEnum();
        RuleFor(x => x.InformedAt).NotEqual(default(DateTimeOffset)).WithMessage("Enter when the call was made.");
        RuleFor(x => x.ReadBackConfirmed).Equal(true).WithMessage("The person informed must read the value back.");
        RuleFor(x => x.Notes).SafeText(1000);
    }
}

public sealed class EnterResultsRequestValidator : AbstractValidator<EnterResultsRequest>
{
    public EnterResultsRequestValidator()
    {
        RuleFor(x => x.Entries).NotEmpty().Must(e => e.Count <= 200).WithMessage("At most 200 results at a time.");
        RuleForEach(x => x.Entries).ChildRules(e =>
        {
            e.RuleFor(r => r.ResultId).NotEmpty();
            e.RuleFor(r => r.Value).SafeText(2000);
            e.RuleFor(r => r.Remarks).SafeText(1000);
            e.RuleFor(r => r.Organism).SafeText(200);
            e.RuleFor(r => r.ColonyCount).SafeText(100);
            e.RuleFor(r => r.Susceptibilities).Must(s => s is null || s.Count <= 60).WithMessage("At most 60 antibiotics.");
            e.RuleForEach(r => r.Susceptibilities).ChildRules(s =>
            {
                s.RuleFor(a => a.Antibiotic).NotEmpty().MaximumLength(100);
                s.RuleFor(a => a.Interpretation).IsInEnum();
                s.RuleFor(a => a.Mic).MaximumLength(32);
            });
        });
    }
}

public sealed class VerifyResultsRequestValidator : AbstractValidator<VerifyResultsRequest>
{
    public VerifyResultsRequestValidator()
    {
        RuleFor(x => x.ResultIds).NotEmpty().Must(ids => ids.Count <= 200).WithMessage("At most 200 results at a time.");
        RuleForEach(x => x.ResultIds).NotEmpty();
        RuleFor(x => x.AcknowledgedTubeNumberNoticeIds!).Must(ids => ids.Count <= 200).WithMessage("At most 200 acknowledged results at a time.")
            .When(x => x.AcknowledgedTubeNumberNoticeIds is not null);
        RuleFor(x => x.QcOverrideReason)
            .MinimumLength(10).WithMessage("Explain why results are released despite failed QC (at least 10 characters).")
            .SafeText(500)
            .When(x => x.QcOverrideReason is not null);
        RuleFor(x => x.CriticalCall!).SetValidator(new CriticalCallDetailsValidator()).When(x => x.CriticalCall is not null);
    }
}

public sealed class ReopenResultRequestValidator : AbstractValidator<ReopenResultRequest>
{
    public ReopenResultRequestValidator() => RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).SafeText(300);
}
