namespace HyFib.HealthCare360.Modules.Quality.Domain;

/// <summary>
/// Facts about an incident's investigation and CAPAs that the workflow needs. <paramref name="CapaCount"/> counts the actions
/// not cancelled; <paramref name="OpenCapaCount"/> those still open or sent back for rework; <paramref name="AwaitingCheckCount"/>
/// those completed whose effectiveness nobody has yet checked (NABH: an action closes only on verified effectiveness).
/// </summary>
public sealed record IncidentProgress(bool RcaCompleted, int CapaCount, int OpenCapaCount, int AwaitingCheckCount = 0)
{
    public static IncidentProgress None { get; } = new(false, 0, 0);

    /// <summary>
    /// Works the facts out from the statuses of the actions raised for the incident: a cancelled action counts for nothing, one
    /// open or in progress (an action sent back for rework is in progress again) is open, one completed waits for its check, and
    /// only a verified one is done.
    /// </summary>
    public static IncidentProgress From(bool rcaCompleted, IEnumerable<CapaStatus> capaStatuses)
    {
        var counted = capaStatuses.Where(s => s != CapaStatus.Cancelled).ToList();
        return new IncidentProgress(rcaCompleted, counted.Count, counted.Count(s => s is CapaStatus.Open or CapaStatus.InProgress),
            counted.Count(s => s == CapaStatus.Completed));
    }
}

/// <summary>
/// The NABH incident review path (IRMS-03/04):
/// Reported → UnderReview → Investigation (RCA) → CapaInProgress → Closed, with short cuts where appropriate
/// (a duplicate report closes straight away; a minor event can go from review to CAPA or closure) and reopening.
/// Sentinel events can only be closed after a completed root-cause analysis, from any status (Reported included), and
/// nothing moves to CAPA without a CAPA. Closing a sentinel event, and re-grading one so it is no longer sentinel, also wait
/// for a second person (<see cref="Services.IncidentService"/>).
/// </summary>
public static class IncidentWorkflow
{
    private static readonly Dictionary<IncidentStatus, IncidentStatus[]> Allowed = new()
    {
        [IncidentStatus.Reported] = [IncidentStatus.UnderReview, IncidentStatus.Closed],
        [IncidentStatus.UnderReview] = [IncidentStatus.Investigation, IncidentStatus.CapaInProgress, IncidentStatus.Closed],
        [IncidentStatus.Investigation] = [IncidentStatus.CapaInProgress, IncidentStatus.Closed],
        [IncidentStatus.CapaInProgress] = [IncidentStatus.Investigation, IncidentStatus.Closed],
        [IncidentStatus.Closed] = [IncidentStatus.UnderReview],
    };

    public static IReadOnlyList<IncidentStatus> NextStates(IncidentStatus current) => Allowed[current];

    public static Result CanMove(IncidentStatus from, IncidentStatus to, bool isSentinel, IncidentProgress progress, string? note)
    {
        if (!Allowed[from].Contains(to))
        {
            return Error.Rule("incident.invalid_transition", $"An incident cannot move from {from} to {to}.");
        }

        if (to == IncidentStatus.Closed && string.IsNullOrWhiteSpace(note))
        {
            return Error.Field("note", "Summarise the outcome before closing the incident.");
        }

        if (from == IncidentStatus.Closed && string.IsNullOrWhiteSpace(note))
        {
            return Error.Field("note", "Give the reason for reopening the incident.");
        }

        if (from == IncidentStatus.Investigation && to is IncidentStatus.CapaInProgress or IncidentStatus.Closed && !progress.RcaCompleted)
        {
            return Error.Rule("incident.rca_incomplete", "Complete the root-cause analysis first.");
        }

        // A sentinel or never event closes only on its completed analysis, from wherever it stands: closing one straight from
        // "Reported" (once the way to close a duplicate) would let one person close it unexamined (MAKER-CHECKER.md, slice 14).
        // A duplicate of a sentinel report is closed after a second person agrees it is not sentinel (a downgrade).
        if (to == IncidentStatus.Closed && isSentinel && !progress.RcaCompleted)
        {
            return Error.Rule("incident.sentinel_needs_rca", from == IncidentStatus.Reported
                ? "A sentinel event cannot be closed straight from Reported: record and complete its root-cause analysis first."
                : "A sentinel event can be closed only after a completed root-cause analysis.");
        }

        if (to == IncidentStatus.CapaInProgress && progress.CapaCount == 0)
        {
            return Error.Rule("incident.no_capa", "Add at least one corrective or preventive action first.");
        }

        if (to == IncidentStatus.Closed && progress.OpenCapaCount > 0)
        {
            return Error.Rule("incident.capa_open", $"{progress.OpenCapaCount} corrective/preventive action(s) are still open or sent back for rework.");
        }

        if (to == IncidentStatus.Closed && progress.AwaitingCheckCount > 0)
        {
            return Error.Rule("incident.capa_unverified",
                $"{progress.AwaitingCheckCount} corrective/preventive action(s) are completed but wait for their effectiveness check: close the incident once each is verified effective.");
        }

        return Result.Success();
    }
}

/// <summary>Which incidents are sentinel events (immediate escalation and mandatory RCA).</summary>
public static class SentinelRules
{
    public static bool IsSentinel(IncidentSeverity severity, SentinelEventKind? kind, bool flagged) =>
        flagged || kind is not null || severity is IncidentSeverity.Severe or IncidentSeverity.Death;

    public static string? Reason(IncidentSeverity severity, SentinelEventKind? kind, bool flagged) =>
        severity == IncidentSeverity.Death ? "Death"
        : kind is { } never ? $"Never event: {never}"
        : severity == IncidentSeverity.Severe ? "Severe harm"
        : flagged ? "Flagged as sentinel"
        : null;
}
