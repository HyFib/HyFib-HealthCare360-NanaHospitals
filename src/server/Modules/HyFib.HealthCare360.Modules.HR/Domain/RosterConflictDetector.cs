namespace HyFib.HealthCare360.Modules.HR.Domain;

public enum RosterConflictKind
{
    NotEmployed = 0,
    DuplicateAssignment,
    WeekOffWithShift,
    OverlappingShifts,
    InsufficientRest,
    OnLeave,

    /// <summary>A clinician put on a shift on a day their medical or nursing council registration has lapsed.</summary>
    RegistrationLapsed,

    /// <summary>More hours of duty starting on one day than the rules allow.</summary>
    ExcessDailyHours,

    /// <summary>More hours of duty in a Monday-to-Sunday week than the rules allow.</summary>
    ExcessWeeklyHours,

    /// <summary>More night duties on consecutive days than the rules allow.</summary>
    ConsecutiveNights,
}

public enum ConflictSeverity
{
    /// <summary>Allowed after the planner acknowledges it (for example a short turnaround in an emergency).</summary>
    Warning = 0,

    /// <summary>Never saved.</summary>
    Error,

    /// <summary>
    /// Saved only with the planner's reason for going ahead, audited at Critical: a clinician rostered on a day their council
    /// registration has lapsed.
    /// </summary>
    Override,
}

/// <summary>A roster cell as seen by the conflict detector (<paramref name="Shift"/> is null for a week off).</summary>
/// <param name="IsNight">A night duty, for the rule on consecutive nights.</param>
public sealed record RosterAssignment(Guid EmployeeId, DateOnly Date, Guid? ShiftId, ShiftTimes? Shift, bool IsWeekOff, bool IsNight = false);

public sealed record RosterConflict(Guid EmployeeId, DateOnly Date, RosterConflictKind Kind, ConflictSeverity Severity, string Message);

public static class RosterConflictKinds
{
    /// <summary>
    /// Whether the conflict makes the roster impossible as planned (two duties at once, the same duty twice, a shift on a
    /// week off, someone not on the rolls): never saved, in any period. The others are the rules HR sets (rest, hours,
    /// nights, leave, registrations), answered when a draft period is published.
    /// </summary>
    public static bool IsStructural(this RosterConflictKind kind) =>
        kind is RosterConflictKind.NotEmployed or RosterConflictKind.DuplicateAssignment or RosterConflictKind.WeekOffWithShift or RosterConflictKind.OverlappingShifts;
}

public sealed record EmploymentWindow(DateOnly JoiningDate, DateOnly? LeavingDate, bool IsActive)
{
    public bool Covers(DateOnly date) => IsActive && date >= JoiningDate && (LeavingDate is null || date <= LeavingDate);
}

/// <summary>
/// Validates a proposed roster against the existing one. Errors (overlapping duties, a shift on a rostered week
/// off, rostering someone who is not on the rolls) block saving; warnings (less than the minimum rest between
/// duties, duty during approved leave) must be acknowledged; a shift on a day the employee's medical or nursing council
/// registration has lapsed (<see cref="CouncilRegistrations"/>) needs the planner's reason for going ahead. Only conflicts
/// that involve a proposed cell are reported, so an old problem never blocks an unrelated change. Given each employee's
/// <see cref="RosterRules"/>, rest, leave and registrations take the severity the rules set, and the limits on hours a day,
/// hours a week and consecutive nights are checked too; without them, only the rules from before they could be set apply.
/// </summary>
public static class RosterConflictDetector
{
    public const int DefaultMinimumRestHours = 8;

