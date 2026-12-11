namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>What the overtime was for.</summary>
public enum OvertimeCategory
{
    Procedure = 0,
    Emergency,
    Camp,
    PatientTransfer,
    StaffCover,
    ShiftHandover,
    FestivalDuty,
    Other,
}

/// <summary>Where the overtime was worked.</summary>
public enum OvertimeLocation
{
    OnPremises = 0,

    /// <summary>Away from the hospital (a camp, an ambulance transfer): the place is named, as nobody can see it on the premises.</summary>
    OffPremises,
}

/// <summary>Where an overtime request stands. It is paid only when it is <see cref="Approved"/>.</summary>
public enum OvertimeStatus
{
    /// <summary>Waiting for the first approval, an Operations Department manager's.</summary>
    PendingOperations = 0,

    /// <summary>Operations approved it; waiting for the second and final approval, HR's.</summary>
    PendingHr,

    /// <summary>Both approved it: payroll pays it, up to what the reader proves.</summary>
    Approved,

    /// <summary>Refused at one of the two stages (<see cref="OvertimeRequest.RejectedAtStage"/>); a rejected request is applied for again, not reopened.</summary>
    Rejected,

    /// <summary>Withdrawn by whoever asked for it, or by the employee, before it was decided.</summary>
    Cancelled,
}

/// <summary>One of the two approvals an overtime request needs.</summary>
public enum OvertimeStage
{
    Operations = 0,
    Hr,
}

/// <summary>
/// An application for overtime, approved in two stages (maker-checker twice over): first by an Operations Department manager, who
/// knows the work was needed, then by HR, who answers for the cost. Both approvals are mandatory, and they must be two different
/// people, neither of whom asked for the overtime nor is the employee it is paid to. The rules are checked by user id, not by
/// role: the hospital administrator holds both permissions by default, and still needs a second person for the second stage.
/// <para>
/// The request is the permission to pay, not the proof of the work: payroll pays the smaller of the minutes approved here and
/// the minutes the attendance reader proves for the day, so an approval cannot pay for time nobody saw, and time the reader saw
/// but nobody approved is not paid either.
/// </para>
/// </summary>
public sealed class OvertimeRequest : AuditableEntity, IFacilityScoped
{
    /// <summary>The longest overtime one request covers, in minutes (16 hours, the longest the reader pairs one window for).</summary>
    public const int MaxMinutes = 960;

    /// <summary>The shortest overtime worth a request, in minutes: the attendance overtime threshold, below which the reader counts none.</summary>
    public const int MinMinutes = 30;

    /// <summary>How many days ahead overtime can be applied for (planned camps and transfers).</summary>
    public const int MaxDaysAhead = 31;

    public const int MinReasonLength = 10;
    public const int MaxReasonLength = 500;
    public const int MaxPlaceLength = 200;

    public Guid FacilityId { get; set; }
    public Guid EmployeeId { get; set; }

    /// <summary>The attendance day the overtime belongs to: a night overtime that runs past midnight belongs to the day it started.</summary>
    public DateOnly WorkDate { get; set; }

    /// <summary>Local (IST) time the overtime starts on <see cref="WorkDate"/>.</summary>
    public TimeOnly StartTime { get; set; }

    /// <summary>Local (IST) time it ends; an end at or before the start is on the following day.</summary>
    public TimeOnly EndTime { get; set; }

    /// <summary>Length of the overtime asked for, worked out when the request is raised.</summary>
    public int Minutes { get; set; }

    public OvertimeCategory Category { get; set; }
    public OvertimeLocation Location { get; set; }

    /// <summary>Where, for overtime away from the hospital.</summary>
    public string? Place { get; set; }

    public string Reason { get; set; } = string.Empty;
    public OvertimeStatus Status { get; set; }

    /// <summary>The user who asked for the overtime: the employee, or someone in HR on their behalf.</summary>
    public Guid RequestedByUserId { get; set; }

    public string RequestedByName { get; set; } = string.Empty;
    public DateTimeOffset RequestedAt { get; set; }

    /// <summary>Someone other than the employee asked for it.</summary>
    public bool RaisedOnBehalf { get; set; }

    public Guid? OperationsApproverUserId { get; set; }
    public string? OperationsApproverName { get; set; }
    public DateTimeOffset? OperationsDecidedAt { get; set; }
    public string? OperationsNote { get; set; }

