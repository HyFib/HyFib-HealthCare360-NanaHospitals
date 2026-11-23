using System.Globalization;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Shift rostering (HR-03): validates proposed cells with <see cref="RosterConflictDetector"/> against the current
/// roster, approved leave, employment dates and the employees' council registrations, then replaces or appends atomically.
/// A shift on a day someone's medical or nursing council registration has lapsed is saved only with the planner's reason,
/// audited at Critical.
/// </summary>
public sealed class RosterService(HospitalDbContext db, IAuditLogger audit)
{
    /// <summary>The refusal of a save that puts someone on a shift on a day their council registration has lapsed, without a reason.</summary>
    public const string RegistrationLapsedCode = "roster.registration_lapsed";

    /// <summary>The fewest characters the planner's reason for rostering someone whose registration has lapsed may have.</summary>
    public const int MinimumOverrideReason = 10;

    public const string OverrideReasonMessage = "Give the reason for rostering them anyway (at least 10 characters).";

    public async Task<RosterCheckResult> CheckAsync(SaveRosterRequest request, CancellationToken ct)
    {
        var plan = await PlanAsync(request, ct);
        return new RosterCheckResult(
            plan.Conflicts.All(c => c.Severity != ConflictSeverity.Error),
            plan.Conflicts.Any(c => c.Severity == ConflictSeverity.Warning),
            plan.Conflicts,
            plan.Conflicts.Any(c => c.Severity == ConflictSeverity.Override));
    }

    /// <param name="checkVersions">
    /// The planner's own changes: each entry replaced must be one the grid showed, at the version it showed (REL-04).
    /// </param>
    public async Task<Result<RosterSaveResult>> SaveAsync(SaveRosterRequest request, bool checkVersions, CancellationToken ct)
    {
        var plan = await PlanAsync(request, ct);
        if (Refusal(plan.Conflicts, request.AcknowledgeWarnings, request.OverrideReason) is { } refused)
        {
            return refused;
        }

        var warnings = plan.Conflicts.Where(c => c.Severity == ConflictSeverity.Warning).ToList();
        var seen = (request.Replacing ?? []).ToDictionary(e => e.Id, e => e.Version);
        foreach (var replaced in plan.Replaced)
        {
            if (checkVersions)
            {
                if (!seen.TryGetValue(replaced.Id, out var version))
                {
                    return Error.ConcurrencyConflict;
                }

                db.SetExpectedVersion(replaced, version);
            }

            db.Remove(replaced);
        }

        foreach (var cell in plan.NewCells)
        {
            db.Add(new RosterEntry
            {
                FacilityId = plan.FacilityOf[cell.EmployeeId],
                EmployeeId = cell.EmployeeId,
                Date = cell.Date,
                ShiftId = cell.IsWeekOff ? null : cell.ShiftId,
                IsWeekOff = cell.IsWeekOff,
                Notes = string.IsNullOrWhiteSpace(cell.Notes) ? null : cell.Notes.Trim(),
            });
        }

        foreach (var entry in OverrideAudits(plan.Conflicts, request.OverrideReason))
        {
            audit.Add(entry);
        }

        await db.SaveChangesAsync(ct);
        return new RosterSaveResult(plan.NewCells.Count, plan.Replaced.Count, warnings);
    }

    /// <summary>Copies one week's roster (optionally one department) onto another week, with the usual checks.</summary>
    public async Task<Result<RosterSaveResult>> CopyWeekAsync(CopyRosterWeekRequest request, CancellationToken ct)
    {
        var sourceEnd = request.SourceWeekStart.AddDays(6);
        var shift = request.TargetWeekStart.DayNumber - request.SourceWeekStart.DayNumber;
        var cells = await (
                from r in db.Set<RosterEntry>().AsNoTracking()
                join e in db.Set<Employee>() on r.EmployeeId equals e.Id
                where r.Date >= request.SourceWeekStart && r.Date <= sourceEnd && e.Status != EmployeeStatus.Separated
                      && (request.DepartmentId == null || e.DepartmentId == request.DepartmentId)
                select new { r.EmployeeId, r.Date, r.ShiftId, r.IsWeekOff, r.Notes })
            .ToListAsync(ct);

        if (cells.Count == 0)
        {
            return Error.Rule("roster.empty_week", "Nothing is rostered in the week you are copying from.");
        }

        var assignments = cells.Select(c => new RosterAssignmentInput(c.EmployeeId, c.Date.AddDays(shift), c.ShiftId, c.IsWeekOff, c.Notes)).ToList();
        return await SaveAsync(CopiedSave(request, assignments), checkVersions: false, ct);
    }

