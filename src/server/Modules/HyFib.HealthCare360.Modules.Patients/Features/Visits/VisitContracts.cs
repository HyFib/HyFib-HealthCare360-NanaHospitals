using HyFib.HealthCare360.Modules.Patients.Domain;

namespace HyFib.HealthCare360.Modules.Patients.Features.Visits;

public sealed record VisitListItem(
    Guid Id,
    string VisitNumber,
    Guid PatientId,
    string Uhid,
    string PatientName,
    Gender Gender,
    string? Age,
    VisitType Type,
    VisitStatus Status,
    Guid? DepartmentId,
    string? DepartmentName,
    Guid? PractitionerId,
    string? PractitionerName,
    DateTimeOffset VisitedAt,
    DateTimeOffset? CompletedAt,
    bool IsFollowUp,
    bool IsFreeFollowUp,
    PayerType PayerType,
    bool IsMlc,
    string? TokenLabel,
    TokenStatus? TokenStatus);

/// <summary>
/// The patient's payer for the banner (<c>GET /api/v1/patients/{id}/payer</c>, UX-04; <see cref="PatientPayerRule"/>).
/// The payer's name, policy number (masked) and the policy's last valid day are filled in only for staff who may read
/// payers and policies, and only for a third-party payer with a policy that is active and in date today.
/// </summary>
/// <param name="IsCurrentVisit">The payer of an open visit; false for the last visit's ("Last payer").</param>
public sealed record PatientPayer(
    Guid VisitId,
    bool IsCurrentVisit,
    PayerType PayerType,
    Guid? PayerId,
    string? PayerName,
    string? PolicyNumber,
    DateOnly? ValidUntil);

/// <summary><see cref="Current"/> is null when the patient has had no visit (in this facility).</summary>
public sealed record PatientPayerResponse(PatientPayer? Current);

public sealed record VisitDetail(
    Guid Id,
    string VisitNumber,
    Guid PatientId,
    VisitType Type,
    VisitStatus Status,
    Guid? DepartmentId,
    Guid? PractitionerId,
    Guid? AppointmentId,
    DateTimeOffset VisitedAt,
    DateTimeOffset? CompletedAt,
    bool IsFollowUp,
    bool IsFreeFollowUp,
    Guid? PreviousVisitId,
    PayerType PayerType,
    Guid? PayerId,
    ReferralSource ReferralSource,
    string? ReferredBy,
    string? ChiefComplaint,
    bool IsMlc,
    string? MlcNumber,
    string? Notes,
    string? CancelReason,
    QueueTokenDto? Token,
    uint Version,
    VisitOrigin? Origin = null);

public sealed record QueueTokenDto(
    Guid Id,
    Guid VisitId,
    Guid PatientId,
    Guid DepartmentId,
    Guid? PractitionerId,
    DateOnly TokenDate,
    int Sequence,
    string Label,
    TokenStatus Status,
    TokenPriority Priority,
    DateTimeOffset IssuedAt,
    DateTimeOffset? CalledAt,
    DateTimeOffset? ServiceStartedAt,
    DateTimeOffset? CompletedAt,
    string? Room,
    int CallCount);

public sealed record CreateVisitRequest(
    Guid PatientId,
    VisitType Type,
    Guid? DepartmentId,
    Guid? PractitionerId,
    Guid? AppointmentId,
    PayerType PayerType,
    Guid? PayerId,
    ReferralSource ReferralSource,
    string? ReferredBy,
    string? ChiefComplaint,
    bool IsMlc,
    string? MlcNumber,
    string? Notes,
    TokenPriority Priority,
    bool IssueToken = true,
    bool NotifyPatient = true,
    Features.Downtime.PaperNumber? Paper = null,
    VisitOrigin? Origin = null);

public sealed record CancelVisitRequest(string Reason);

