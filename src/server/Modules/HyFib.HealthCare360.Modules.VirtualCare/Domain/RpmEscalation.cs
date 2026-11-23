namespace HyFib.HealthCare360.Modules.VirtualCare.Domain;

/// <summary>
/// The escalation ladder of a critical alert nobody acknowledges (RPM-03). The care team is paged when the alert is raised
/// (level 0). Left open, neither acknowledged nor resolved, for the facility's escalation time (<c>rpm.alertEscalationMinutes</c>,
/// 15 minutes unless set), it goes to the head of the primary clinician's department (level 1); left open for that time
/// again, to the facility's escalation contacts, the holders of <c>rpm.alerts.escalation</c> (level 2, the last). Each level
/// after the first reaches someone the alert has not reached already: the head of department is not one of the care team
/// paged when it was raised, and the escalation contacts are the facility's oversight of clinical operations (the hospital
/// administrator by default), not the people who handle alerts day to day. Where nobody holds the permission in the
/// facility, the last level falls back to the holders of <c>rpm.alerts.manage</c>.
/// <para>
/// Each level falls due a whole number of escalation times after the alert was raised (a warning that turns critical is
/// raised again then, and climbs from there), so a job that was stopped catches up by going straight to the level due. An
/// alert raised more than a day ago is not escalated: it is older than the ladder, or nobody ran the jobs for a day, and
/// paging for it now helps nobody; it stays first in the alert queue.
/// </para>
/// </summary>
public static class RpmEscalation
{
    /// <summary>Not escalated: the care team was paged when the alert was raised.</summary>
    public const int None = 0;

    /// <summary>The head of the primary clinician's department was told.</summary>
    public const int DepartmentHead = 1;

    /// <summary>The facility's escalation contacts (or, failing them, its RPM alert handlers) were told: the last level.</summary>
    public const int Oversight = 2;

    public const int FinalLevel = Oversight;

    public const int DefaultMinutes = 15;
    public const int MinMinutes = 5;
    public const int MaxMinutes = 240;

    /// <summary>How long after it was raised an alert may still be escalated.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(1);

    /// <summary>The escalation time for a number of minutes set, kept to 5 to 240 minutes.</summary>
    public static TimeSpan Interval(int minutes) => TimeSpan.FromMinutes(Math.Clamp(minutes, MinMinutes, MaxMinutes));

    /// <summary>Whether the alert climbs the ladder: critical, and open (neither acknowledged nor resolved).</summary>
    public static bool Applies(RpmAlert alert) => alert.Severity == RpmAlertSeverity.Critical && alert.Status == RpmAlertStatus.Open;

    /// <summary>
    /// The level due at <paramref name="now"/>: one for each escalation time since the alert was raised, the last at most.
    /// Null when no level above the one reached is due, when the alert no longer climbs (acknowledged, resolved, not
    /// critical) and when it was raised more than <see cref="Window"/> ago.
    /// </summary>
    public static int? Due(RpmAlert alert, TimeSpan interval, DateTimeOffset now)
    {
        if (!Applies(alert) || alert.EscalationLevel >= FinalLevel || interval <= TimeSpan.Zero)
        {
            return null;
        }

        var waited = now - alert.RaisedAt;
        if (waited < interval || waited > Window)
        {
            return null;
        }

        var due = (int)Math.Min(FinalLevel, waited.Ticks / interval.Ticks);
        return due > alert.EscalationLevel ? due : null;
    }

    /// <summary>Who a level tells, as the alert's record and the in-app notice name them.</summary>
    public static string Describe(int level) => level switch
    {
        DepartmentHead => "the head of the primary clinician's department",
        Oversight => "the facility's escalation contacts",
        _ => "the care team",
    };
}

/// <summary>
/// Who a level of the ladder reaches, decided from what the practitioner master and the roles hold, so each level can be
/// told from the one before and shown without a database (RPM-03).
/// </summary>
public static class RpmEscalationAudience
{
    /// <summary>The head of a department to page, or why nobody is.</summary>
    public sealed record Head(CareTeamContact? Contact, string? NotReached);

    /// <summary>The accounts the last level tells in-app, and whether they are the alert handlers it fell back to.</summary>
    public sealed record Contacts(IReadOnlySet<Guid> Users, bool FellBack);

    /// <summary>
    /// Level 1: the head of the primary clinician's department, when there is one, still active, and not already paged
    /// with the care team when the alert was raised (a head who is in the care team without a mobile number was not).
    /// </summary>
    /// <param name="primaryName">The primary clinician, for the reason when there is none or no department.</param>
    /// <param name="hasPrimary">The enrolment has a primary clinician on file.</param>
    /// <param name="departmentId">The primary clinician's department, if any.</param>
    /// <param name="headId">The department's head, if it has one.</param>
    /// <param name="head">What the practitioner master holds of the head; missing when removed from it.</param>
    /// <param name="alreadyPaged">The care-team members the alert paged by SMS when it was raised.</param>
    public static Head DepartmentHead(
        bool hasPrimary, string? primaryName, Guid? departmentId, Guid? headId, CareTeamContact? head, IReadOnlyCollection<Guid> alreadyPaged)
    {
        if (!hasPrimary)
        {
            return new(null, "no primary clinician on file");
        }

        if (departmentId is null)
        {
            return new(null, $"{primaryName ?? "the primary clinician"} has no department on file");
        }

        if (headId is null)
        {
            return new(null, "the department has no head on file");
        }

        if (head is not { IsActive: true })
        {
            return new(null, head is null ? "the department head is no longer in the practitioner master" : $"{head.Name}, head of the department, is no longer active");
        }

        return alreadyPaged.Contains(head.PractitionerId)
            ? new(null, $"{head.Name}, head of the department, was paged with the care team")
            : new(head, null);
    }

    /// <summary>
    /// Level 2: the holders of <c>rpm.alerts.escalation</c> in the facility; where nobody holds it, the holders of
    /// <c>rpm.alerts.manage</c> there.
    /// </summary>
    public static Contacts Final(IReadOnlySet<Guid> escalationHolders, IReadOnlySet<Guid> alertHandlers) =>
        escalationHolders.Count > 0 ? new(escalationHolders, false) : new(alertHandlers, true);
}
