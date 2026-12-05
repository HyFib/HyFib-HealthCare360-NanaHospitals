using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Features.Rostering;

/// <summary>
/// A swap or change request as its parties and HR see it. <see cref="Status"/> is where it stands now (a request HR
/// rejected in the approvals inbox reads Rejected). <see cref="ApprovalId"/> and <see cref="ApprovalVersion"/> are for
/// deciding it in the approvals inbox.
/// </summary>
public sealed record RosterSwapDto(
    Guid Id,
    RosterSwapKind Kind,
    RosterSwapStatus Status,
    Guid RequesterId,
    string RequesterName,
    DateOnly RequesterDate,
    string RequesterDuty,
    Guid? ColleagueId,
    string? ColleagueName,
    DateOnly? ColleagueDate,
    string? ColleagueDuty,
    string? RequestedDuty,
    string Reason,
    string? ResponseNote,
    DateTimeOffset RequestedAt,
    Guid? ApprovalId,
    uint? ApprovalVersion,
    uint Version);

/// <summary>
/// Asks for a swap of <see cref="EntryId"/>, a cell of the caller's in a published roster, with a colleague's cell
/// (<see cref="ColleagueEntryId"/>, of the same department); or, with no colleague, for a change of it to
/// <see cref="ShiftId"/> or a week off.
/// </summary>
public sealed record CreateRosterSwapRequest(
    RosterSwapKind Kind,
    Guid EntryId,
    Guid? ColleagueEntryId,
    Guid? ShiftId,
    bool WeekOff,
    string Reason);

/// <summary>The colleague's answer, or the requester's withdrawal, at the version shown.</summary>
public sealed record RespondRosterSwapRequest(uint Version, string? Note = null);

/// <summary>A colleague's duty in a published roster, to swap with.</summary>
public sealed record ColleagueDutyDto(Guid EntryId, Guid EmployeeId, string EmployeeName, DateOnly Date, string Duty);

public sealed class CreateRosterSwapRequestValidator : AbstractValidator<CreateRosterSwapRequest>
{
    public CreateRosterSwapRequestValidator()
    {
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.EntryId).NotEmpty();
        RuleFor(x => x.ColleagueEntryId).NotEmpty().When(x => x.Kind == RosterSwapKind.Swap).WithMessage("Choose the colleague's duty to swap with.");
        RuleFor(x => x.ColleagueEntryId).Null().When(x => x.Kind == RosterSwapKind.Change);
        RuleFor(x => x).Must(x => (x.ShiftId is not null) ^ x.WeekOff).When(x => x.Kind == RosterSwapKind.Change).WithName("shiftId")
            .WithMessage("Choose the shift you are asking for, or a week off.");
        RuleFor(x => x).Must(x => x.ShiftId is null && !x.WeekOff).When(x => x.Kind == RosterSwapKind.Swap).WithName("shiftId")
            .WithMessage("A swap takes the colleague's duty: choose no shift.");
        RuleFor(x => x.Reason).NotEmpty().SafeText(RosterSwapRequest.MaxReason)
            .Must(r => (r?.Trim().Length ?? 0) >= RosterPeriodRules.MinimumReason).WithMessage("Give the reason (at least 10 characters).");
    }
}

public sealed class RespondRosterSwapRequestValidator : AbstractValidator<RespondRosterSwapRequest>
{
    public RespondRosterSwapRequestValidator()
    {
        RuleFor(x => x.Version).GreaterThan(0u).WithMessage("Send the version of the request you are answering.");
        RuleFor(x => x.Note).SafeText(RosterSwapRequest.MaxReason);
    }
}
