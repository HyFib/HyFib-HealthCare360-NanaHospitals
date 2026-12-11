using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;

namespace HyFib.HealthCare360.Modules.Clinical.Features.DischargeSummaries;

public interface IDischargeContentInput
{
    string? Diagnoses { get; }
    IReadOnlyList<string>? DiagnosisCodes { get; }
    string? PresentingComplaints { get; }
    string? CourseInHospital { get; }
    string? Procedures { get; }
    string? InvestigationsSummary { get; }
    string? ConditionAtDischarge { get; }
    string? Medications { get; }
    string? Advice { get; }
    DateOnly? FollowUpDate { get; }
    string? FollowUpInstructions { get; }
}

/// <summary>Creates or updates the draft summary of an admission. <see cref="Version"/> is required when a draft exists.</summary>
public sealed record SaveDischargeSummaryRequest(
    Guid PatientId,
    Guid? EncounterId,
    Guid? PractitionerId,
    DateTimeOffset? AdmittedAt,
    DateTimeOffset? DischargedAt,
    string? Diagnoses,
    IReadOnlyList<string>? DiagnosisCodes,
    string? PresentingComplaints,
    string? CourseInHospital,
    string? Procedures,
    string? InvestigationsSummary,
    string? ConditionAtDischarge,
    string? Medications,
    string? Advice,
    DateOnly? FollowUpDate,
    string? FollowUpInstructions,
    uint? Version) : IDischargeContentInput;

public sealed record AmendDischargeSummaryRequest(
    string Reason,
    string? Diagnoses,
    IReadOnlyList<string>? DiagnosisCodes,
    string? PresentingComplaints,
    string? CourseInHospital,
    string? Procedures,
    string? InvestigationsSummary,
    string? ConditionAtDischarge,
    string? Medications,
    string? Advice,
    DateOnly? FollowUpDate,
    string? FollowUpInstructions,
    uint Version) : IDischargeContentInput;

public sealed record SignDischargeSummaryRequest(uint Version);

public sealed class SignDischargeSummaryRequestValidator : AbstractValidator<SignDischargeSummaryRequest>
{
    public SignDischargeSummaryRequestValidator() => RuleFor(x => x.Version).SeenVersion();
}

public sealed record DischargeSummaryDto(
    Guid Id,
    Guid AdmissionId,
    Guid PatientId,
    Guid? EncounterId,
    Guid? PractitionerId,
    string? PractitionerName,
    DateTimeOffset? AdmittedAt,
    DateTimeOffset? DischargedAt,
    string? Diagnoses,
    IReadOnlyList<string> DiagnosisCodes,
    string? PresentingComplaints,
    string? CourseInHospital,
    string? Procedures,
    string? InvestigationsSummary,
    string? ConditionAtDischarge,
    string? Medications,
    string? Advice,
    DateOnly? FollowUpDate,
    string? FollowUpInstructions,
    DischargeSummaryStatus Status,
    DateTimeOffset? SignedAt,
    Guid? SignedByPractitionerId,
    string? AmendmentReason,
    DateTimeOffset? AmendedAt,
    int AmendmentCount,
    uint Version)
{
    /// <summary>The doctor who signed the summary (<see cref="SignedByPractitionerId"/>), as the print shows them.</summary>
    public string? SignedByName { get; init; }

    /// <summary>
    /// Who made the latest amendment: their doctor's name, or their account's when it is not linked to a doctor. The print
    /// names them beside the reason, as the summary goes out over its signer's name and signature.
    /// </summary>
    public string? AmendedByName { get; init; }
}

/// <summary>Suggested content assembled from the structured record of the admission (the doctor edits it before signing).</summary>
public sealed record DischargeSummaryPrefill(
    string? Diagnoses,
    IReadOnlyList<string> DiagnosisCodes,
    string? PresentingComplaints,
    string? Procedures,
    string? InvestigationsSummary,
    string? Medications,
    DateOnly? FollowUpDate,
    string? FollowUpInstructions);

/// <summary>
/// What the discharge summary prints: the summary the doctor signed, and, from the records of the stay, what an insurer's
/// claim form and the NABH summary ask for beside it. Each record says what it holds and nothing more: a value the record
/// lacks prints as not recorded, never as a guess.
/// </summary>
public sealed record DischargeSummaryPrint(DischargeSummaryDto Summary, PatientSummary Patient, FacilityLetterhead? Letterhead, PrescriberInfo? Consultant)
{
    /// <summary>The stay as the ward kept it: IP number, admission and discharge, the days its bill charges, the beds; null when not known.</summary>
    public StayDetails? Stay { get; init; }

