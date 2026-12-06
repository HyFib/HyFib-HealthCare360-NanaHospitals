namespace HyFib.HealthCare360.Modules.HR.Domain;

public enum AttendanceStatus
{
    Present = 0,
    Absent,
    HalfDay,
    Leave,
    Holiday,
    WeekOff,
    OnDuty,
}

[Flags]
public enum AttendanceFlags
{
    None = 0,
    Late = 1,
    EarlyExit = 2,

    /// <summary>Only one punch: the employee must regularise the missing in/out time.</summary>
    MissingPunch = 4,

    Overtime = 8,

    /// <summary>Worked on a holiday/week off (eligible for comp-off or holiday pay).</summary>
    WorkedOnOffDay = 16,

    /// <summary>No roster entry and no default shift, so late/early could not be judged.</summary>
    Unrostered = 32,

    /// <summary>Times come (partly) from an approved regularisation.</summary>
    Regularised = 64,

    /// <summary>No roster entry: the shift was read from the punches among the shifts the employee works (<see cref="ShiftDetector"/>).</summary>
    AutoShift = 128,

    /// <summary>
    /// The employee marked overtime with the terminal's overtime keys, and a punch closed it (OT-In, then OT-Out or any other
    /// punch: <see cref="OvertimeWindows.Pair"/>). Its minutes are worked time, united with the regular span so that none is
    /// counted twice; how many there were is <see cref="AttendanceDay.OvertimeWindowMinutes"/>.
    /// </summary>
    OvertimeWindow = 256,

    /// <summary>
    /// An OT-In with no punch after it to close it: when the overtime ended is not known, so its minutes are not counted until
    /// the return time is regularised. A missed-punch regularisation with that time adds a punch, which closes the window, so
    /// the correction is the ordinary one. The time before the OT-In still counts when the employee was in when it began.
    /// </summary>
    OvertimeUnclosed = 512,

    /// <summary>
    /// An OT-Out with no OT-In before it: the overtime is taken to have begun at the punch before it (the employee stayed on
    /// after the out-punch and pressed OT-Out going home). Its end was marked and its start was not, so the approvers check the
    /// start against what was asked for before they approve.
    /// </summary>
    OvertimeStartInferred = 1024,
}

/// <summary>
/// The computed attendance of one employee on one date. The day fractions (present, paid/unpaid leave, absent,
/// off) always add up to one and are what payroll uses for loss-of-pay, so the display status can stay simple.
/// Recomputed nightly from punches, roster, leave and holidays; locked once the month's payroll is locked.
/// Changes are not data-audited (they are derived); the regularisations that cause manual changes are.
/// </summary>
[NotAudited]
public sealed class AttendanceDay : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid EmployeeId { get; set; }
    public DateOnly Date { get; set; }
    public Guid? ShiftId { get; set; }

    /// <summary>
    /// On a rostered double duty, its other shifts: the day is planned on <see cref="ShiftId"/> with the time rules of all
    /// of them combined. Empty on any other day.
    /// </summary>
    public List<Guid> CombinedShiftIds { get; set; } = [];

    public AttendanceStatus Status { get; set; }
    public DateTimeOffset? FirstIn { get; set; }
    public DateTimeOffset? LastOut { get; set; }
    public int WorkedMinutes { get; set; }
    public int LateMinutes { get; set; }
    public int EarlyExitMinutes { get; set; }

    /// <summary>
    /// The minutes the terminal shows as overtime: worked beyond the shift's net minutes on a working day, every minute worked
    /// on a day off (<see cref="AttendanceCalculator"/>). The evidence that overtime asked for was worked.
    /// </summary>
    public int OvertimeMinutes { get; set; }

    /// <summary>
    /// Minutes inside the overtime windows the employee marked with the terminal's overtime keys and closed (their union): the
    /// overtime as marked, for reports. It is not added to <see cref="OvertimeMinutes"/>: a window inside the duty is part of
    /// the worked time already, and only what goes beyond the schedule is overtime.
    /// </summary>
    public int OvertimeWindowMinutes { get; set; }

    /// <summary>
    /// How far a working day fell short of its scheduled minutes beyond the shift's grace period, plus its unpaid leave; 0 on a
    /// day off and on duty. What staff paid by the hour lose at the hourly rate. Null on a day worked out before hours short were
    /// recorded (6 December 2026): not known, rather than none, so a payroll by the hour asks for the day to be worked out again
    /// instead of paying it as a full day.
    /// </summary>
    public int? ShortfallMinutes { get; set; }

    public decimal PresentDays { get; set; }
    public decimal PaidLeaveDays { get; set; }
    public decimal UnpaidLeaveDays { get; set; }
    public decimal AbsentDays { get; set; }
    public decimal OffDays { get; set; }
    public AttendanceFlags Flags { get; set; }
    public int PunchCount { get; set; }

    /// <summary>Payroll for the month is locked; automatic recomputation no longer changes this row.</summary>
    public bool IsLocked { get; set; }

    public DateTimeOffset ComputedAt { get; set; }

    /// <summary>Loss-of-pay fraction for this day (absence plus unpaid leave).</summary>
    public decimal LopDays => AbsentDays + UnpaidLeaveDays;

    /// <summary>Copies a calculation result, and the shift it was planned on, onto this row. Locked rows are left untouched.</summary>
    public Result Apply(AttendanceOutcome outcome, ShiftChoice? shift, Func<DateTime, DateTimeOffset> toUtc, int punchCount, DateTimeOffset now)
    {
        if (IsLocked)
        {
            return Error.Rule("attendance.locked", "Attendance for this date is locked because payroll has been locked.");
        }

        ShiftId = shift?.Id;
        CombinedShiftIds = [.. shift?.CombinedWith ?? []];
        Status = outcome.Status;
        FirstIn = outcome.FirstIn is { } firstIn ? toUtc(firstIn) : null;
        LastOut = outcome.LastOut is { } lastOut ? toUtc(lastOut) : null;
        WorkedMinutes = outcome.WorkedMinutes;
        LateMinutes = outcome.LateMinutes;
        EarlyExitMinutes = outcome.EarlyExitMinutes;
        OvertimeMinutes = outcome.OvertimeMinutes;
        OvertimeWindowMinutes = outcome.OvertimeWindowMinutes;
        ShortfallMinutes = outcome.ShortfallMinutes;
        PresentDays = outcome.PresentDays;
        PaidLeaveDays = outcome.PaidLeaveDays;
        UnpaidLeaveDays = outcome.UnpaidLeaveDays;
        AbsentDays = outcome.AbsentDays;
        OffDays = outcome.OffDays;
        Flags = outcome.Flags;
        PunchCount = punchCount;
        ComputedAt = now;
        return Result.Success();
    }
}
