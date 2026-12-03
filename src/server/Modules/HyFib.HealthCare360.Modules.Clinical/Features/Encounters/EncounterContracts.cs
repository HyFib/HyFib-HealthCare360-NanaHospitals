using HyFib.HealthCare360.Modules.Clinical.Domain;

namespace HyFib.HealthCare360.Modules.Clinical.Features.Encounters;

public sealed record StartEncounterRequest(
    Guid PatientId,
    Guid? VisitId,
    Guid? AdmissionId,
    EncounterType? Type,
    Guid? DepartmentId,
    Guid? PractitionerId,
    Guid? TemplateId,
    string? ChiefComplaint);

/// <summary>SOAP, follow-up and referral fields shared by update and amendment requests.</summary>
public interface IEncounterContentInput
{
    string? ChiefComplaint { get; }
    string? HistoryOfPresentIllness { get; }
    string? Examination { get; }
    string? Assessment { get; }
    string? Plan { get; }
    DateOnly? FollowUpDate { get; }
    string? FollowUpAdvice { get; }
    Guid? ReferralDepartmentId { get; }
    Guid? ReferralPractitionerId { get; }
    string? ReferralExternal { get; }
    string? ReferralReason { get; }
}

public sealed record UpdateEncounterRequest(
    string? ChiefComplaint,
    string? HistoryOfPresentIllness,
    string? Examination,
    string? Assessment,
    string? Plan,
    DateOnly? FollowUpDate,
    string? FollowUpAdvice,
    Guid? ReferralDepartmentId,
    Guid? ReferralPractitionerId,
    string? ReferralExternal,
    string? ReferralReason,
    uint Version) : IEncounterContentInput;

public sealed record AmendEncounterRequest(
    string Reason,
    string? ChiefComplaint,
    string? HistoryOfPresentIllness,
    string? Examination,
    string? Assessment,
    string? Plan,
    DateOnly? FollowUpDate,
    string? FollowUpAdvice,
    Guid? ReferralDepartmentId,
    Guid? ReferralPractitionerId,
    string? ReferralExternal,
    string? ReferralReason,
    uint Version) : IEncounterContentInput;

public sealed record SignEncounterRequest(uint Version);

/// <summary>A doctor signs the encounter as they read it: its version says which.</summary>
public sealed class SignEncounterRequestValidator : AbstractValidator<SignEncounterRequest>
{
    public SignEncounterRequestValidator() => RuleFor(x => x.Version).SeenVersion();
}

public sealed record EncounterListItem(
    Guid Id,
    Guid PatientId,
    EncounterType Type,
    EncounterStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? SignedAt,
    Guid PractitionerId,
    string? PractitionerName,
    Guid? DepartmentId,
    string? DepartmentName,
    string? ChiefComplaint,
    IReadOnlyList<string> Diagnoses);

public sealed record EncounterAmendmentDto(Guid Id, DateTimeOffset AmendedAt, Guid? AmendedByUserId, string Reason, string PreviousContent);

public sealed record EncounterDetail(
    Guid Id,
    Guid PatientId,
    Guid? VisitId,
    Guid? AdmissionId,
    Guid PractitionerId,
    string? PractitionerName,
    Guid? DepartmentId,
    string? DepartmentName,
    EncounterType Type,
    EncounterStatus Status,
    DateTimeOffset StartedAt,
    string? ChiefComplaint,
    string? HistoryOfPresentIllness,
    string? Examination,
    string? Assessment,
    string? Plan,
    DateOnly? FollowUpDate,
    string? FollowUpAdvice,
    Guid? ReferralDepartmentId,
    Guid? ReferralPractitionerId,
    string? ReferralExternal,
    string? ReferralReason,
    Guid? TemplateId,
    DateTimeOffset? SignedAt,
    Guid? SignedByPractitionerId,
    string? AmendmentReason,
    DateTimeOffset? AmendedAt,
    IReadOnlyList<EncounterAmendmentDto> Amendments,
    uint Version)
{
    /// <summary>The doctor who signed the note (<see cref="SignedByPractitionerId"/>): its author, or a doctor covering for them.</summary>
    public string? SignedByName { get; init; }

    /// <summary>Who made the latest amendment: their doctor's name, or their account's when it is not linked to a doctor.</summary>
    public string? AmendedByName { get; init; }

    /// <summary>
    /// The signed-in user may write the open note and its diagnoses: its author, a doctor covering for them, or an account
    /// that writes for its doctor (a scribe). False once it is signed, when it changes only through an amendment.
    /// </summary>
    public bool MayWrite { get; init; }

    /// <summary>The signed-in user may sign the open note: its author, or a doctor covering for them, never a scribe.</summary>
    public bool MaySign { get; init; }
}

public static class EncounterMapping
{
    public static EncounterContent ToContent(this IEncounterContentInput r) => new(
        r.ChiefComplaint, r.HistoryOfPresentIllness, r.Examination, r.Assessment, r.Plan, r.FollowUpDate, r.FollowUpAdvice,
        r.ReferralDepartmentId, r.ReferralPractitionerId, r.ReferralExternal, r.ReferralReason);

