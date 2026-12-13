namespace HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;

/// <summary>
/// A doctor's EMR order for dialysis (<c>ServiceOrderPlaced</c>, category Dialysis): a request on the dialysis board until the
/// unit has booked its sessions. A session booked for it names it (<see cref="DialysisSession.OrderId"/>); the order line goes
/// In progress when the first of them starts and is completed once the sessions ordered are done. Each session is charged as
/// it is completed, as any session is: the order charges nothing. Cancelling the line in the EMR cancels the request and the
/// sessions booked for it that have not started.
/// </summary>
public sealed class DialysisOrder : AuditableEntity, IFacilityScoped
{
    public const int MaxNotes = 1000;
    public const int MaxCancelReason = 500;

    public Guid FacilityId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? VisitId { get; set; }
    public Guid? AdmissionId { get; set; }

    /// <summary>The EMR order line (unique: makes the order handler idempotent).</summary>
    public Guid OrderItemId { get; set; }

    public string OrderNumber { get; set; } = string.Empty;
    public Guid ServiceItemId { get; set; }
    public string ServiceName { get; set; } = string.Empty;

    /// <summary>The sessions the doctor ordered: the order line's quantity, at least 1.</summary>
    public int SessionsOrdered { get; set; }

    public Guid? OrderedByPractitionerId { get; set; }
    public OrderPriority Priority { get; set; }

    /// <summary>The doctor's clinical notes on the order.</summary>
    public string? Notes { get; set; }

    public DateTimeOffset OrderedAt { get; set; }
    public DialysisOrderStatus Status { get; set; }

    /// <summary>When the first of its sessions started: the order line went In progress then.</summary>
    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }
    public string? CancelReason { get; set; }

    public bool IsOpen => Status == DialysisOrderStatus.Open;

    /// <summary>
    /// A session may be booked for the order while it is open and fewer than the sessions ordered are booked, running or given
    /// (<paramref name="sessionsBooked"/>): a cancelled or missed session gives its place back.
    /// </summary>
    public Result CanBook(int sessionsBooked)
    {
        if (!IsOpen)
        {
            return Error.Rule("dialysis.order_closed", Status == DialysisOrderStatus.Completed
                ? $"Dialysis order {OrderNumber} is complete: every session ordered has been given. A further session needs a new order."
                : $"Dialysis order {OrderNumber} was cancelled in the EMR.");
        }

        return sessionsBooked >= SessionsOrdered
            ? Error.Rule("dialysis.order_fully_booked",
                $"All {SessionsOrdered} session(s) ordered on {OrderNumber} are booked or given. Book this session without the order, or ask for a new one.")
            : Result.Success();
    }

    /// <summary>One of its sessions started: the first to start tells the EMR the work has begun.</summary>
    public void SessionStarted(DateTimeOffset at)
    {
        if (!IsOpen || StartedAt is not null)
        {
            return;
        }

        StartedAt = at;
        Raise(new ServiceOrderStarted(OrderItemId, PatientId, at));
    }

    /// <summary>
    /// One of its sessions was completed, <paramref name="sessionsDone"/> with it: once the sessions ordered are done the order
    /// is complete, and so is its line in the EMR, with that session's number as its reference.
    /// </summary>
    public void SessionCompleted(int sessionsDone, string sessionNumber, DateTimeOffset at)
    {
        if (!IsOpen || sessionsDone < SessionsOrdered)
        {
            return;
        }

        Status = DialysisOrderStatus.Completed;
        ClosedAt = at;
        Raise(new ServiceOrderCompleted(OrderItemId, PatientId, at, sessionNumber));
    }

    /// <summary>The order line was cancelled in the EMR. False when the order was already closed, and nothing changes.</summary>
    public bool Cancel(string reason, DateTimeOffset at)
    {
        if (!IsOpen)
        {
            return false;
        }

        var why = reason.Trim();
        Status = DialysisOrderStatus.Cancelled;
        CancelReason = why.Length > MaxCancelReason ? why[..MaxCancelReason] : why;
        ClosedAt = at;
        return true;
    }
}
