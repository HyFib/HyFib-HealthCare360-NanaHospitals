namespace HyFib.HealthCare360.Modules.Quality.Domain;

public enum CapaType
{
    Corrective = 0,
    Preventive,
}

public enum CapaStatus
{
    Open = 0,
    InProgress,

    /// <summary>Done by the owner; awaiting an independent effectiveness check.</summary>
    Completed,

    /// <summary>Checked and found effective.</summary>
    Verified,
    Cancelled,
}

public enum CapaSource
{
    Incident = 0,
    Risk,
    Audit,
    Complaint,
    IndicatorBreach,
    Other,
}

/// <summary>
/// Corrective or preventive action (IRMS-04). The owner carries it out; someone else then checks that it actually
/// worked — an ineffective action goes back to the owner rather than being closed on paper.
/// </summary>
public sealed class Capa : AuditableEntity, IFacilityScoped
{
    /// <summary>
    /// Default wait before checking effectiveness, so the change has time to show results: also what the least wait is
    /// until the hospital sets <see cref="EffectivenessDelaySettingKey"/>.
    /// </summary>
    public const int DefaultEffectivenessDelayDays = 30;

    /// <summary>The hospital's (or a facility's) least number of days between completing an action and checking its effectiveness.</summary>
    public const string EffectivenessDelaySettingKey = "quality.capa.effectiveness_min_delay_days";

    public Guid FacilityId { get; set; }

    /// <summary>"{FAC}CAPA{YY}{SEQ:4}".</summary>
    public string CapaNumber { get; set; } = string.Empty;

    public CapaSource Source { get; set; }
    public Guid? IncidentId { get; set; }
    public Guid? RiskId { get; set; }
    public CapaType Type { get; set; }
    public string Action { get; set; } = string.Empty;
    public Guid OwnerUserId { get; set; }
    public DateOnly DueDate { get; set; }
    public CapaStatus Status { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>Who completed the action: a second person than this one checks its effectiveness.</summary>
    public Guid? CompletedByUserId { get; set; }
    public string? CompletionNote { get; set; }
    public DateOnly? EffectivenessCheckDue { get; set; }
    public bool? IsEffective { get; set; }
    public string? EffectivenessNote { get; set; }
    public Guid? VerifiedByUserId { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public string? CancelReason { get; set; }
    public int ReworkCount { get; set; }

    public bool IsOpen => Status is CapaStatus.Open or CapaStatus.InProgress;

    public bool IsOverdue(DateOnly today) => IsOpen && DueDate < today;

    public Result Start(DateTimeOffset now)
    {
        if (Status != CapaStatus.Open)
        {
            return Error.Rule("capa.not_open", "Only an open action can be started.");
        }

        Status = CapaStatus.InProgress;
        StartedAt = now;
        return Result.Success();
    }

    public Result Complete(string note, DateTimeOffset now, DateOnly today, Guid completedByUserId, int minDelayDays = DefaultEffectivenessDelayDays)
    {
        if (!IsOpen)
        {
            return Error.Rule("capa.not_open", "This action is not open.");
        }

        if (string.IsNullOrWhiteSpace(note))
        {
            return Error.Field("note", "Describe what was done.");
        }

        Status = CapaStatus.Completed;
        StartedAt ??= now;
        CompletedAt = now;
        CompletedByUserId = completedByUserId;
        CompletionNote = note.Trim();

        // A due date set while the action was open stays only when it is not earlier than the least wait allows.
        var earliest = today.AddDays(minDelayDays);
        EffectivenessCheckDue = EffectivenessCheckDue is { } planned && planned >= earliest ? planned : earliest;
        return Result.Success();
    }

    /// <summary>
    /// Sets the day the effectiveness is checked. Once the action is completed the day may not be before the completion date
    /// plus the least wait (<paramref name="completedOn"/>, the India date it was completed); an open action is held to it
    /// when it is completed.
    /// </summary>
    public Result ScheduleEffectivenessCheck(DateOnly due, DateOnly? completedOn, int minDelayDays)
    {
        if (completedOn is { } completed && Status == CapaStatus.Completed && due < completed.AddDays(minDelayDays))
        {
            return Error.Field("effectivenessCheckDue",
                $"The effectiveness check cannot be before {Format(completed.AddDays(minDelayDays))}: at least {minDelayDays} day(s) after the action was completed.");
        }

        EffectivenessCheckDue = due;
        return Result.Success();
    }

    /// <summary>
    /// Effectiveness check by someone other than the owner and than whoever completed the action, on or after <see cref="EffectivenessCheckDue"/> (the India date
    /// <paramref name="today"/>) when it is found effective: judged earlier it shows nothing. Not effective may be recorded at
    /// any time and sends the action back for rework.
    /// </summary>
    public Result Verify(bool effective, string note, Guid verifierUserId, DateTimeOffset now, DateOnly today)
    {
        if (Status != CapaStatus.Completed)
        {
            return Error.Rule("capa.not_completed", "Only a completed action can be checked for effectiveness.");
        }

        if (verifierUserId == OwnerUserId)
        {
            return Error.Forbidden("capa.self_verification", "The effectiveness check must be done by someone other than the action owner.");
        }

        // Who completed it is not on record (completed before HC360 kept it): nobody can be shown to be someone else.
        if (CompletedByUserId is null)
        {
            return Error.Rule("capa.completer_unknown",
                "Who completed this action is not on record, so nobody can be shown to check its effectiveness independently. Complete it again first.");
        }

        if (verifierUserId == CompletedByUserId)
        {
            return Error.Forbidden("capa.self_verification", "The effectiveness check must be done by someone other than the person who completed the action.");
        }

        if (string.IsNullOrWhiteSpace(note))
        {
            return Error.Field("note", "Record the evidence of effectiveness.");
        }

        // No check date means no day has been reached: the action cannot be confirmed effective until one is set.
        if (effective && (EffectivenessCheckDue is not { } due || today < due))
        {
            return Error.Rule("capa.effectiveness_too_early", EffectivenessCheckDue is { } day
                ? $"Effectiveness can be confirmed only from {Format(day)}: the change needs time to show results. Record \"not effective\" if it has already failed."
                : "Set the effectiveness check date first: effectiveness can be confirmed only from that day. Record \"not effective\" if it has already failed.");
        }

        IsEffective = effective;
        EffectivenessNote = note.Trim();
        VerifiedByUserId = verifierUserId;
        VerifiedAt = now;
        if (effective)
        {
            Status = CapaStatus.Verified;
        }
        else
        {
            Status = CapaStatus.InProgress;
            CompletedAt = null;
            CompletedByUserId = null;
            EffectivenessCheckDue = null;
            ReworkCount++;
        }

        return Result.Success();
    }

    private static string Format(DateOnly date) => date.ToString("dd MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

    public Result Cancel(string reason)
    {
        if (!IsOpen)
        {
            return Error.Rule("capa.not_open", "Only open actions can be cancelled.");
        }

        Status = CapaStatus.Cancelled;
        CancelReason = reason.Trim();
        return Result.Success();
    }
}