    /// <summary>The insurer, corporate or scheme that pays for the stay; null for a stay the patient pays for.</summary>
    public StayCover? Cover { get; init; }

    /// <summary>The operations of the stay as the theatre recorded them, oldest first.</summary>
    public IReadOnlyList<StayOperation> Operations { get; init; } = [];

    /// <summary>The medical records department's coding of the stay; null until it has one.</summary>
    public DischargeSummaryCoding? Coding { get; init; }

    /// <summary>The medico-legal record the stay's MLC number names; null when the stay is not medico-legal or none is on record.</summary>
    public DischargeSummaryMlc? Mlc { get; init; }

    /// <summary>The patient's death in the stay, as certified (MCCD); null when none is on record.</summary>
    public DischargeSummaryDeath? Death { get; init; }
}

/// <summary>
/// The stay's coding by the medical records department: verified, coded and waiting for verification, or pending; its
/// diagnoses (WHO ICD-10, the primary first) and procedures (ICD-10-PCS), as the claim carries them once verified.
/// </summary>
public sealed record DischargeSummaryCoding(
    CodingStatus Status, DateTimeOffset? VerifiedAt, IReadOnlyList<CodingLine> Diagnoses, IReadOnlyList<CodingLine> Procedures);

/// <summary>
/// The medico-legal record of the stay: its number, the police station told, and the injury (cause, when it happened,
/// whether the patient smelt of alcohol on arrival). The first information report is not recorded in HC360.
/// </summary>
public sealed record DischargeSummaryMlc(string Number, MlcCause Cause, DateTimeOffset? IncidentAt, bool? SmellOfAlcohol, string? PoliceStation);

/// <summary>The death as the medical certificate of cause of death (MCCD) records it: when, the causes in order with their intervals, and its number.</summary>
public sealed record DischargeSummaryDeath(DateTimeOffset DiedAt, IReadOnlyList<CauseOfDeath> Causes, string? CertificateNumber);

internal static class DischargeContentRules
{
    public static void Apply<T>(AbstractValidator<T> v)
        where T : IDischargeContentInput
    {
        v.RuleFor(x => x.Diagnoses).SafeText(4000);
        v.RuleFor(x => x.PresentingComplaints).SafeText(4000);
        v.RuleFor(x => x.CourseInHospital).SafeText(16000);
        v.RuleFor(x => x.Procedures).SafeText(4000);
        v.RuleFor(x => x.InvestigationsSummary).SafeText(8000);
        v.RuleFor(x => x.ConditionAtDischarge).SafeText(2000);
        v.RuleFor(x => x.Medications).SafeText(4000);
        v.RuleFor(x => x.Advice).SafeText(4000);
        v.RuleFor(x => x.FollowUpInstructions).SafeText(1000);
        v.RuleFor(x => x.DiagnosisCodes).Must(c => c is null || c.Count <= 20).WithMessage("At most 20 diagnosis codes.");
        v.RuleForEach(x => x.DiagnosisCodes).NotEmpty().MaximumLength(16);
    }

    public static DischargeSummaryContent ToContent(this IDischargeContentInput r) => new(
        r.Diagnoses, r.DiagnosisCodes ?? [], r.PresentingComplaints, r.CourseInHospital, r.Procedures, r.InvestigationsSummary, r.ConditionAtDischarge,
        r.Medications, r.Advice, r.FollowUpDate, r.FollowUpInstructions);
}

public sealed class SaveDischargeSummaryRequestValidator : AbstractValidator<SaveDischargeSummaryRequest>
{
    public SaveDischargeSummaryRequestValidator()
    {
        RuleFor(x => x.PatientId).NotEmpty();
        RuleFor(x => x.DischargedAt).GreaterThanOrEqualTo(x => x.AdmittedAt).When(x => x.AdmittedAt is not null && x.DischargedAt is not null)
            .WithMessage("Discharge must be after admission.");
        DischargeContentRules.Apply(this);
    }
}

public sealed class AmendDischargeSummaryRequestValidator : AbstractValidator<AmendDischargeSummaryRequest>
{
    public AmendDischargeSummaryRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(10).MaximumLength(500)
            .WithMessage("Explain what is being corrected and why (at least 10 characters).");
        DischargeContentRules.Apply(this);
    }
}
