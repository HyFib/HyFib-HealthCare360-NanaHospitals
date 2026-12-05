namespace HyFib.HealthCare360.Modules.HR.Domain;

public enum RosterSwapKind
{
    /// <summary>Two colleagues exchange their duties: the colleague agrees, then HR approves.</summary>
    Swap = 0,

    /// <summary>Someone asks for a different duty (or a week off) on a day of their own: HR approves.</summary>
    Change,
}

public enum RosterSwapStatus
{
    /// <summary>A swap waiting for the colleague to agree.</summary>
    AwaitingColleague = 0,

    /// <summary>The colleague said no.</summary>
    Declined,

    /// <summary>Waiting for HR's approval (in the approvals inbox).</summary>
    AwaitingApproval,

    /// <summary>HR approved it, and the roster was changed: a revision of the period.</summary>
    Approved,

    /// <summary>HR refused it.</summary>
    Rejected,

    /// <summary>The person who asked took it back.</summary>
    Cancelled,

    /// <summary>Not decided in time (the day passed, or the approval expired), or the roster could no longer be changed as asked.</summary>
    Lapsed,
}

/// <summary>
/// A request from a member of staff (ROS-06) to swap a duty of a published roster with a colleague, or to change one of
/// their own. A swap exchanges the two people's whole days: the requester's day (<see cref="RequesterDate"/>) and the
/// colleague's (<see cref="ColleagueDate"/>, the same day or another). The colleague agrees, then HR approves through the
/// approvals inbox (<see cref="ApprovalId"/>); the approved change is a revision of the period, and both are told.
/// </summary>
public sealed class RosterSwapRequest : AuditableEntity, IFacilityScoped
{
    public const int MaxReason = 500;

    public Guid FacilityId { get; set; }
    public RosterSwapKind Kind { get; set; }

    /// <summary>The employee who asked.</summary>
    public Guid RequesterId { get; set; }

    /// <summary>The requester's cell the request is about, and its day and duty when asked.</summary>
    public Guid RequesterEntryId { get; set; }

    public DateOnly RequesterDate { get; set; }
    public string RequesterDuty { get; set; } = string.Empty;

    /// <summary>For a swap: the colleague, their cell, and its day and duty when asked.</summary>
    public Guid? ColleagueId { get; set; }

    public Guid? ColleagueEntryId { get; set; }
    public DateOnly? ColleagueDate { get; set; }
    public string? ColleagueDuty { get; set; }

    /// <summary>For a change: the shift asked for, or none for a week off (<see cref="RequestedDuty"/> says which).</summary>
    public Guid? RequestedShiftId { get; set; }

    public string? RequestedDuty { get; set; }

    public string Reason { get; set; } = string.Empty;
    public RosterSwapStatus Status { get; set; }

    /// <summary>The approval HR decides, once the colleague agreed (at once for a change).</summary>
    public Guid? ApprovalId { get; set; }

    /// <summary>When the colleague agreed or said no, and what they said.</summary>
    public DateTimeOffset? RespondedAt { get; set; }

    public string? ResponseNote { get; set; }

    /// <summary>The days the request is about.</summary>
    public IEnumerable<DateOnly> Dates => ColleagueDate is { } other && other != RequesterDate ? [RequesterDate, other] : [RequesterDate];
}
