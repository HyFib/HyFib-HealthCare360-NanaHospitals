using System.Net;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Features.Attendance;

public sealed record BiometricDeviceDto(
    Guid Id,
    string SerialNumber,
    string Name,
    string? Location,
    Guid? DepartmentId,
    string? Model,
    string? AllowedIpAddress,
    bool HasApiKey,
    bool IsActive,
    DateTimeOffset? LastPushAt,
    DateTimeOffset? LastHandshakeAt,
    string? LastIpAddress,
    bool IsOnline,
    uint Version,
    BiometricConnection Connection,
    string? PullAddress,
    int PullPort,
    int PullEveryMinutes,
    DateTimeOffset? LastPullAt,
    string? LastPullError,
    int? ClockOffsetSeconds,
    DateTimeOffset? OfflineSince,
    string? Firmware = null,
    string? ReportedModel = null,
    int? UserCount = null,
    int? UserCapacity = null,
    int? FingerprintCount = null,
    int? FingerprintCapacity = null,
    int? FaceCount = null,
    int? FaceCapacity = null,
    int? RecordCount = null,
    int? RecordCapacity = null,
    DateTimeOffset? InfoReadAt = null);

/// <summary>A person enrolled on a terminal, with the employee whose terminal PIN it is (none when no employee has it).</summary>
/// <param name="IsAdministrator">Enrols people or manages the terminal.</param>
/// <param name="IsDisabled">Switched off on the terminal: their punches are refused there.</param>
/// <param name="LeavingDate">The employee's last working day, once they have left: they should be removed from the terminal.</param>
/// <param name="UnmatchedPunches">Punches with this PIN that belong to no employee yet; linked when the PIN is assigned.</param>
public sealed record TerminalUserDto(
    string Pin,
    string? Name,
    bool IsAdministrator,
    bool IsDisabled,
    Guid? EmployeeId,
    string? EmployeeCode,
    string? EmployeeName,
    EmployeeStatus? EmployeeStatus,
    DateOnly? LeavingDate,
    int UnmatchedPunches);

/// <summary>
/// Someone expected to punch on a terminal who is not enrolled on it: working here, attendance tracked and in the
/// terminal's department when it has one.
/// </summary>
/// <param name="Pin">Their terminal PIN, to enrol them with; null when they have none yet.</param>
public sealed record NotEnrolledEmployeeDto(Guid EmployeeId, string EmployeeCode, string EmployeeName, string? Pin);

/// <summary>The people enrolled on a terminal, read from it now, and the staff who cannot punch there.</summary>
/// <param name="Error">Why the terminal could not be read, in words for HR staff.</param>
public sealed record TerminalUsersResult(
    bool Success,
    string? Error,
    DateTimeOffset ReadAt,
    IReadOnlyList<TerminalUserDto> Users,
    IReadOnlyList<NotEnrolledEmployeeDto> NotEnrolled);

/// <param name="Connection">Push (the terminal sends its punches) unless HC360 is to read it.</param>
/// <param name="PullAddress">A terminal HC360 reads: its IP address on the device network.</param>
public sealed record SaveBiometricDeviceRequest(
    string SerialNumber,
    string Name,
    string? Location,
    Guid? DepartmentId,
    string? Model,
    string? AllowedIpAddress,
    bool IsActive,
    uint? Version,
    BiometricConnection Connection = BiometricConnection.Push,
    string? PullAddress = null,
    int? PullPort = null,
    int? PullEveryMinutes = null);

/// <summary>
/// The device key is returned only once; HC360 stores just its hash. A terminal HC360 reads gets none (null): it
/// sends nothing.
/// </summary>
public sealed record DeviceKeyIssued(Guid DeviceId, string SerialNumber, string? ApiKey);

/// <summary>Training: the employee number to punch with on the simulated terminal.</summary>
public sealed record TrainingPunchRequest(string Pin);

/// <summary>Setting a terminal's clock: null error when it was set.</summary>
public sealed record TerminalClockResult(bool Success, string? Error);

public sealed record DevicePunchInput(string Pin, DateTimeOffset PunchedAt, PunchDirection? Direction, int? VerifyMode);

/// <summary>JSON punch upload for terminals/middleware that do not speak ADMS (headers X-Device-Serial and X-Device-Key).</summary>
public sealed record DevicePunchBatch(IReadOnlyList<DevicePunchInput> Punches);

public sealed record PunchDto(
    Guid Id,
    Guid? EmployeeId,
    string? EmployeeName,
    string Pin,
    DateTimeOffset PunchedAt,
    PunchDirection Direction,
    int? VerifyMode,
    PunchSource Source,
    string? DeviceName);

public sealed record UnmatchedPinDto(string Pin, int PunchCount, DateTimeOffset FirstPunchAt, DateTimeOffset LastPunchAt);