/// <summary>
/// An out-patient visit's journey (SRS OPW-09): each step in order with where it stands, who did it and when, and what is
/// still outstanding. <paramref name="Covered"/> is false for a visit the journey does not cover (an admission, the ER, a
/// health checkup); <paramref name="Mandatory"/> says whether the facility enforces the steps (the journey is shown either way).
/// </summary>
/// <param name="CurrentStep">The first step still pending, the one each screen shows the visit at; null when none is.</param>
public sealed record VisitJourneyDto(
    Guid VisitId,
    string VisitNumber,
    Guid PatientId,
    VisitType Type,
    VisitStatus Status,
    bool Covered,
    bool Mandatory,
    OutpatientStep? CurrentStep,
    IReadOnlyList<VisitJourneyStepDto> Steps,
    IReadOnlyList<VisitJourneyHoldDto> Outstanding);

/// <summary>A step of the journey: done, pending, overridden or not applicable, by whom and when.</summary>
public sealed record VisitJourneyStepDto(
    OutpatientStep Step,
    OutpatientStepStatus Status,
    string Summary,
    string? HoldCode,
    Guid? ByUserId,
    string? ByName,
    DateTimeOffset? At,
    VisitJourneyOverrideDto? Override);

/// <summary>A pending step let go: what was pending, the reason, who let it go and when.</summary>
public sealed record VisitJourneyOverrideDto(string HoldCode, string Pending, string Reason, Guid ByUserId, string? ByName, DateTimeOffset At);

/// <summary>A step still outstanding, as a refusal lists it.</summary>
public sealed record VisitJourneyHoldDto(OutpatientStep Step, string Code, string Message);

/// <summary>Let a pending step of the visit go, for this reason (<see cref="PatientsPermissions.VisitsJourneyOverride"/>).</summary>
public sealed record OverrideJourneyStepRequest(OutpatientStep Step, string Reason);

public sealed class OverrideJourneyStepRequestValidator : AbstractValidator<OverrideJourneyStepRequest>
{
    public OverrideJourneyStepRequestValidator()
    {
        RuleFor(x => x.Step).IsInEnum().NotEqual(OutpatientStep.CheckIn).WithMessage("The check-in is never overridden: the visit is checked in.");
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(10).WithMessage("Give the reason in a sentence.").SafeText(500);
    }
}

public sealed class CreateVisitRequestValidator : AbstractValidator<CreateVisitRequest>
{
    public CreateVisitRequestValidator(TimeProvider time)
    {
        RuleFor(x => x.PatientId).NotEmpty();
        RuleFor(x => x.Paper!).SetValidator(new Features.Downtime.PaperNumberValidator(time)).OverridePropertyName("paper").When(x => x.Paper is not null);
        RuleFor(x => x.IssueToken).Equal(false).When(x => x.Paper is not null)
            .WithMessage("A visit entered from paper has already been seen: it takes no queue token.");
        RuleFor(x => x.DepartmentId).NotNull()
            .When(x => x.Type is VisitType.OutPatient or VisitType.Emergency or VisitType.DayCare)
            .WithMessage("Choose a department.");
        RuleFor(x => x.DepartmentId).NotNull().When(x => x.IssueToken).WithMessage("A department is needed to issue a token.");
        RuleFor(x => x.ReferredBy).MaximumLength(200);
        RuleFor(x => x.ChiefComplaint).SafeText(500);
        RuleFor(x => x.MlcNumber).MaximumLength(64);
        RuleFor(x => x.Notes).SafeText(1000);
        RuleFor(x => x.Origin).IsInEnum();
        RuleFor(x => x.Origin).NotEqual(VisitOrigin.Appointment).When(x => x.AppointmentId is null)
            .WithMessage("Check the patient in from their appointment, or register them as a walk-in.");
        RuleFor(x => x.Origin).NotEqual(VisitOrigin.WalkIn).When(x => x.AppointmentId is not null)
            .WithMessage("A patient checked in from an appointment is not a walk-in.");
    }
}

public sealed class CancelVisitRequestValidator : AbstractValidator<CancelVisitRequest>
{
    public CancelVisitRequestValidator() => RuleFor(x => x.Reason).NotEmpty().MaximumLength(300);
}
