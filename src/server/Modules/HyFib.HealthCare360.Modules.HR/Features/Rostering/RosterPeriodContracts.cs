using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Features.Rostering;

/// <summary>A roster period, with how many cells it holds.</summary>
public sealed record RosterPeriodDto(
    Guid Id,
    Guid? DepartmentId,
    string? DepartmentName,
    DateOnly FromDate,
    DateOnly ToDate,
    string Name,
    RosterPeriodStatus Status,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? LockedAt,
    int RevisionCount,
    int Entries,
    uint Version);

/// <summary>
/// Opens a draft period for a department (or the whole facility when <see cref="DepartmentId"/> is empty) over at most
/// <see cref="RosterPeriod.MaxDays"/> days. Cells already planned there join it.
/// </summary>
public sealed record CreateRosterPeriodRequest(Guid? DepartmentId, DateOnly FromDate, DateOnly ToDate, string? Name);

/// <summary>
/// Publishes a draft period at the version shown. Every rule breach set to block must be fixed first; warnings and coverage
/// gaps need <see cref="Reason"/> (at least 10 characters), recorded with the publication.
/// </summary>
public sealed record PublishRosterPeriodRequest(uint Version, string? Reason);

/// <summary>Locks a published period at the version shown: nothing in it changes after.</summary>
public sealed record LockRosterPeriodRequest(uint Version);

/// <summary>A cell a revision changed.</summary>
public sealed record RosterRevisionChangeDto(Guid EmployeeId, string EmployeeName, DateOnly Date, string? Before, string? After);

/// <summary>One entry of a period's history.</summary>
public sealed record RosterRevisionDto(
    Guid Id,
    int Number,
    RosterRevisionKind Kind,
    string Reason,
    string ChangedByName,
    DateTimeOffset ChangedAt,
    string? Acknowledged,
    IReadOnlyList<RosterRevisionChangeDto> Changes);

/// <summary>A day a department's shift has fewer staff of a category on duty than the minimum set for it.</summary>
public sealed record CoverageGapDto(
    DateOnly Date,
    Guid DepartmentId,
    string? DepartmentName,
    Guid ShiftId,
    string ShiftCode,
    StaffCategory Category,
    int Required,
    int Rostered);

/// <summary>
/// What publishing a period would meet: <see cref="Conflicts"/> over all its cells (errors block; warnings need a reason) and
/// the coverage <see cref="Gaps"/> (they need a reason too). <see cref="CanPublish"/> when nothing blocks;
/// <see cref="NeedsReason"/> when warnings or gaps are to be acknowledged.
/// </summary>
public sealed record RosterPeriodReview(bool CanPublish, bool NeedsReason, IReadOnlyList<RosterConflictDto> Conflicts, IReadOnlyList<CoverageGapDto> Gaps);

public sealed class CreateRosterPeriodRequestValidator : AbstractValidator<CreateRosterPeriodRequest>
{
    public CreateRosterPeriodRequestValidator()
    {
        RuleFor(x => x.ToDate).GreaterThanOrEqualTo(x => x.FromDate).WithMessage("The period must end on or after the day it starts.");
        RuleFor(x => x.ToDate).Must((x, to) => to.DayNumber - x.FromDate.DayNumber < RosterPeriod.MaxDays)
            .WithMessage($"A roster period covers at most {RosterPeriod.MaxDays} days.");
        RuleFor(x => x.Name).SafeText(120);
    }
}

public sealed class LockRosterPeriodRequestValidator : AbstractValidator<LockRosterPeriodRequest>
{
    public LockRosterPeriodRequestValidator() => RuleFor(x => x.Version).GreaterThan(0u).WithMessage("Send the version of the period you are locking.");
}

public sealed class PublishRosterPeriodRequestValidator : AbstractValidator<PublishRosterPeriodRequest>
{
    public PublishRosterPeriodRequestValidator()
    {
        RuleFor(x => x.Version).GreaterThan(0u).WithMessage("Send the version of the period you are publishing.");
        RuleFor(x => x.Reason).SafeText(1000);
        RuleFor(x => x.Reason).Must(RosterService.HasReason).When(x => !string.IsNullOrWhiteSpace(x.Reason))
            .WithMessage("Give the reason for publishing with these warnings or gaps (at least 10 characters).");
    }
}