/// <param name="OvertimeMinutes">Worked beyond the schedule (<see cref="AttendanceDay.OvertimeMinutes"/>).</param>
/// <param name="OvertimeWindowMinutes">Minutes inside the closed windows marked with the terminal's OT-In and OT-Out keys
/// (<see cref="AttendanceDay.OvertimeWindowMinutes"/>). Not added to <paramref name="OvertimeMinutes"/>: a window inside the duty
/// is not overtime.</param>
/// <param name="ShortfallMinutes">How far the day fell short of its schedule (<see cref="AttendanceDay.ShortfallMinutes"/>):
/// null for a day worked out before short hours were recorded, which is not known rather than none.</param>
public sealed record AttendanceDayDto(
    Guid Id,
    Guid EmployeeId,
    string EmployeeCode,
    string EmployeeName,
    DateOnly Date,
    AttendanceStatus Status,
    string? ShiftCode,
    DateTimeOffset? FirstIn,
    DateTimeOffset? LastOut,
    int WorkedMinutes,
    int LateMinutes,
    int EarlyExitMinutes,
    int OvertimeMinutes,
    int OvertimeWindowMinutes,
    int? ShortfallMinutes,
    decimal PresentDays,
    decimal PaidLeaveDays,
    decimal UnpaidLeaveDays,
    decimal AbsentDays,
    decimal OffDays,
    AttendanceFlags Flags,
    int PunchCount,
    bool IsLocked);

/// <param name="NightShifts">Days worked on a night shift: the night-duty allowance.</param>
/// <param name="Shifts">Days worked on each shift, most first (<see cref="ShiftTally"/>).</param>
/// <param name="OvertimeWindowMinutes">The month's minutes inside closed OT-In/OT-Out windows.</param>
/// <param name="ShortfallMinutes">The month's minutes short of the schedule on the days where they are known: what staff paid by
/// the hour lose.</param>
/// <param name="ShortfallUnknownDays">The days worked out before short hours were recorded, whose shortfall is not known: worked
/// out again, they count.</param>
public sealed record AttendanceSummaryRow(
    Guid EmployeeId,
    string EmployeeCode,
    string EmployeeName,
    string? DepartmentName,
    int RecordedDays,
    decimal PresentDays,
    decimal PaidLeaveDays,
    decimal UnpaidLeaveDays,
    decimal AbsentDays,
    decimal OffDays,
    int LateDays,
    int LateMinutes,
    int OvertimeMinutes,
    int OvertimeWindowMinutes,
    int ShortfallMinutes,
    int ShortfallUnknownDays,
    int MissingPunchDays,
    int NightShifts,
    IReadOnlyList<ShiftDays> Shifts);

public sealed record ComputeAttendanceRequest(DateOnly From, DateOnly To, Guid? EmployeeId);

/// <param name="EmployeeDays">The employee-days written.</param>
/// <param name="SkippedMonths">The months of the range whose payroll is approved, paid or locked ("November 2026"): their days are
/// left as they are, since that month's pay is settled.</param>
public sealed record ComputeAttendanceResult(int EmployeeDays, IReadOnlyList<string> SkippedMonths);

/// <summary>The live attendance board: where everyone whose attendance is kept stands now, from the punches so far.</summary>
/// <param name="AsOf">When the board was worked out.</param>
/// <param name="Date">Today, in the hospital's time zone.</param>
/// <param name="Terminals">The facility's active terminals: punches made on one not heard from lately are not on the board yet.</param>
public sealed record AttendanceBoardDto(DateTimeOffset AsOf, DateOnly Date, IReadOnlyList<AttendanceBoardRow> Rows, IReadOnlyList<BoardTerminalDto> Terminals);

/// <param name="Date">The shift day shown: yesterday's while a night shift that began then is still running.</param>
/// <param name="IsShiftDetected">The shift was read from the punches (auto shift), not rostered.</param>
/// <param name="LastTerminal">The terminal of the latest punch; null when it is a corrected time.</param>
/// <param name="PunchCount">Punches of the day so far, a punch pressed twice counted once.</param>
/// <param name="LateMinutes">How late the arrival was, once past the grace period; while late and not in, how long since the shift began.</param>
public sealed record AttendanceBoardRow(
    Guid EmployeeId,
    string EmployeeCode,
    string EmployeeName,
    Guid? DepartmentId,
    string? DepartmentName,
    string? DesignationName,
    LiveStatus Status,
    DateOnly Date,
    DayKind DayKind,
    string? ShiftCode,
    string? ShiftName,
    DateTimeOffset? ShiftStart,
    DateTimeOffset? ShiftEnd,
    bool IsShiftDetected,
    DateTimeOffset? FirstIn,
    DateTimeOffset? LastPunch,
    string? LastTerminal,
    int PunchCount,
    int LateMinutes,
    int EarlyExitMinutes,
    decimal LeaveDays);

/// <param name="LastHeardAt">When the terminal last called in or was last read.</param>
public sealed record BoardTerminalDto(Guid Id, string Name, string? Location, BiometricConnection Connection, DateTimeOffset? LastHeardAt, bool IsOnline);

public sealed record RegularisationDto(
    Guid Id,
    Guid EmployeeId,
    string EmployeeCode,
    string EmployeeName,
    DateOnly Date,
    RegularisationKind Kind,
    TimeOnly? RequestedIn,
    TimeOnly? RequestedOut,
    string Reason,
    ApprovalStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DecidedAt,
    string? DecisionNote);