    /// <param name="registrations">Each employee's council registrations as HR recorded them; an employee with none has nothing to lapse.</param>
    public static IReadOnlyList<RosterConflict> Detect(
        IReadOnlyList<RosterAssignment> proposed,
        IReadOnlyList<RosterAssignment> existing,
        IReadOnlyDictionary<Guid, EmploymentWindow> employment,
        IReadOnlySet<(Guid EmployeeId, DateOnly Date)> approvedLeave,
        int minimumRestHours = DefaultMinimumRestHours,
        IReadOnlyDictionary<Guid, IReadOnlyList<Credential>>? registrations = null,
        Func<Guid, RosterRules>? rules = null)
    {
        var conflicts = new List<RosterConflict>();
        var legacy = RosterRules.Legacy(minimumRestHours);
        RosterRules RulesOf(Guid employeeId) => rules?.Invoke(employeeId) ?? legacy;

        foreach (var cell in proposed)
        {
            if (!employment.TryGetValue(cell.EmployeeId, out var window) || !window.Covers(cell.Date))
            {
                conflicts.Add(new(cell.EmployeeId, cell.Date, RosterConflictKind.NotEmployed, ConflictSeverity.Error,
                    "The employee is not on the rolls on this date."));
            }

            if (cell.Shift is not null && approvedLeave.Contains((cell.EmployeeId, cell.Date)))
            {
                conflicts.Add(new(cell.EmployeeId, cell.Date, RosterConflictKind.OnLeave, RosterRules.Of(RulesOf(cell.EmployeeId).LeaveSeverity),
                    "The employee has approved leave on this date."));
            }

            // A duty is judged on every date it covers: a night duty from 21:00 to 07:00 runs into the next date.
            if (cell.ShiftId is not null && registrations?.GetValueOrDefault(cell.EmployeeId) is { Count: > 0 } recorded
                && (cell.Shift is { CrossesMidnight: true } ? new[] { cell.Date, cell.Date.AddDays(1) } : new[] { cell.Date })
                    .SelectMany(day => CouncilRegistrations.LapsedOn(recorded, day)).Distinct().ToList() is { Count: > 0 } lapsed)
            {
                conflicts.Add(new(cell.EmployeeId, cell.Date, RosterConflictKind.RegistrationLapsed,
                    RulesOf(cell.EmployeeId).RegistrationSeverity == RuleSeverity.Block ? ConflictSeverity.Error : ConflictSeverity.Override,
                    string.Concat(lapsed.Select(r => $"Their {CouncilRegistrations.ToLapsed(r).Describe()}. "))
                    + "No renewal is on record: give the reason for rostering them anyway."));
            }
        }

        var all = existing.Select(a => (Cell: a, IsProposed: false))
            .Concat(proposed.Select(a => (Cell: a, IsProposed: true)))
            .ToList();

        foreach (var employee in all.GroupBy(x => x.Cell.EmployeeId))
        {
            DetectDuplicatesAndWeekOffs(employee.ToList(), conflicts);
            var own = RulesOf(employee.Key);
            DetectOverlapsAndRest(employee.ToList(), own.MinimumRestHours, RosterRules.Of(own.RestSeverity), conflicts);
            DetectHours(employee.ToList(), own, conflicts);
            DetectNights(employee.ToList(), own, conflicts);
        }

        return conflicts
            .DistinctBy(c => (c.EmployeeId, c.Date, c.Kind))
            .OrderBy(c => c.Date)
            .ThenByDescending(c => c.Severity)
            .ToList();
    }

    private static void DetectDuplicatesAndWeekOffs(List<(RosterAssignment Cell, bool IsProposed)> cells, List<RosterConflict> conflicts)
    {
        foreach (var day in cells.GroupBy(x => x.Cell.Date))
        {
            var entries = day.ToList();
            if (!entries.Any(e => e.IsProposed))
            {
                continue;
            }

            var employeeId = entries[0].Cell.EmployeeId;
            if (entries.Where(e => e.Cell.ShiftId is not null).GroupBy(e => e.Cell.ShiftId).Any(g => g.Count() > 1)
                || entries.Count(e => e.Cell.IsWeekOff) > 1)
            {
                conflicts.Add(new(employeeId, day.Key, RosterConflictKind.DuplicateAssignment, ConflictSeverity.Error,
                    "The same assignment appears more than once for this date."));
            }

            if (entries.Any(e => e.Cell.IsWeekOff) && entries.Any(e => e.Cell.Shift is not null))
            {
                conflicts.Add(new(employeeId, day.Key, RosterConflictKind.WeekOffWithShift, ConflictSeverity.Error,
                    "A shift and a week off are both rostered on this date."));
            }
        }
    }

