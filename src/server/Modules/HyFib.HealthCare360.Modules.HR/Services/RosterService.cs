using System.Globalization;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Platform.Notifications;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Shift rostering (HR-03, ROS-01): validates proposed cells with <see cref="RosterConflictDetector"/> against the current
/// roster, approved leave, employment dates and the employees' council registrations, then replaces or appends atomically.
/// A shift on a day someone's medical or nursing council registration has lapsed is saved only with the planner's reason,
/// audited at Critical. Each cell belongs to the <see cref="RosterPeriod"/> of its employee's department (or of the whole
/// facility) covering its date: in a draft period warnings and rule breaches wait for publishing; a change to a published
/// period needs a reason and is recorded as a revision, and the staff it touches are told; a locked period never changes.
/// </summary>
public sealed class RosterService(
    HospitalDbContext db,
    IAuditLogger audit,
    ICurrentUser currentUser,
    TimeProvider time,
    INotificationService notifications,
    RosterRuleBook ruleBook,
    DoctorDutyNotices duty)
{
    /// <summary>The refusal of a save that puts someone on a shift on a day their council registration has lapsed, without a reason.</summary>
    public const string RegistrationLapsedCode = "roster.registration_lapsed";

    /// <summary>The fewest characters the planner's reason for rostering someone whose registration has lapsed may have.</summary>
    public const int MinimumOverrideReason = 10;

    public const string OverrideReasonMessage = "Give the reason for rostering them anyway (at least 10 characters).";

    public const string ChangeReasonMessage = "Give the reason for changing the published roster (at least 10 characters).";

    /// <summary>The days either side of a change read with it, so rest, weekly hours and runs of nights see their neighbours.</summary>
    internal const int ContextDays = 7;

    public async Task<RosterCheckResult> CheckAsync(SaveRosterRequest request, CancellationToken ct)
    {
        var plan = await PlanAsync(request, ct);
        var binding = plan.Binding();
        return new RosterCheckResult(
            binding.All(c => c.Severity != ConflictSeverity.Error),
            binding.Any(c => c.Severity == ConflictSeverity.Warning),
            plan.Conflicts,
            binding.Any(c => c.Severity == ConflictSeverity.Override));
    }

    /// <param name="checkVersions">
    /// The planner's own changes: each entry replaced must be one the grid showed, at the version it showed (REL-04).
    /// </param>
    public Task<Result<RosterSaveResult>> SaveAsync(SaveRosterRequest request, bool checkVersions, CancellationToken ct) =>
        SaveAsync(request, checkVersions, RosterRevisionKind.Changed, ct);

    /// <param name="revisionKind">What a change to a published period is recorded as: a planner's change, or an approved swap.</param>
    internal async Task<Result<RosterSaveResult>> SaveAsync(SaveRosterRequest request, bool checkVersions, RosterRevisionKind revisionKind, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        if (currentUser.FacilityId is { } facilityId)
        {
            await RosterLocks.LockAsync(db, [facilityId], ct);
        }

        var plan = await PlanAsync(request, ct);
        if (plan.MissingRemovals > 0)
        {
            return Error.ConcurrencyConflict;
        }

        var touched = plan.TouchedPeriods();
        if (touched.FirstOrDefault(p => p.Status == RosterPeriodStatus.Locked) is { } locked)
        {
            return locked.LockedError();
        }

        var binding = plan.Binding();
        var published = touched.Where(p => p.Status == RosterPeriodStatus.Published).ToList();
        if (!binding.Any(c => c.Severity == ConflictSeverity.Error) && published.Count > 0 && !HasReason(request.ChangeReason))
        {
            return ReasonRequired(published);
        }

        var overrideReason = string.IsNullOrWhiteSpace(request.OverrideReason) ? request.ChangeReason : request.OverrideReason;
        if (Refusal(binding, request.AcknowledgeWarnings, overrideReason) is { } refused)
        {
            return refused;
        }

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

        var removing = (request.Remove ?? []).ToDictionary(e => e.Id, e => e.Version);
        foreach (var removed in plan.Removed)
        {
            db.SetExpectedVersion(removed, removing[removed.Id]);
            db.Remove(removed);
        }

        foreach (var cell in plan.NewCells)
        {
            db.Add(new RosterEntry
            {
                FacilityId = plan.Employees[cell.EmployeeId].FacilityId,
                EmployeeId = cell.EmployeeId,
                Date = cell.Date,
                ShiftId = cell.IsWeekOff ? null : cell.ShiftId,
                IsWeekOff = cell.IsWeekOff,
                Notes = string.IsNullOrWhiteSpace(cell.Notes) ? null : cell.Notes.Trim(),
                PeriodId = plan.PeriodOf(cell.EmployeeId, cell.Date)?.Id,
            });
        }

        foreach (var entry in OverrideAudits(binding, overrideReason))
        {
            audit.Add(entry);
        }

        var revisions = RecordRevisions(plan, published, request.ChangeReason, binding, revisionKind);
        await db.SaveChangesAsync(ct);

        // A doctor's published duty changed: their bookings it leaves outside duty are found, and the patients told, with it.
        if (revisions.Count > 0)
        {
            await duty.ChangedAsync(
                revisions.SelectMany(r => r.Revision.Changes.Select(c => (c.EmployeeId, c.Date))),
                $"roster {string.Join(", ", revisions.Select(r => r.Period.Name))} changed: {request.ChangeReason?.Trim()}", nameof(RosterPeriod), revisions[0].Period.Id, ct);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        await TellAsync(revisions, plan, ct);
        var warnings = plan.Conflicts.Where(c => c.Severity != ConflictSeverity.Error || !c.Kind.IsStructural()).ToList();
        return new RosterSaveResult(plan.NewCells.Count, plan.Replaced.Count + plan.Removed.Count, warnings);
    }

    /// <summary>
    /// Takes one entry out of the roster (the grid's "clear"): refused in a locked period; in a published one only with a
    /// reason, recorded as a revision.
    /// </summary>
    public async Task<Result> RemoveAsync(Guid id, string? reason, CancellationToken ct)
    {
        var entry = await db.Set<RosterEntry>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (entry is null)
        {
            return Error.NotFound(nameof(RosterEntry), id);
        }

        var saved = await SaveAsync(new SaveRosterRequest([], ChangeReason: reason, Remove: [new RosterEntryVersion(entry.Id, entry.Version)]), checkVersions: true, ct);
        return saved.IsFailure ? saved.Error! : Result.Success();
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

    /// <summary>The save a week's copy makes: it has a save's checks, so the planner's acknowledgements and reasons go with it.</summary>
    internal static SaveRosterRequest CopiedSave(CopyRosterWeekRequest request, IReadOnlyList<RosterAssignmentInput> assignments) =>
        new(assignments, ReplaceExisting: true, request.AcknowledgeWarnings, OverrideReason: request.OverrideReason, ChangeReason: request.ChangeReason);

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

    internal static bool HasReason(string? reason) => (reason?.Trim().Length ?? 0) >= RosterPeriodRules.MinimumReason;

    /// <summary>The refusal of a change to a published period without a reason.</summary>
    internal static Error ReasonRequired(IReadOnlyList<RosterPeriod> published) =>
        Error.Rule(RosterPeriodRules.ReasonRequiredCode,
            $"This changes the published roster for {string.Join(" and ", published.Select(p => p.Name))}. Give the reason for the change "
            + "(at least 10 characters): it is kept in the roster's history, and the staff whose duties change are told.");

    /// <summary>A cell's contents in words for a revision: "GEN", "MOR + NGT", "Week off"; null when nothing is rostered.</summary>
    internal static string? Describe(IEnumerable<(Guid? ShiftId, bool IsWeekOff)> cell, IReadOnlyDictionary<Guid, Shift> shifts)
    {
        var parts = cell
            .Select(c => c.IsWeekOff || c.ShiftId is null
                ? (Order: TimeOnly.MaxValue, Text: "Week off")
                : shifts.TryGetValue(c.ShiftId.Value, out var shift) ? (Order: shift.StartTime, Text: shift.Code) : (Order: TimeOnly.MaxValue, Text: "?"))
            .OrderBy(p => p.Order).ThenBy(p => p.Text, StringComparer.Ordinal)
            .Select(p => p.Text)
            .ToList();
        return parts.Count == 0 ? null : Fit(string.Join(" + ", parts), 200);
    }

    internal static string Fit(string value, int max) => value.Length <= max ? value : value[..max];

    internal string ChangedByName => Fit(currentUser.DisplayName ?? currentUser.UserName ?? "Unknown user", 200);

    /// <summary>One revision per published period the save changes, listing each cell before and after.</summary>
    private List<(RosterRevision Revision, RosterPeriod Period)> RecordRevisions(
        Plan plan, IReadOnlyList<RosterPeriod> published, string? reason, IReadOnlyList<RosterConflictDto> binding, RosterRevisionKind kind)
    {
        List<(RosterRevision, RosterPeriod)> revisions = [];
        if (published.Count == 0)
        {
            return revisions;
        }

        var gone = plan.Replaced.Concat(plan.Removed).ToHashSet();
        var now = time.GetUtcNow();
        foreach (var period in published)
        {
            var cells = plan.NewCells.Where(c => plan.PeriodOf(c.EmployeeId, c.Date)?.Id == period.Id).Select(c => (c.EmployeeId, c.Date))
                .Concat(gone.Where(r => r.PeriodId == period.Id).Select(r => (r.EmployeeId, r.Date)))
                .Distinct()
                .OrderBy(c => c.Date).ThenBy(c => plan.Employees.GetValueOrDefault(c.EmployeeId)?.Name, StringComparer.Ordinal)
                .ToList();
            var changes = cells.Select(c =>
                {
                    var before = plan.Existing.Where(r => r.EmployeeId == c.EmployeeId && r.Date == c.Date).Select(r => (r.ShiftId, r.IsWeekOff));
                    var after = plan.Existing.Where(r => r.EmployeeId == c.EmployeeId && r.Date == c.Date && !gone.Contains(r)).Select(r => (r.ShiftId, r.IsWeekOff))
                        .Concat(plan.NewCells.Where(n => n.EmployeeId == c.EmployeeId && n.Date == c.Date).Select(n => (n.IsWeekOff ? null : n.ShiftId, n.IsWeekOff)));
                    return new RosterRevisionChange
                    {
                        EmployeeId = c.EmployeeId,
                        EmployeeName = Fit(plan.Employees.GetValueOrDefault(c.EmployeeId)?.Name ?? "Employee", 200),
                        Date = c.Date,
                        Before = Describe(before, plan.Shifts),
                        After = Describe(after, plan.Shifts),
                    };
                })
                .Where(change => change.Before != change.After)
                .ToList();
            if (changes.Count == 0)
            {
                continue;
            }

            var acknowledged = binding.Where(b => b.Severity != ConflictSeverity.Error && cells.Contains((b.EmployeeId, b.Date))).ToList();
            period.RevisionCount++;
            var revision = new RosterRevision
            {
                FacilityId = period.FacilityId,
                PeriodId = period.Id,
                Number = period.RevisionCount,
                Kind = kind,
                Reason = Fit(reason!.Trim(), 1000),
                ChangedBy = currentUser.UserId,
                ChangedByName = ChangedByName,
                ChangedAt = now,
                Acknowledged = Acknowledged(acknowledged, []),
                Changes = changes,
            };
            db.Add(revision);
            revisions.Add((revision, period));
        }

        return revisions;
    }

    /// <summary>The warnings (and coverage gaps) a person went ahead with, in words for the revision; null when there were none.</summary>
    internal static string? Acknowledged(IReadOnlyList<RosterConflictDto> warnings, IReadOnlyList<string> gaps)
    {
        var lines = warnings.Select(w => $"{w.EmployeeName ?? "Employee"}, {w.Date:dd MMM}: {w.Message}").Concat(gaps).ToList();
        return lines.Count == 0 ? null : Fit(string.Join("\n", lines), 4000);
    }

    /// <summary>Tells each employee whose duties a revision changed what changed and why.</summary>
    private async Task TellAsync(IReadOnlyList<(RosterRevision Revision, RosterPeriod Period)> revisions, Plan plan, CancellationToken ct)
    {
        foreach (var employee in revisions.SelectMany(r => r.Revision.Changes.Select(c => (r.Revision, r.Period, Change: c))).GroupBy(x => x.Change.EmployeeId))
        {
            if (plan.Employees.GetValueOrDefault(employee.Key)?.UserId is not { } userId || userId == currentUser.UserId)
            {
                continue;
            }

            var lines = string.Join("; ", employee.Select(x => $"{x.Change.Date:dd MMM}: {x.Change.Before ?? "nothing"} → {x.Change.After ?? "nothing"}"));
            var reasons = string.Join(" ", employee.Select(x => x.Revision.Reason).Distinct());
            var title = employee.Any(x => x.Revision.Kind == RosterRevisionKind.Swap) ? "Your roster swap was approved" : "Your roster changed";
            await notifications.NotifyUsersAsync([userId], title, Fit($"{lines}. Reason: {reasons}", 1000), "/hr/me/roster", "hr", "info", ct);
        }
    }

    /// <summary>What a save reads: the cells, what they replace or remove, the periods they fall in, and the conflicts found.</summary>
    private sealed record Plan(
        IReadOnlyList<RosterAssignmentInput> NewCells,
        IReadOnlyList<RosterEntry> Replaced,
        IReadOnlyList<RosterEntry> Removed,
        int MissingRemovals,
        IReadOnlyList<RosterEntry> Existing,
        IReadOnlyList<RosterConflictDto> Conflicts,
        IReadOnlyDictionary<Guid, RosterEmployee> Employees,
        IReadOnlyList<RosterPeriod> Periods,
        IReadOnlyDictionary<Guid, Shift> Shifts)
    {
        public RosterPeriod? PeriodOf(Guid employeeId, DateOnly date) =>
            Employees.TryGetValue(employeeId, out var employee) ? RosterPeriodRules.For(Periods, employee.FacilityId, employee.DepartmentId, date) : null;

        /// <summary>The periods whose cells the save adds, replaces or removes.</summary>
        public IReadOnlyList<RosterPeriod> TouchedPeriods()
        {
            var ids = NewCells.Select(c => PeriodOf(c.EmployeeId, c.Date)?.Id)
                .Concat(Replaced.Concat(Removed).Select(r => r.PeriodId))
                .OfType<Guid>()
                .ToHashSet();
            return Periods.Where(p => ids.Contains(p.Id)).ToList();
        }

        /// <summary>
        /// The conflicts that decide whether the save goes ahead: every error that makes the roster impossible (two duties at
        /// once, someone not on the rolls), and every finding about a cell outside a draft period. In a draft period, rule
        /// breaches and warnings are answered when it is published.
        /// </summary>
        public IReadOnlyList<RosterConflictDto> Binding() =>
            Conflicts.Where(c => c.Kind.IsStructural() || PeriodOf(c.EmployeeId, c.Date) is not { Status: RosterPeriodStatus.Draft }).ToList();
    }

    private async Task<Plan> PlanAsync(SaveRosterRequest request, CancellationToken ct)
    {
        var removeIds = (request.Remove ?? []).Select(r => r.Id).Distinct().ToList();
        var removed = removeIds.Count == 0 ? [] : await db.Set<RosterEntry>().Where(r => removeIds.Contains(r.Id)).ToListAsync(ct);

        var cells = request.Assignments;
        var dates = cells.Select(c => c.Date).Concat(removed.Select(r => r.Date)).ToList();
        var employeeIds = cells.Select(c => c.EmployeeId).Concat(removed.Select(r => r.EmployeeId)).Distinct().ToList();
        if (dates.Count == 0)
        {
            return new Plan([], [], [], removeIds.Count, [], [], new Dictionary<Guid, RosterEmployee>(), [], new Dictionary<Guid, Shift>());
        }

        var employees = await RosterEmployee.Query(db, db.Set<Employee>().Where(e => employeeIds.Contains(e.Id))).ToDictionaryAsync(e => e.Id, ct);
        var employment = employees.Values.ToDictionary(e => e.Id, e => new EmploymentWindow(e.JoiningDate, e.LeavingDate, e.Status != EmployeeStatus.Separated));
        var rules = await ruleBook.ForAsync(employees.Values, ct);
        var context = employees.Keys.Select(id => rules(id).ContextDays).DefaultIfEmpty(ContextDays).Max();
        var from = dates.Min().AddDays(-context);
        var to = dates.Max().AddDays(context);

        // The removed entries are tracked once: the window's query returns the same instances for them.
        var existing = await db.Set<RosterEntry>()
            .Where(r => employeeIds.Contains(r.EmployeeId) && r.Date >= from && r.Date <= to)
            .ToListAsync(ct);

        var shiftIds = cells.Where(c => c.ShiftId is not null).Select(c => c.ShiftId!.Value)
            .Concat(existing.Where(r => r.ShiftId is not null).Select(r => r.ShiftId!.Value))
            .Distinct().ToList();
        var shifts = await db.Set<Shift>().AsNoTracking().Where(s => shiftIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);

        var minDate = dates.Min();
        var maxDate = dates.Max();
        var periods = await db.Set<RosterPeriod>().Where(p => p.FromDate <= maxDate && p.ToDate >= minDate).ToListAsync(ct);

        var onLeave = await FullDayLeaveAsync(db, employeeIds, from, to, ct);

        // Their council registrations, wherever HR recorded them: a renewal counts however it was entered.
        var registrations = RegistrationsByEmployee(await RegistrationStanding.Recorded(db, employeeIds).ToListAsync(ct));

        var conflicts = new List<RosterConflict>();
        foreach (var cell in cells.Where(c => c.ShiftId is { } id && (!shifts.TryGetValue(id, out var s) || !s.IsActive)))
        {
            conflicts.Add(new RosterConflict(cell.EmployeeId, cell.Date, RosterConflictKind.OverlappingShifts, ConflictSeverity.Error, "Choose an active shift."));
        }

        var removedSet = removed.ToHashSet();
        var proposedPairs = cells.Select(c => (c.EmployeeId, c.Date)).ToHashSet();
        var replaced = request.ReplaceExisting
            ? existing.Where(r => proposedPairs.Contains((r.EmployeeId, r.Date)) && !removedSet.Contains(r)).ToList()
            : [];
        var kept = existing.Except(replaced).Except(removedSet).ToList();

        // Appending an identical cell again is a no-op rather than a duplicate error.
        var newCells = request.ReplaceExisting
            ? cells.ToList()
            : cells.Where(c => !kept.Any(r => r.EmployeeId == c.EmployeeId && r.Date == c.Date && r.ShiftId == c.ShiftId && r.IsWeekOff == c.IsWeekOff)).ToList();

        conflicts.AddRange(RosterConflictDetector.Detect(
            newCells.Select(c => ToAssignment(c.EmployeeId, c.Date, c.ShiftId, c.IsWeekOff, shifts)).ToList(),
            kept.Select(r => ToAssignment(r.EmployeeId, r.Date, r.ShiftId, r.IsWeekOff, shifts)).ToList(),
            employment,
            onLeave,
            registrations: registrations,
            rules: rules));

        var dtos = conflicts
            .Select(c => new RosterConflictDto(c.EmployeeId, employees.GetValueOrDefault(c.EmployeeId)?.Name, c.Date, c.Kind, c.Severity, c.Message))
            .ToList();
        return new Plan(newCells, replaced, removed, removeIds.Count - removed.Count, existing, dtos, employees, periods, shifts);
    }

    /// <summary>The employee-days approved leave covers whole (a half day leaves the other half to work).</summary>
    internal static async Task<HashSet<(Guid, DateOnly)>> FullDayLeaveAsync(HospitalDbContext db, IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var leave = await db.Set<LeaveRequest>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(l => employeeIds.Contains(l.EmployeeId) && l.Status == ApprovalStatus.Approved && l.FromDate <= to && l.ToDate >= from)
            .ToListAsync(ct);
        var onLeave = new HashSet<(Guid, DateOnly)>();
        foreach (var request in leave)
        {
            for (var date = request.FromDate > from ? request.FromDate : from; date <= request.ToDate && date <= to; date = date.AddDays(1))
            {
                if (request.PortionOn(date) >= 1)
                {
                    onLeave.Add((request.EmployeeId, date));
                }
            }
        }

        return onLeave;
    }

    internal static RosterAssignment ToAssignment(Guid employeeId, DateOnly date, Guid? shiftId, bool isWeekOff, IReadOnlyDictionary<Guid, Shift> shifts) =>
        shiftId is { } id && shifts.TryGetValue(id, out var shift)
            ? new(employeeId, date, shiftId, shift.ToTimes(), isWeekOff, shift.IsNightShift)
            : new(employeeId, date, shiftId, null, isWeekOff);
}

/// <summary>What the roster reads of an employee.</summary>
internal sealed record RosterEmployee(
    Guid Id,
    Guid FacilityId,
    Guid? DepartmentId,
    string Code,
    string Name,
    DateOnly JoiningDate,
    DateOnly? LeavingDate,
    EmployeeStatus Status,
    Guid? UserId,
    Guid? PractitionerId,
    StaffCategory? Category)
{
    /// <summary><paramref name="employees"/> as the roster reads them (filter them before, not after).</summary>
    public static IQueryable<RosterEmployee> Query(HospitalDbContext db, IQueryable<Employee> employees) =>
        from e in employees.AsNoTracking()
        join g in db.Set<Designation>() on e.DesignationId equals g.Id into designations
        from g in designations.DefaultIfEmpty()
        select new RosterEmployee(e.Id, e.FacilityId, e.DepartmentId, e.EmployeeCode, e.FullName, e.JoiningDate, e.LeavingDate, e.Status, e.UserId,
            e.PractitionerId, g != null ? (StaffCategory?)g.Category : null);
}