    /// <summary>The save a week's copy makes: it has a save's checks, so the planner's acknowledgements and reason go with it.</summary>
    internal static SaveRosterRequest CopiedSave(CopyRosterWeekRequest request, IReadOnlyList<RosterAssignmentInput> assignments) =>
        new(assignments, ReplaceExisting: true, request.AcknowledgeWarnings, OverrideReason: request.OverrideReason);

    /// <summary>The council registrations of each employee, as the roster's conflict check reads them.</summary>
    internal static Dictionary<Guid, IReadOnlyList<Credential>> RegistrationsByEmployee(IEnumerable<Credential> credentials) =>
        credentials.GroupBy(c => c.EmployeeId).ToDictionary(g => g.Key, g => (IReadOnlyList<Credential>)[.. g]);

    /// <summary>
    /// Why a save of a plan with these conflicts is refused, or null when it goes ahead. An error never saves. A shift on a
    /// day someone's council registration has lapsed saves only with the planner's reason (at least
    /// <see cref="MinimumOverrideReason"/> characters); that refusal lists the warnings too, so the planner answers both at
    /// once. Warnings are acknowledged.
    /// </summary>
    internal static Error? Refusal(IReadOnlyList<RosterConflictDto> conflicts, bool acknowledgeWarnings, string? overrideReason)
    {
        if (conflicts.Any(c => c.Severity == ConflictSeverity.Error))
        {
            return Error.Conflict("roster.conflicts", "The roster has conflicts that must be fixed before saving.", conflicts);
        }

        var warnings = conflicts.Where(c => c.Severity == ConflictSeverity.Warning).ToList();
        var lapsed = conflicts.Where(c => c.Severity == ConflictSeverity.Override).ToList();
        if (lapsed.Count > 0 && (overrideReason?.Trim().Length ?? 0) < MinimumOverrideReason)
        {
            return Error.Conflict(RegistrationLapsedCode,
                "A medical or nursing council registration has lapsed for someone you are putting on duty, and no renewal is on record. "
                + "Give the reason for rostering them anyway (at least 10 characters): it is recorded and reviewed.",
                lapsed.Concat(warnings).ToList());
        }

        if (warnings.Count > 0 && !acknowledgeWarnings)
        {
            return Error.Conflict("roster.warnings", "Review the warnings and confirm to save the roster anyway.", warnings);
        }

        return null;
    }

