namespace HyFib.HealthCare360.Modules.HR.Domain;

public enum RosterPeriodStatus
{
    /// <summary>Being planned: HR changes it freely, staff do not see it, and it decides no doctor's OPD slots yet.</summary>
    Draft = 0,

    /// <summary>Live: staff see it, and each change to it is a revision with a reason.</summary>
    Published,

    /// <summary>Final: attendance and payroll rely on it, so nothing in it changes any more.</summary>
    Locked,
}

/// <summary>
/// A stretch of the roster planned and released together (usually a month), for one department of a facility or for the
/// whole facility (<see cref="DepartmentId"/> null). Its lifecycle is Draft → Published → Locked: staff see only a published
/// roster; a change to a published one is a <see cref="RosterRevision"/> naming who changed what, when and why; a locked one
/// is read-only. A department's period and a whole-facility one never cover the same day, and neither do two of a department.
/// Roster cells planned on days no period covers keep the behaviour from before periods existed: anyone sees them and they
/// change freely.
/// </summary>
public sealed class RosterPeriod : AuditableEntity, IFacilityScoped
{
    public const int MaxDays = 62;

    public Guid FacilityId { get; set; }

    /// <summary>The department whose staff it plans; null for every department of the facility.</summary>
    public Guid? DepartmentId { get; set; }

    public DateOnly FromDate { get; set; }
    public DateOnly ToDate { get; set; }

    /// <summary>A name for the lists, such as "ICU — December 2026".</summary>
    public string Name { get; set; } = string.Empty;

    public RosterPeriodStatus Status { get; set; }

    public DateTimeOffset? PublishedAt { get; set; }
    public Guid? PublishedBy { get; set; }
    public DateTimeOffset? LockedAt { get; set; }
    public Guid? LockedBy { get; set; }

    /// <summary>The number of the latest revision (publishing is revision 1).</summary>
    public int RevisionCount { get; set; }

    public bool Covers(DateOnly date) => date >= FromDate && date <= ToDate;

    public bool Overlaps(DateOnly from, DateOnly to) => FromDate <= to && ToDate >= from;

    /// <summary>Whether staff see its cells (and doctors' OPD slots follow them).</summary>
    public bool IsLive => Status is RosterPeriodStatus.Published or RosterPeriodStatus.Locked;

    public Result Publish(Guid? userId, DateTimeOffset now)
    {
        if (Status != RosterPeriodStatus.Draft)
        {
            return Error.Rule("roster.period_not_draft", $"The roster for {Name} is already {Status.ToString().ToLowerInvariant()}.");
        }

        Status = RosterPeriodStatus.Published;
        PublishedAt = now;
        PublishedBy = userId;
        return Result.Success();
    }

    public Result Lock(Guid? userId, DateTimeOffset now)
    {
        if (Status != RosterPeriodStatus.Published)
        {
            return Error.Rule("roster.period_not_published",
                Status == RosterPeriodStatus.Locked ? $"The roster for {Name} is already locked." : $"Publish the roster for {Name} before locking it.");
        }

        Status = RosterPeriodStatus.Locked;
        LockedAt = now;
        LockedBy = userId;
        return Result.Success();
    }

    /// <summary>The refusal of any change to a locked period's cells.</summary>
    public Error LockedError() =>
        Error.Rule(RosterPeriodRules.LockedCode, $"The roster for {Name} is locked: attendance and payroll rely on it, so it cannot change.");
}

public static class RosterPeriodRules
{
    public const string LockedCode = "roster.period_locked";
    public const string ReasonRequiredCode = "roster.reason_required";
    public const int MinimumReason = 10;

    /// <summary>
    /// Whether two periods of a facility may both exist: they cover no common day, or they plan different departments. A
    /// whole-facility period shares its days with no other period of the facility.
    /// </summary>
    public static bool Clash(RosterPeriod a, Guid? departmentId, DateOnly from, DateOnly to) =>
        a.Overlaps(from, to) && (a.DepartmentId is null || departmentId is null || a.DepartmentId == departmentId);

    /// <summary>
    /// The period a cell of an employee belongs to: the one of the employee's department covering the date, else the
    /// whole-facility one covering it, else none.
    /// </summary>
    public static RosterPeriod? For(IEnumerable<RosterPeriod> periods, Guid facilityId, Guid? departmentId, DateOnly date)
    {
        RosterPeriod? facilityWide = null;
        foreach (var period in periods)
        {
            if (period.FacilityId != facilityId || !period.Covers(date))
            {
                continue;
            }

            if (period.DepartmentId is null)
            {
                facilityWide = period;
            }
            else if (period.DepartmentId == departmentId)
            {
                return period;
            }
        }

        return facilityWide;
    }
}

public enum RosterRevisionKind
{
    /// <summary>The roster was published (revision 1).</summary>
    Published = 0,

    /// <summary>HR changed cells of the published roster.</summary>
    Changed,

    /// <summary>A swap two employees asked for, approved by HR.</summary>
    Swap,

    /// <summary>The roster was locked.</summary>
    Locked,
}

/// <summary>
/// One entry of a period's history: publishing it, each change to it after (with the reason and the cells before and after),
/// an approved swap, and locking it. Written once, never edited.
/// </summary>
public sealed class RosterRevision : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid PeriodId { get; set; }

    /// <summary>1 for publishing, then one more for each later change.</summary>
    public int Number { get; set; }

    public RosterRevisionKind Kind { get; set; }

    /// <summary>Why: the change reason, or the reason given for publishing with warnings or coverage gaps.</summary>
    public string Reason { get; set; } = string.Empty;

    public Guid? ChangedBy { get; set; }
    public string ChangedByName { get; set; } = string.Empty;
    public DateTimeOffset ChangedAt { get; set; }

    /// <summary>The warnings and coverage gaps the person acknowledged, in words; null when there were none.</summary>
    public string? Acknowledged { get; set; }

    public List<RosterRevisionChange> Changes { get; set; } = [];
}

/// <summary>One cell a revision changed: what was rostered before and after ("GEN", "NGT + EVE", "Week off", or nothing).</summary>
[AuditedWithParent]
public sealed class RosterRevisionChange : Entity
{
    public Guid RevisionId { get; set; }
    public Guid EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public DateOnly Date { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }
}
