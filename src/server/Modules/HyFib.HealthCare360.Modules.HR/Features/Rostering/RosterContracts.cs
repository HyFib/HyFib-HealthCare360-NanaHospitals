using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Features.Rostering;

public sealed record ShiftDto(
    Guid Id,
    string Code,
    string Name,
    TimeOnly StartTime,
    TimeOnly EndTime,
    int BreakMinutes,
    int GraceMinutes,
    bool IsNightShift,
    int HalfDayMinutes,
    int FullDayMinutes,
    int OvertimeThresholdMinutes,
    int DurationMinutes,
    string? Color,
    bool IsActive,
    uint Version,
    bool AllowsOpd);

/// <summary>
/// Half/full-day thresholds default to half the net shift and the net shift minus 30 minutes. <see cref="AllowsOpd"/>: whether
/// a doctor rostered on it sees outpatients.
/// </summary>
public sealed record SaveShiftRequest(
    string Code,
    string Name,
    TimeOnly StartTime,
    TimeOnly EndTime,
    int BreakMinutes,
    int GraceMinutes,
    bool IsNightShift,
    int? HalfDayMinutes,
    int? FullDayMinutes,
    int OvertimeThresholdMinutes,
    string? Color,
    bool IsActive,
    uint? Version,
    bool AllowsOpd = true);

public sealed record RosterEntryDto(
    Guid Id,
    Guid EmployeeId,
    string EmployeeCode,
    string EmployeeName,
    DateOnly Date,
    Guid? ShiftId,
    string? ShiftCode,
    string? ShiftName,
    string? Color,
    TimeOnly? StartTime,
    TimeOnly? EndTime,
    bool IsWeekOff,
    string? Notes,
    uint Version,
    Guid? PeriodId = null);

public sealed record RosterAssignmentInput(Guid EmployeeId, DateOnly Date, Guid? ShiftId, bool IsWeekOff, string? Notes);

/// <summary>A roster entry as the planner saw it, with its version (REL-04).</summary>
public sealed record RosterEntryVersion(Guid Id, uint Version);

/// <summary>
/// Saves roster cells. With <see cref="ReplaceExisting"/> (the roster-grid default) the cells sent replace whatever was
/// rostered for those employee-dates. Warnings must be acknowledged; errors never save. <see cref="Replacing"/> are the
/// entries the grid showed in those cells: an entry changed or added there since is not overwritten (409, REL-04).
/// <see cref="OverrideReason"/> (at least 10 characters) is the planner's reason for putting someone on a shift on a day
/// their medical or nursing council registration has lapsed, audited at Critical; without it such a shift is refused.
/// <see cref="Remove"/> are entries to take out of the roster in the same save (each at the version the grid showed).
/// A cell in a published roster period changes only with <see cref="ChangeReason"/> (at least 10 characters), recorded in a
/// revision of the period with the cells before and after; it also answers for a lapsed registration when no
/// <see cref="OverrideReason"/> is given. A cell in a locked period never changes. In a draft period, warnings and rule
/// breaches are listed but do not stop the save: they are answered when the period is published.
/// </summary>
public sealed record SaveRosterRequest(
    IReadOnlyList<RosterAssignmentInput> Assignments,
    bool ReplaceExisting = true,
    bool AcknowledgeWarnings = false,
    IReadOnlyList<RosterEntryVersion>? Replacing = null,
    string? OverrideReason = null,
    string? ChangeReason = null,
    IReadOnlyList<RosterEntryVersion>? Remove = null);

/// <summary>
/// Copies a week onto another, with a save's checks: <see cref="OverrideReason"/> and <see cref="ChangeReason"/> as
/// <see cref="SaveRosterRequest.OverrideReason"/> and <see cref="SaveRosterRequest.ChangeReason"/>.
/// </summary>
public sealed record CopyRosterWeekRequest(
    DateOnly SourceWeekStart, DateOnly TargetWeekStart, Guid? DepartmentId, bool AcknowledgeWarnings = false, string? OverrideReason = null, string? ChangeReason = null);

public sealed record RosterConflictDto(Guid EmployeeId, string? EmployeeName, DateOnly Date, RosterConflictKind Kind, ConflictSeverity Severity, string Message);

/// <summary>
/// The dry run of a save: <see cref="CanSave"/> while nothing is an error; <see cref="HasWarnings"/> when warnings are to be
/// acknowledged; <see cref="NeedsOverrideReason"/> when someone's council registration has lapsed on a day they are put on
/// a shift, which saves only with the planner's reason.
/// </summary>
public sealed record RosterCheckResult(bool CanSave, bool HasWarnings, IReadOnlyList<RosterConflictDto> Conflicts, bool NeedsOverrideReason = false);

public sealed record RosterSaveResult(int Saved, int Replaced, IReadOnlyList<RosterConflictDto> Warnings);

/// <summary>
/// One person's row of the roster board (ROS-08): who they are, where they work, and their cells in the range (each cell's
/// period says whether it is draft, published or locked). <see cref="IsDoctor"/>: linked to a practitioner, so a published
/// roster of theirs decides their OPD slots (ROS-07).
/// </summary>
public sealed record RosterBoardRowDto(
    Guid EmployeeId,
    string EmployeeCode,
    string EmployeeName,
    Guid? DepartmentId,
    string? DepartmentName,
    string? DesignationName,
    StaffCategory? Category,
    bool IsDoctor,
    IReadOnlyList<RosterEntryDto> Entries);