    /// <summary>
    /// The Critical audit entries of a save that puts people on shifts on days their council registration has lapsed, one per
    /// employee, with the planner's reason and what was found; none when nobody's has.
    /// </summary>
    internal static IEnumerable<AuditEntry> OverrideAudits(IReadOnlyList<RosterConflictDto> conflicts, string? overrideReason)
    {
        var reason = overrideReason?.Trim() ?? string.Empty;
        return conflicts.Where(c => c.Severity == ConflictSeverity.Override).GroupBy(c => c.EmployeeId).Select(lapsed =>
        {
            var days = string.Join(", ", lapsed.Select(c => c.Date.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)));
            return new AuditEntry(AuditCategories.Data, "roster.registration_override",
                Fit($"{lapsed.First().EmployeeName ?? "Employee"} rostered on {days} with a lapsed council registration: {reason}", 1000))
            {
                EntityType = nameof(Employee),
                EntityId = lapsed.Key.ToString(),
                Severity = AuditSeverity.Critical,
                Details = new { OverrideReason = reason, Lapsed = lapsed.ToList() },
            };
        }).ToList();
    }

    private static string Fit(string value, int max) => value.Length <= max ? value : value[..max];

    private sealed record Plan(
        IReadOnlyList<RosterAssignmentInput> NewCells,
        IReadOnlyList<RosterEntry> Replaced,
        IReadOnlyList<RosterConflictDto> Conflicts,
        IReadOnlyDictionary<Guid, Guid> FacilityOf);

    private async Task<Plan> PlanAsync(SaveRosterRequest request, CancellationToken ct)
    {
        var cells = request.Assignments;
        var employeeIds = cells.Select(c => c.EmployeeId).Distinct().ToList();
        var from = cells.Min(c => c.Date).AddDays(-1);
        var to = cells.Max(c => c.Date).AddDays(1);

        var employees = await db.Set<Employee>().AsNoTracking()
            .Where(e => employeeIds.Contains(e.Id))
            .Select(e => new { e.Id, e.FacilityId, e.FullName, e.JoiningDate, e.LeavingDate, e.Status })
            .ToListAsync(ct);
        var employment = employees.ToDictionary(e => e.Id, e => new EmploymentWindow(e.JoiningDate, e.LeavingDate, e.Status != EmployeeStatus.Separated));
        var names = employees.ToDictionary(e => e.Id, e => e.FullName);

        var existing = await db.Set<RosterEntry>()
            .Where(r => employeeIds.Contains(r.EmployeeId) && r.Date >= from && r.Date <= to)
            .ToListAsync(ct);

        var shiftIds = cells.Where(c => c.ShiftId is not null).Select(c => c.ShiftId!.Value)
            .Concat(existing.Where(r => r.ShiftId is not null).Select(r => r.ShiftId!.Value))
            .Distinct().ToList();
        var shifts = await db.Set<Shift>().AsNoTracking().Where(s => shiftIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);

        var leave = await db.Set<LeaveRequest>().AsNoTracking()
            .Where(l => employeeIds.Contains(l.EmployeeId) && l.Status == ApprovalStatus.Approved && l.FromDate <= to && l.ToDate >= from)
            .ToListAsync(ct);
        var onLeave = new HashSet<(Guid, DateOnly)>();
        foreach (var request1 in leave)
        {
            for (var date = request1.FromDate; date <= request1.ToDate; date = date.AddDays(1))
            {
                if (request1.PortionOn(date) >= 1)
                {
                    onLeave.Add((request1.EmployeeId, date));
                }
            }
        }

        // Their council registrations, wherever HR recorded them: a renewal counts however it was entered.
        var registrations = RegistrationsByEmployee(await RegistrationStanding.Recorded(db, employeeIds).ToListAsync(ct));

        var conflicts = new List<RosterConflict>();
        foreach (var cell in cells.Where(c => c.ShiftId is { } id && (!shifts.TryGetValue(id, out var s) || !s.IsActive)))
        {
            conflicts.Add(new RosterConflict(cell.EmployeeId, cell.Date, RosterConflictKind.OverlappingShifts, ConflictSeverity.Error, "Choose an active shift."));
        }

        var proposedPairs = cells.Select(c => (c.EmployeeId, c.Date)).ToHashSet();
        var replaced = request.ReplaceExisting ? existing.Where(r => proposedPairs.Contains((r.EmployeeId, r.Date))).ToList() : [];
        var kept = existing.Except(replaced).ToList();

        // Appending an identical cell again is a no-op rather than a duplicate error.
        var newCells = request.ReplaceExisting
            ? cells.ToList()
            : cells.Where(c => !kept.Any(r => r.EmployeeId == c.EmployeeId && r.Date == c.Date && r.ShiftId == c.ShiftId && r.IsWeekOff == c.IsWeekOff)).ToList();

        conflicts.AddRange(RosterConflictDetector.Detect(
            newCells.Select(c => ToAssignment(c.EmployeeId, c.Date, c.ShiftId, c.IsWeekOff, shifts)).ToList(),
            kept.Select(r => ToAssignment(r.EmployeeId, r.Date, r.ShiftId, r.IsWeekOff, shifts)).ToList(),
            employment,
            onLeave,
            registrations: registrations));

        var dtos = conflicts
            .Select(c => new RosterConflictDto(c.EmployeeId, names.GetValueOrDefault(c.EmployeeId), c.Date, c.Kind, c.Severity, c.Message))
            .ToList();
        return new Plan(newCells, replaced, dtos, employees.ToDictionary(e => e.Id, e => e.FacilityId));
    }

    private static RosterAssignment ToAssignment(Guid employeeId, DateOnly date, Guid? shiftId, bool isWeekOff, IReadOnlyDictionary<Guid, Shift> shifts) =>
        new(employeeId, date, shiftId, shiftId is { } id && shifts.TryGetValue(id, out var shift) ? shift.ToTimes() : null, isWeekOff);
}