public sealed record RequestRegularisationRequest(DateOnly Date, RegularisationKind Kind, TimeOnly? RequestedIn, TimeOnly? RequestedOut, string Reason);

/// <summary>Approve/reject payload (a note is mandatory for rejections).</summary>
public sealed record DecisionRequest(string? Note);

public sealed class SaveBiometricDeviceRequestValidator : AbstractValidator<SaveBiometricDeviceRequest>
{
    public SaveBiometricDeviceRequestValidator()
    {
        RuleFor(x => x.SerialNumber).NotEmpty().Must(AdmsProtocol.IsValidSerial).WithMessage("Enter the serial number exactly as shown on the terminal.");
        RuleFor(x => x.Name).NotEmpty().SafeText(100);
        RuleFor(x => x.Location).SafeText(150);
        RuleFor(x => x.Model).SafeText(64);
        RuleFor(x => x.AllowedIpAddress)
            .Must(ip => string.IsNullOrWhiteSpace(ip) || IPAddress.TryParse(ip.Trim(), out _))
            .WithMessage("Enter a valid IP address.");
        // A terminal that pushes is known by its serial number, which is printed on it: its address must match too (R-5).
        RuleFor(x => x.AllowedIpAddress).NotEmpty().When(x => x.Connection == BiometricConnection.Push)
            .WithMessage("Enter the terminal's IP address: punches from any other address are refused.");
        RuleFor(x => x.Connection).IsInEnum();
        When(x => x.Connection == BiometricConnection.Pull, () =>
        {
            RuleFor(x => x.PullAddress)
                .Must(BiometricDevice.IsAllowedPullAddress)
                .WithMessage("Enter the terminal's IP address on the device network, for example 192.168.1.201.");
            RuleFor(x => x.PullPort).InclusiveBetween(1, 65535).When(x => x.PullPort is not null)
                .WithMessage("Enter the terminal's port, 4370 unless it was changed on the terminal.");
            RuleFor(x => x.PullEveryMinutes).InclusiveBetween(1, BiometricDevice.MaxPullMinutes).When(x => x.PullEveryMinutes is not null)
                .WithMessage($"Read the terminal every 1 to {BiometricDevice.MaxPullMinutes} minutes.");
        });
    }
}

public sealed class TrainingPunchRequestValidator : AbstractValidator<TrainingPunchRequest>
{
    public TrainingPunchRequestValidator() =>
        RuleFor(x => x.Pin).NotEmpty().Must(pin => ZkTecoAttLogParser.IsValidPin(pin?.Trim()))
            .WithMessage("Enter the employee's number on the terminal (letters and digits).");
}

public sealed class DevicePunchBatchValidator : AbstractValidator<DevicePunchBatch>
{
    public const int MaxPunches = 1000;

    public DevicePunchBatchValidator()
    {
        RuleFor(x => x.Punches).NotEmpty().Must(p => p.Count <= MaxPunches).WithMessage($"Send at most {MaxPunches} punches per request.");
        RuleForEach(x => x.Punches).ChildRules(punch =>
        {
            punch.RuleFor(p => p.Pin).Must(ZkTecoAttLogParser.IsValidPin).WithMessage("Invalid PIN.");
            punch.RuleFor(p => p.VerifyMode).InclusiveBetween(0, 255);
        });
    }
}

public sealed class ComputeAttendanceRequestValidator : AbstractValidator<ComputeAttendanceRequest>
{
    public ComputeAttendanceRequestValidator(TimeProvider time)
    {
        RuleFor(x => x.To).GreaterThanOrEqualTo(x => x.From).WithMessage("The end date is before the start date.");
        RuleFor(x => x.To)
            .Must((x, to) => to.DayNumber - x.From.DayNumber < AttendanceService.MaxRangeDays)
            .WithMessage($"Compute at most {AttendanceService.MaxRangeDays} days at a time.");
        RuleFor(x => x.To).Must(to => to <= time.LocalToday()).WithMessage("Attendance cannot be computed for future dates.");
    }
}

public sealed class RequestRegularisationRequestValidator : AbstractValidator<RequestRegularisationRequest>
{
    public RequestRegularisationRequestValidator(TimeProvider time)
    {
        RuleFor(x => x.Date).Must(d => d <= time.LocalToday()).WithMessage("You can regularise past days only.");
        RuleFor(x => x.Date).Must(d => d >= time.LocalToday().AddDays(-RegularisationService.MaxAgeDays))
            .WithMessage($"Requests must be raised within {RegularisationService.MaxAgeDays} days.");
        RuleFor(x => x)
            .Must(x => x.Kind != RegularisationKind.MissedPunch || x.RequestedIn is not null || x.RequestedOut is not null)
            .WithName("requestedIn").WithMessage("Enter the missed in-time and/or out-time.");
        RuleFor(x => x.Reason).NotEmpty().SafeText(500);
    }
}

public sealed class DecisionRequestValidator : AbstractValidator<DecisionRequest>
{
    public DecisionRequestValidator() => RuleFor(x => x.Note).SafeText(500);
}