public sealed class SaveShiftRequestValidator : AbstractValidator<SaveShiftRequest>
{
    public SaveShiftRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(16).Must(c => c.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'))
            .WithMessage("Use letters, digits, '-' or '_'.");
        RuleFor(x => x.Name).NotEmpty().SafeText(100);
        RuleFor(x => x.BreakMinutes).InclusiveBetween(0, 240);
        RuleFor(x => x.GraceMinutes).InclusiveBetween(0, 120);
        RuleFor(x => x.OvertimeThresholdMinutes).InclusiveBetween(0, 240);
        RuleFor(x => x.HalfDayMinutes).InclusiveBetween(30, 24 * 60);
        RuleFor(x => x.FullDayMinutes).InclusiveBetween(30, 24 * 60);
        RuleFor(x => x)
            .Must(x => x.HalfDayMinutes is null || x.FullDayMinutes is null || x.HalfDayMinutes < x.FullDayMinutes)
            .WithName("halfDayMinutes").WithMessage("A half day must be shorter than a full day.");
        RuleFor(x => x)
            .Must(x => new ShiftTimes(x.StartTime, x.EndTime, x.BreakMinutes, 0, 0, 0, 0).NetMinutes > 0)
            .WithName("breakMinutes").WithMessage("The break is as long as the shift.");
        RuleFor(x => x.Color).Matches("^#[0-9A-Fa-f]{6}$").When(x => !string.IsNullOrEmpty(x.Color)).WithMessage("Use a colour like #1A73E8.");
    }
}

public sealed class SaveRosterRequestValidator : AbstractValidator<SaveRosterRequest>
{
    public const int MaxAssignments = 2000;
    public const int MaxSpanDays = 62;

    public SaveRosterRequestValidator()
    {
        RuleFor(x => x.Assignments).NotEmpty().When(x => x.Remove is not { Count: > 0 });
        RuleFor(x => x.Assignments).Must(a => a.Count <= MaxAssignments).WithMessage($"Save at most {MaxAssignments} roster cells at a time.");
        RuleFor(x => x.Remove).Must(r => r!.Count <= MaxAssignments).When(x => x.Remove is not null)
            .WithMessage($"Remove at most {MaxAssignments} roster cells at a time.");
        RuleFor(x => x.Assignments)
            .Must(a => a.Count == 0 || a.Max(c => c.Date).DayNumber - a.Min(c => c.Date).DayNumber < MaxSpanDays)
            .WithMessage($"A roster change can cover at most {MaxSpanDays} days.");
        RuleForEach(x => x.Assignments).ChildRules(cell =>
        {
            cell.RuleFor(c => c.EmployeeId).NotEmpty();
            cell.RuleFor(c => c).Must(c => (c.ShiftId is not null) ^ c.IsWeekOff).WithName("shiftId")
                .WithMessage("Choose either a shift or a week off.");
            cell.RuleFor(c => c.Notes).SafeText(300);
        });
        RuleFor(x => x.OverrideReason).SafeText(1000);
        RuleFor(x => x.OverrideReason).Must(r => r!.Trim().Length >= RosterService.MinimumOverrideReason).When(x => !string.IsNullOrWhiteSpace(x.OverrideReason))
            .WithMessage(RosterService.OverrideReasonMessage);
        RuleFor(x => x.ChangeReason).SafeText(1000);
        RuleFor(x => x.ChangeReason).Must(r => r!.Trim().Length >= RosterPeriodRules.MinimumReason).When(x => !string.IsNullOrWhiteSpace(x.ChangeReason))
            .WithMessage(RosterService.ChangeReasonMessage);
    }
}

public sealed class CopyRosterWeekRequestValidator : AbstractValidator<CopyRosterWeekRequest>
{
    public CopyRosterWeekRequestValidator()
    {
        RuleFor(x => x.TargetWeekStart).NotEqual(x => x.SourceWeekStart).WithMessage("Choose a different week to copy into.");
        RuleFor(x => x.TargetWeekStart)
            .Must((x, target) => Math.Abs(target.DayNumber - x.SourceWeekStart.DayNumber) % 7 == 0)
            .WithMessage("Both weeks must start on the same weekday.");
        RuleFor(x => x.OverrideReason).SafeText(1000);
        RuleFor(x => x.OverrideReason).Must(r => r!.Trim().Length >= RosterService.MinimumOverrideReason).When(x => !string.IsNullOrWhiteSpace(x.OverrideReason))
            .WithMessage(RosterService.OverrideReasonMessage);
        RuleFor(x => x.ChangeReason).SafeText(1000);
        RuleFor(x => x.ChangeReason).Must(r => r!.Trim().Length >= RosterPeriodRules.MinimumReason).When(x => !string.IsNullOrWhiteSpace(x.ChangeReason))
            .WithMessage(RosterService.ChangeReasonMessage);
    }
}