    private static void DetectOverlapsAndRest(
        List<(RosterAssignment Cell, bool IsProposed)> cells, int minimumRestHours, ConflictSeverity restSeverity, List<RosterConflict> conflicts)
    {
        var duties = cells
            .Where(x => x.Cell.Shift is not null)
            .Select(x => (x.Cell, x.IsProposed, Start: x.Cell.Shift!.StartOn(x.Cell.Date), End: x.Cell.Shift!.EndOn(x.Cell.Date)))
            .OrderBy(d => d.Start)
            .ToList();

        for (var i = 0; i < duties.Count; i++)
        {
            for (var j = i + 1; j < duties.Count; j++)
            {
                var earlier = duties[i];
                var later = duties[j];
                if (!earlier.IsProposed && !later.IsProposed)
                {
                    continue;
                }

                // Same shift on the same date is a duplicate, reported separately.
                if (earlier.Cell.Date == later.Cell.Date && earlier.Cell.ShiftId == later.Cell.ShiftId)
                {
                    continue;
                }

                var reportOn = later.IsProposed ? later.Cell : earlier.Cell;
                if (later.Start < earlier.End)
                {
                    conflicts.Add(new(reportOn.EmployeeId, reportOn.Date, RosterConflictKind.OverlappingShifts, ConflictSeverity.Error,
                        $"Overlaps the duty from {earlier.Start:dd MMM HH:mm} to {earlier.End:dd MMM HH:mm}."));
                    continue;
                }

                var rest = later.Start - earlier.End;
                if (rest < TimeSpan.FromHours(minimumRestHours) && IsBackToBackDuty(earlier.Cell, later.Cell))
                {
                    conflicts.Add(new(reportOn.EmployeeId, reportOn.Date, RosterConflictKind.InsufficientRest, restSeverity,
                        $"Only {rest.TotalHours:0.#} hours of rest after the previous duty (minimum {minimumRestHours})."));
                }

                // Later duties only start later still; nothing further can overlap or be too close to "earlier".
                if (rest >= TimeSpan.FromHours(minimumRestHours))
                {
                    break;
                }
            }
        }
    }

    /// <summary>
    /// The hours of duty starting on each day, and in each Monday-to-Sunday week, against the employee's limits: reported on the
    /// day (for a week, the last day of it the change touches).
    /// </summary>
    private static void DetectHours(List<(RosterAssignment Cell, bool IsProposed)> cells, RosterRules rules, List<RosterConflict> conflicts)
    {
        var duties = cells.Where(x => x.Cell.Shift is not null).ToList();
        if (rules.MaxHoursPerDay is { } daily)
        {
            foreach (var day in duties.GroupBy(x => x.Cell.Date).Where(d => d.Any(x => x.IsProposed)))
            {
                var minutes = day.Sum(x => x.Cell.Shift!.NetMinutes);
                if (minutes > daily * 60)
                {
                    var first = day.First().Cell;
                    conflicts.Add(new(first.EmployeeId, day.Key, RosterConflictKind.ExcessDailyHours, RosterRules.Of(rules.DailySeverity),
                        $"{minutes / 60m:0.#} hours of duty on this day (limit {daily})."));
                }
            }
        }

        if (rules.MaxHoursPerWeek is { } weekly)
        {
            foreach (var week in duties.GroupBy(x => WeekStart(x.Cell.Date)).Where(w => w.Any(x => x.IsProposed)))
            {
                var minutes = week.Sum(x => x.Cell.Shift!.NetMinutes);
                if (minutes > weekly * 60)
                {
                    var last = week.Where(x => x.IsProposed).MaxBy(x => x.Cell.Date).Cell;
                    conflicts.Add(new(last.EmployeeId, last.Date, RosterConflictKind.ExcessWeeklyHours, RosterRules.Of(rules.WeeklySeverity),
                        $"{minutes / 60m:0.#} hours of duty in the week from {week.Key:dd MMM} (limit {weekly})."));
                }
            }
        }
    }

    /// <summary>Runs of night duties on consecutive days longer than the limit, reported on the first night past it.</summary>
    private static void DetectNights(List<(RosterAssignment Cell, bool IsProposed)> cells, RosterRules rules, List<RosterConflict> conflicts)
    {
        if (rules.MaxConsecutiveNights is not { } limit)
        {
            return;
        }

        var nights = cells.Where(x => x.Cell.Shift is not null && x.Cell.IsNight)
            .GroupBy(x => x.Cell.Date)
            .Select(g => (Date: g.Key, IsProposed: g.Any(x => x.IsProposed), g.First().Cell.EmployeeId))
            .OrderBy(n => n.Date)
            .ToList();
        var start = 0;
        for (var i = 1; i <= nights.Count; i++)
        {
            if (i < nights.Count && nights[i].Date == nights[i - 1].Date.AddDays(1))
            {
                continue;
            }

            var run = nights[start..i];
            if (run.Count > limit && run.Any(n => n.IsProposed))
            {
                var past = run[limit];
                conflicts.Add(new(past.EmployeeId, past.Date, RosterConflictKind.ConsecutiveNights, RosterRules.Of(rules.NightsSeverity),
                    $"{run.Count} nights in a row from {run[0].Date:dd MMM} (limit {limit})."));
            }

            start = i;
        }
    }

    /// <summary>The Monday of the week <paramref name="date"/> falls in.</summary>
    public static DateOnly WeekStart(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    /// <summary>Two shifts on the same date form one double duty by design; the rest rule applies between duty days.</summary>
    private static bool IsBackToBackDuty(RosterAssignment earlier, RosterAssignment later) => earlier.Date != later.Date;
}