    public Guid? HrApproverUserId { get; set; }
    public string? HrApproverName { get; set; }
    public DateTimeOffset? HrDecidedAt { get; set; }
    public string? HrNote { get; set; }

    /// <summary>The approval at which a rejected request was refused.</summary>
    public OvertimeStage? RejectedAtStage { get; set; }

    public string? RejectionReason { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public Guid? CancelledByUserId { get; set; }

    /// <summary>The local time the overtime starts.</summary>
    public DateTime StartsAt => WorkDate.ToDateTime(StartTime);

    /// <summary>The local time the overtime ends, a day later when it runs past midnight.</summary>
    public DateTime EndsAt => StartsAt.AddMinutes(Minutes);

    public bool IsPending => Status is OvertimeStatus.PendingOperations or OvertimeStatus.PendingHr;

    /// <summary>
    /// Minutes between <paramref name="start"/> and <paramref name="end"/> on the clock: an end at or before the start is the next
    /// day's, so 22:00 to 02:00 is four hours and an end equal to the start is a full day.
    /// </summary>
    public static int MinutesBetween(TimeOnly start, TimeOnly end) =>
        end > start ? (int)(end - start).TotalMinutes : (int)(TimeSpan.FromDays(1) - (start - end)).TotalMinutes;

    /// <summary>Whether overtime of <paramref name="minutes"/> from <paramref name="startsAt"/> overlaps this one, comparing the actual times.</summary>
    public bool Overlaps(DateTime startsAt, int minutes) => startsAt < EndsAt && StartsAt < startsAt.AddMinutes(minutes);

    /// <summary>
    /// Makes a request for overtime waiting for Operations. Refused when it is shorter than one payment block (and the 30-minute
    /// threshold the reader counts), longer than 16 hours, applied for more than the policy's days after the day worked or more than
    /// 31 days ahead, or away from the hospital without saying where.
    /// </summary>
    /// <param name="today">Today in the hospital's time zone (<see cref="Services.HrClock"/>).</param>
    public static Result<OvertimeRequest> Raise(
        Guid facilityId,
        Guid employeeId,
        DateOnly workDate,
        TimeOnly startTime,
        TimeOnly endTime,
        OvertimeCategory category,
        OvertimeLocation location,
        string? place,
        string? reason,
        Guid requestedByUserId,
        string requestedByName,
        bool onBehalf,
        OvertimeTerms terms,
        DateOnly today,
        DateTimeOffset now)
    {
        var minutes = MinutesBetween(startTime, endTime);
        var shortest = Math.Max(MinMinutes, terms.BlockMinutes);
        if (minutes < shortest)
        {
            return Error.Rule("overtime.too_short", $"Overtime is applied for in blocks of at least {shortest} minutes.");
        }

        if (minutes > MaxMinutes)
        {
            return Error.Rule("overtime.too_long", $"One request covers at most {MaxMinutes / 60} hours; raise another for the rest.");
        }

        if (today.DayNumber - workDate.DayNumber > terms.ApplyWithinDays)
        {
            return Error.Rule("overtime.too_late",
                $"Overtime is applied for within {terms.ApplyWithinDays} days of the day worked, so that month's pay can close. Ask HR to arrange it another way.");
        }

        if (workDate.DayNumber - today.DayNumber > MaxDaysAhead)
        {
            return Error.Rule("overtime.too_early", $"Overtime is applied for at most {MaxDaysAhead} days ahead.");
        }

        var trimmedPlace = string.IsNullOrWhiteSpace(place) ? null : place.Trim();
        if (location == OvertimeLocation.OffPremises && trimmedPlace is null)
        {
            return Error.Rule("overtime.place_required", "Say where the overtime is, as nobody at the hospital can see it.");
        }

        var trimmedReason = reason?.Trim() ?? string.Empty;
        if (trimmedReason.Length < MinReasonLength)
        {
            return Error.Field("reason", $"Give the reason in at least {MinReasonLength} characters.");
        }

        return new OvertimeRequest
        {
            FacilityId = facilityId,
            EmployeeId = employeeId,
            WorkDate = workDate,
            StartTime = startTime,
            EndTime = endTime,
            Minutes = minutes,
            Category = category,
            Location = location,
            Place = location == OvertimeLocation.OffPremises ? trimmedPlace : null,
            Reason = trimmedReason,
            Status = OvertimeStatus.PendingOperations,
            RequestedByUserId = requestedByUserId,
            RequestedByName = requestedByName,
            RequestedAt = now,
            RaisedOnBehalf = onBehalf,
        };
    }

    /// <summary>The first approval, Operations': moves a waiting request on to HR.</summary>
    public Result ApproveByOperations(Guid userId, string approverName, string? note, Guid? employeeUserId, DateTimeOffset now)
    {
        var check = CanDecide(OvertimeStatus.PendingOperations, userId, employeeUserId);
        if (check.IsFailure)
        {
            return check;
        }

        Status = OvertimeStatus.PendingHr;
        OperationsApproverUserId = userId;
        OperationsApproverName = approverName;
        OperationsDecidedAt = now;
        OperationsNote = Clean(note);
        return Result.Success();
    }

    /// <summary>Operations refuses a waiting request; the reason is kept and the employee is told.</summary>
    public Result RejectByOperations(Guid userId, string approverName, string? reason, Guid? employeeUserId, DateTimeOffset now)
    {
        var check = CanDecide(OvertimeStatus.PendingOperations, userId, employeeUserId);
        if (check.IsFailure)
        {
            return check;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Error.Field("reason", "Give a reason for rejecting the request.");
        }

        Status = OvertimeStatus.Rejected;
        RejectedAtStage = OvertimeStage.Operations;
        OperationsApproverUserId = userId;
        OperationsApproverName = approverName;
        OperationsDecidedAt = now;
        RejectionReason = reason.Trim();
        return Result.Success();
    }

    /// <summary>The second and final approval, HR's: the request can now be paid.</summary>
    public Result ApproveByHr(Guid userId, string approverName, string? note, Guid? employeeUserId, DateTimeOffset now)
    {
        var check = CanDecide(OvertimeStatus.PendingHr, userId, employeeUserId);
        if (check.IsFailure)
        {
            return check;
        }

        Status = OvertimeStatus.Approved;
        HrApproverUserId = userId;
        HrApproverName = approverName;
        HrDecidedAt = now;
        HrNote = Clean(note);
        return Result.Success();
    }

    /// <summary>HR refuses a request Operations approved; the reason is kept and the employee is told.</summary>
    public Result RejectByHr(Guid userId, string approverName, string? reason, Guid? employeeUserId, DateTimeOffset now)
    {
        var check = CanDecide(OvertimeStatus.PendingHr, userId, employeeUserId);
        if (check.IsFailure)
        {
            return check;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Error.Field("reason", "Give a reason for rejecting the request.");
        }

        Status = OvertimeStatus.Rejected;
        RejectedAtStage = OvertimeStage.Hr;
        HrApproverUserId = userId;
        HrApproverName = approverName;
        HrDecidedAt = now;
        RejectionReason = reason.Trim();
        return Result.Success();
    }

    /// <summary>
    /// Withdraws a request before it is decided. Only whoever asked for it, or the employee it is for, can: a manager who
    /// finds it wrong rejects it, with a reason, so that the refusal is on the record.
    /// </summary>
    public Result Cancel(Guid userId, Guid? employeeUserId, DateTimeOffset now)
    {
        if (!IsPending)
        {
            return Error.Rule("overtime.not_pending", "This request has already been decided or withdrawn.");
        }

        if (userId != RequestedByUserId && userId != employeeUserId)
        {
            return Error.Forbidden("overtime.cancel_forbidden", "Only whoever asked for this overtime, or the employee, can withdraw it.");
        }

        Status = OvertimeStatus.Cancelled;
        CancelledAt = now;
        CancelledByUserId = userId;
        return Result.Success();
    }

    /// <summary>
    /// The checks every decision shares, in the order a person would hit them: the request must be waiting at that stage; the one
    /// who asked for the overtime does not decide it (they would be approving their own request, or the cost they chose to
    /// incur); the employee does not decide their own pay; and, at HR's stage, the Operations approver does not decide it
    /// again (the second approval exists so that two people look at it, and one person approving twice is one look). All by user
    /// id, so holding several roles does not get round them.
    /// </summary>
    private Result CanDecide(OvertimeStatus expected, Guid userId, Guid? employeeUserId)
    {
        if (Status != expected)
        {
            return Error.Rule("overtime.not_pending", "This request is not waiting for that approval: it has been decided, withdrawn or is at the other stage.");
        }

        if (userId == RequestedByUserId)
        {
            return Error.Forbidden("overtime.self", "You asked for this overtime, so someone else approves it.");
        }

        if (employeeUserId is { } employee && userId == employee)
        {
            return Error.Forbidden("overtime.own", "Your own overtime is approved by others.");
        }

        if (expected == OvertimeStatus.PendingHr && OperationsApproverUserId == userId)
        {
            return Error.Forbidden("overtime.same_approver", "You approved this overtime for Operations, so a different person approves it for HR.");
        }

        return Result.Success();
    }

    private static string? Clean(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim();
}

/// <summary>What a reconciliation of a day's overtime finds wrong, for HR to follow up before payroll.</summary>
public enum OvertimeExceptionKind
{
    /// <summary>The reader proves at least a block of overtime and nobody applied for it: it will not be paid.</summary>
    Unapproved = 0,

    /// <summary>Overtime was approved for a day that was worked out, and the reader proves none: nothing will be paid.</summary>
    NoEvidence,

    /// <summary>More was approved than the reader proves: only what is proved will be paid.</summary>
    ShortOfApproved,

    /// <summary>A request for the day is still waiting for an approval.</summary>
    Pending,

    /// <summary>
    /// The reader shows an OT-In that nothing closed: its minutes are not counted until the return time is corrected (a
    /// missed-punch regularisation), so the day proves less than was worked.
    /// </summary>
    Unclosed,
}

/// <summary>One employee-day of a reconciliation: what the reader proves, what was approved and waits, and what will be paid.</summary>
public sealed record OvertimeDayReconciliation(int EvidencedMinutes, int ApprovedMinutes, int PendingMinutes, int PayableMinutes, IReadOnlyList<OvertimeExceptionKind> Exceptions);

/// <summary>
/// Sets the overtime the reader proves for a day against the overtime approved for it, before payroll: the same arithmetic
/// payroll pays on (the smaller of the two, in whole blocks), so HR sees what will happen and can fix it while the month is open.
/// </summary>
public static class OvertimeReconciliation
{
    /// <summary><paramref name="minutes"/> rounded down to a whole number of <paramref name="blockMinutes"/>; a part block is not paid.</summary>
    public static int FloorToBlock(int minutes, int blockMinutes) =>
        blockMinutes <= 0 ? Math.Max(0, minutes) : Math.Max(0, minutes) / blockMinutes * blockMinutes;

    /// <summary>
    /// The overtime of an employee-day that is paid: the smaller of the minutes approved and the minutes the attendance proves,
    /// rounded down to the block. The one rule the reconciliation and the payroll (<see cref="OvertimePay"/>) both use, so the
    /// two can never disagree.
    /// </summary>
    public static int Payable(int approvedMinutes, int evidencedMinutes, int blockMinutes) =>
        FloorToBlock(Math.Min(approvedMinutes, evidencedMinutes), blockMinutes);

    /// <param name="computed">The day's attendance was worked out (a day not yet worked out has no evidence either way).</param>
    /// <param name="evidencedMinutes">The overtime the attendance of the day proves.</param>
    /// <param name="approvedMinutes">Minutes of the day's fully approved requests.</param>
    /// <param name="pendingMinutes">Minutes of the day's requests still waiting for an approval.</param>
    /// <param name="blockMinutes">The payment block of the terms in force on the day.</param>
    /// <param name="unclosed">The day has an OT-In nothing closed (<see cref="AttendanceFlags.OvertimeUnclosed"/>).</param>
    public static OvertimeDayReconciliation Reconcile(bool computed, int evidencedMinutes, int approvedMinutes, int pendingMinutes, int blockMinutes, bool unclosed = false)
    {
        var exceptions = new List<OvertimeExceptionKind>();
        if (unclosed)
        {
            exceptions.Add(OvertimeExceptionKind.Unclosed);
        }

        if (evidencedMinutes >= Math.Max(1, blockMinutes) && approvedMinutes == 0 && pendingMinutes == 0)
        {
            exceptions.Add(OvertimeExceptionKind.Unapproved);
        }

        if (approvedMinutes > 0 && computed && evidencedMinutes == 0)
        {
            exceptions.Add(OvertimeExceptionKind.NoEvidence);
        }

        if (approvedMinutes > evidencedMinutes && evidencedMinutes > 0)
        {
            exceptions.Add(OvertimeExceptionKind.ShortOfApproved);
        }

        if (pendingMinutes > 0)
        {
            exceptions.Add(OvertimeExceptionKind.Pending);
        }

        return new OvertimeDayReconciliation(evidencedMinutes, approvedMinutes, pendingMinutes, Payable(approvedMinutes, evidencedMinutes, blockMinutes), exceptions);
    }
}