    public static EncounterDetail ToDetail(Encounter e, string? practitionerName, string? departmentName) => new(
        e.Id, e.PatientId, e.VisitId, e.AdmissionId, e.PractitionerId, practitionerName, e.DepartmentId, departmentName, e.Type, e.Status,
        e.StartedAt, e.ChiefComplaint, e.HistoryOfPresentIllness, e.Examination, e.Assessment, e.Plan, e.FollowUpDate, e.FollowUpAdvice,
        e.ReferralDepartmentId, e.ReferralPractitionerId, e.ReferralExternal, e.ReferralReason, e.TemplateId, e.SignedAt, e.SignedByPractitionerId,
        e.AmendmentReason, e.AmendedAt,
        e.Amendments.OrderByDescending(a => a.AmendedAt).Select(a => new EncounterAmendmentDto(a.Id, a.AmendedAt, a.AmendedByUserId, a.Reason, a.PreviousContent)).ToList(),
        e.Version);
}

/// <summary>
/// The follow-up date a note is saved with. A date the doctor sets or moves is between today and two years ahead (IST); a
/// date left as it was is kept whatever it is, so a note corrected long after the visit, whose follow-up date has passed,
/// is saved without moving the date, which would move or cancel the follow-up it booked (CRM-02). Taking the date off is
/// always allowed. Checked by the service, which knows the date saved; the request validators cannot.
/// </summary>
public static class EncounterFollowUpRule
{
    public const string Message = "Choose a follow-up date between today and two years ahead.";

    /// <summary>Why <paramref name="asked"/> may not replace <paramref name="saved"/> on <paramref name="today"/>; null when it may.</summary>
    public static Error? Refusal(DateOnly? saved, DateOnly? asked, DateOnly today) =>
        asked is { } date && date != saved && (date < today || date > today.AddYears(2))
            ? Error.Field("followUpDate", Message)
            : null;

    /// <summary>
    /// Whether signing <paramref name="encounter"/> books its follow-up (Engagement's EncounterHandlers): an out-patient note
    /// does; a note of a stay, or an in-patient one, never does, so its follow-up date is not checked at signing.
    /// </summary>
    public static bool BooksFollowUp(Encounter encounter)
    {
        ArgumentNullException.ThrowIfNull(encounter);
        return encounter.AdmissionId is null && encounter.Type != EncounterType.InPatient;
    }

    /// <summary>
    /// Why an open note may not be signed on <paramref name="today"/> with its follow-up date <paramref name="saved"/>: a date
    /// that has passed books no follow-up (the follow-up is booked for a date after the day of signing), and nobody would be
    /// told. The doctor chooses a new date, or takes it off. Null when the date is today or later, or there is none.
    /// </summary>
    public static Error? SignRefusal(DateOnly? saved, DateOnly today) =>
        saved is { } date && date < today
            ? Error.Rule("encounter.follow_up_passed",
                $"The follow-up date, {date:d MMM yyyy}, has passed, so signing would book no follow-up. Choose a new date, or take it off, and sign again.")
            : null;
}

internal static class EncounterContentRules
{
    public static void Apply<T>(AbstractValidator<T> v)
        where T : IEncounterContentInput
    {
        v.RuleFor(x => x.ChiefComplaint).SafeText(1000);
        v.RuleFor(x => x.HistoryOfPresentIllness).SafeText(8000);
        v.RuleFor(x => x.Examination).SafeText(8000);
        v.RuleFor(x => x.Assessment).SafeText(4000);
        v.RuleFor(x => x.Plan).SafeText(8000);
        v.RuleFor(x => x.FollowUpAdvice).SafeText(1000);
        v.RuleFor(x => x.ReferralExternal).SafeText(300);
        v.RuleFor(x => x.ReferralReason).SafeText(1000);
        v.RuleFor(x => x.ReferralReason).NotEmpty()
            .When(x => x.ReferralDepartmentId is not null || x.ReferralPractitionerId is not null || !string.IsNullOrWhiteSpace(x.ReferralExternal))
            .WithMessage("Give the reason for the referral.");
    }
}

public sealed class StartEncounterRequestValidator : AbstractValidator<StartEncounterRequest>
{
    public StartEncounterRequestValidator()
    {
        RuleFor(x => x.PatientId).NotEmpty();
        RuleFor(x => x.ChiefComplaint).SafeText(1000);
        RuleFor(x => x.AdmissionId).NotNull().When(x => x.Type == EncounterType.InPatient && x.VisitId is null)
            .WithMessage("An in-patient encounter needs the admission.");
    }
}

/// <summary>The note's text; its follow-up date is checked against the date saved (<see cref="EncounterFollowUpRule"/>).</summary>
public sealed class UpdateEncounterRequestValidator : AbstractValidator<UpdateEncounterRequest>
{
    public UpdateEncounterRequestValidator() => EncounterContentRules.Apply(this);
}

/// <summary>The reason and the note's text; its follow-up date is checked against the date saved (<see cref="EncounterFollowUpRule"/>).</summary>
public sealed class AmendEncounterRequestValidator : AbstractValidator<AmendEncounterRequest>
{
    public AmendEncounterRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(10).MaximumLength(500)
            .WithMessage("Explain what is being corrected and why (at least 10 characters).");
        EncounterContentRules.Apply(this);
    }
}
