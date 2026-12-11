using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Features.Overtime;

/// <summary>
/// What the attendance reader proves for the day an overtime request is read on, from the day's attendance. Overtime is paid
/// up to the smaller of the minutes approved and the minutes proved here, so an approver sees both side by side.
/// </summary>
/// <param name="Computed">The day's attendance was worked out; when it is not, the other fields are zero and prove nothing either way.</param>
/// <param name="WorkedMinutes">Minutes worked on the day, the regular span and the overtime windows together.</param>
/// <param name="OvertimeMinutes">The overtime the day's attendance proves.</param>
/// <param name="Flags">
/// The day's attendance flags: late, overtime, an overtime window marked with OT-In and OT-Out, an OT-In never closed, an
/// overtime start inferred because no OT-In was pressed.
/// </param>
/// <param name="OvertimeWindowMinutes">
/// The minutes inside the overtime windows marked on the terminal and closed (OT-In to OT-Out): the overtime as the employee
/// marked it. Part of <paramref name="WorkedMinutes"/>; only what goes beyond the schedule is <paramref name="OvertimeMinutes"/>.
/// </param>
/// <param name="Date">
/// The attendance day all this is read from, when it is not the day the request starts: the night shift's day, for overtime
/// the morning after it (<see cref="OvertimeDays"/>). Absent when it is the request's own day.
/// </param>
public sealed record OvertimeEvidenceDto(bool Computed, int WorkedMinutes, int OvertimeMinutes, AttendanceFlags Flags, int OvertimeWindowMinutes = 0, DateOnly? Date = null);

/// <summary>
/// What paid an overtime request (<see cref="OvertimeSettlement"/>): the payroll whose approval settled it, or the employee's full and
/// final settlement.
/// </summary>
/// <param name="PayrollRunId">The payroll that paid it; none when the full and final settlement did.</param>
/// <param name="Year">The payroll's month; for the full and final settlement, the month of the last working day.</param>
public sealed record OvertimePaidInDto(Guid? PayrollRunId, int Year, int Month);

/// <summary>An overtime request with who asked, who decided each stage, the reader's evidence for its day, and where it was paid.</summary>
/// <param name="PaidIn">
/// The payroll that paid it, or the employee's full and final settlement; none while neither has (a request whose day proves
/// nothing is never paid).
/// </param>
public sealed record OvertimeRequestDto(
    Guid Id,
    Guid EmployeeId,
    string EmployeeCode,
    string EmployeeName,
    string? DepartmentName,
    DateOnly WorkDate,
    TimeOnly StartTime,
    TimeOnly EndTime,
    int Minutes,
    OvertimeCategory Category,
    OvertimeLocation Location,
    string? Place,
    string Reason,
    OvertimeStatus Status,
    string RequestedByName,
    DateTimeOffset RequestedAt,
    bool RaisedOnBehalf,
    string? OperationsApproverName,
    DateTimeOffset? OperationsDecidedAt,
    string? OperationsNote,
    string? HrApproverName,
    DateTimeOffset? HrDecidedAt,
    string? HrNote,
    OvertimeStage? RejectedAtStage,
    string? RejectionReason,
    DateTimeOffset? CancelledAt,
    OvertimeEvidenceDto Evidence,
    uint Version,
    OvertimePaidInDto? PaidIn = null);

/// <summary>The fields of an application for overtime, as the employee, and HR on their behalf, send them.</summary>
public interface IOvertimeApplication
{
    DateOnly WorkDate { get; }
    TimeOnly StartTime { get; }
    TimeOnly EndTime { get; }
    OvertimeCategory Category { get; }
    OvertimeLocation Location { get; }
    string? Place { get; }
    string Reason { get; }
}

/// <summary>
/// An employee's application for their own overtime. The day is the attendance day it started on; an end at or before the start
/// is the next morning's.
/// </summary>
public sealed record RaiseOvertimeRequest(
    DateOnly WorkDate, TimeOnly StartTime, TimeOnly EndTime, OvertimeCategory Category, OvertimeLocation Location, string? Place, string Reason) : IOvertimeApplication;

/// <summary>HR's application for an employee's overtime (the employee cannot, or forgot); it still needs both approvals.</summary>
public sealed record RaiseOvertimeOnBehalfRequest(
    Guid EmployeeId, DateOnly WorkDate, TimeOnly StartTime, TimeOnly EndTime, OvertimeCategory Category, OvertimeLocation Location, string? Place, string Reason) : IOvertimeApplication;

/// <summary>Approval of one stage; the note is optional.</summary>
public sealed record OvertimeApproveRequest(string? Note);

/// <summary>Rejection of one stage; the reason is kept with the request and told to the employee.</summary>
public sealed record OvertimeRejectRequest(string Reason);

public sealed record OvertimeTermsDto(decimal StandardMonthlyHours, decimal RateMultiplier, int BlockMinutes, int ApplyWithinDays, int StandardDayMinutes);

/// <summary>A saved version of a facility's overtime terms.</summary>
public sealed record OvertimePolicyDto(
    Guid Id, DateOnly EffectiveFrom, decimal StandardMonthlyHours, decimal RateMultiplier, int BlockMinutes, int ApplyWithinDays, string? Notes, DateTimeOffset CreatedAt, uint Version);

/// <summary>The defaults, the terms in force today, and the versions saved, by their effective dates.</summary>
public sealed record OvertimePoliciesDto(OvertimeTermsDto Default, OvertimeTermsDto InForce, DateOnly Today, IReadOnlyList<OvertimePolicyDto> Versions);

/// <summary>
/// A new version of the overtime terms from <see cref="EffectiveFrom"/> (the first of a month). A version is added and never edited;
/// to change the terms add a later one.
/// </summary>
public sealed record AddOvertimePolicyRequest(DateOnly EffectiveFrom, decimal StandardMonthlyHours, decimal RateMultiplier, int BlockMinutes, int ApplyWithinDays, string? Notes);

/// <summary>One employee-day of the reconciliation (see <see cref="OvertimeReconciliation"/>).</summary>
/// <param name="Flags">The day's attendance flags: an OT-In never closed, an overtime start inferred, and the rest.</param>
public sealed record OvertimeReconciliationDayDto(
    DateOnly Date,
    bool Computed,
    int EvidencedMinutes,
    int ApprovedMinutes,
    int PendingMinutes,
    int PayableMinutes,
    IReadOnlyList<OvertimeExceptionKind> Exceptions,
    AttendanceFlags Flags = AttendanceFlags.None);

public sealed record OvertimeReconciliationTotalsDto(int Days, int EvidencedMinutes, int ApprovedMinutes, int PendingMinutes, int PayableMinutes, int ExceptionDays);

public sealed record OvertimeReconciliationEmployeeDto(
    Guid EmployeeId, string EmployeeCode, string EmployeeName, OvertimeReconciliationTotalsDto Totals, IReadOnlyList<OvertimeReconciliationDayDto> Days);

/// <summary>A month's overtime, employee by employee and day by day, evidence against approvals, with totals.</summary>
public sealed record OvertimeReconciliationDto(int Year, int Month, IReadOnlyList<OvertimeReconciliationEmployeeDto> Employees, OvertimeReconciliationTotalsDto Totals);

/// <summary>The checks an application for overtime gets, whoever sends it. The domain repeats the ones that are its rules.</summary>
public abstract class OvertimeApplicationValidator<T> : AbstractValidator<T>
    where T : IOvertimeApplication
{
    protected OvertimeApplicationValidator(TimeProvider time)
    {
        RuleFor(x => x.WorkDate)
            .Must(d => d <= time.LocalToday().AddDays(OvertimeRequest.MaxDaysAhead))
            .WithMessage($"Overtime is applied for at most {OvertimeRequest.MaxDaysAhead} days ahead.");
        RuleFor(x => x.WorkDate)
            .Must(d => d >= time.LocalToday().AddDays(-OvertimeTerms.MaxApplyWithinDays))
            .WithMessage($"Overtime is applied for within {OvertimeTerms.MaxApplyWithinDays} days of the day worked at the most.");
        RuleFor(x => x).Must(x => x.StartTime != x.EndTime).WithMessage("Overtime ends at a different time than it starts.");
        RuleFor(x => x.Category).IsInEnum();
        RuleFor(x => x.Location).IsInEnum();
        RuleFor(x => x.Place).SafeText(OvertimeRequest.MaxPlaceLength);
        RuleFor(x => x.Place).NotEmpty().When(x => x.Location == OvertimeLocation.OffPremises).WithMessage("Say where the overtime is.");
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(OvertimeRequest.MinReasonLength).SafeText(OvertimeRequest.MaxReasonLength);
    }
}

public sealed class RaiseOvertimeRequestValidator(TimeProvider time) : OvertimeApplicationValidator<RaiseOvertimeRequest>(time);

public sealed class RaiseOvertimeOnBehalfRequestValidator : OvertimeApplicationValidator<RaiseOvertimeOnBehalfRequest>
{
    public RaiseOvertimeOnBehalfRequestValidator(TimeProvider time)
        : base(time) => RuleFor(x => x.EmployeeId).NotEmpty();
}

public sealed class OvertimeApproveRequestValidator : AbstractValidator<OvertimeApproveRequest>
{
    public OvertimeApproveRequestValidator() => RuleFor(x => x.Note).SafeText(500);
}

public sealed class OvertimeRejectRequestValidator : AbstractValidator<OvertimeRejectRequest>
{
    public OvertimeRejectRequestValidator() => RuleFor(x => x.Reason).NotEmpty().MinimumLength(OvertimeRequest.MinReasonLength).SafeText(500);
}

public sealed class AddOvertimePolicyRequestValidator : AbstractValidator<AddOvertimePolicyRequest>
{
    public AddOvertimePolicyRequestValidator()
    {
        RuleFor(x => x.EffectiveFrom).Must(d => d.Day == 1).WithMessage("Use the first day of the month the terms take effect.");
        RuleFor(x => x.StandardMonthlyHours).InclusiveBetween(100m, 300m);
        RuleFor(x => x.RateMultiplier).InclusiveBetween(1.0m, 4.0m);
        RuleFor(x => x.BlockMinutes).Must(OvertimeTerms.AllowedBlocks.Contains).WithMessage("Pay overtime in blocks of 1, 5, 10, 15, 30 or 60 minutes.");
        RuleFor(x => x.ApplyWithinDays).InclusiveBetween(0, 31);
        RuleFor(x => x.Notes).SafeText(500);
    }
}
