using System.Globalization;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Platform.Notifications;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Roster periods (ROS-01): a department's (or the facility's) roster for a stretch of days, planned as a draft, published
/// for the staff, and locked once attendance and payroll rely on it. Publishing judges every cell of the period: a breach of
/// a rule set to block stops it; warnings and coverage gaps need the publisher's reason, kept as revision 1.
/// </summary>
public sealed class RosterPeriodService(
    HospitalDbContext db,
    ICurrentUser currentUser,
    TimeProvider time,
    IAuditLogger audit,
    INotificationService notifications,
    RosterService roster,
    RosterRuleBook ruleBook,
    RosterCoverageService coverage,
    DoctorDutyNotices duty)
{
    public const string OverlapCode = "roster.period_overlap";
    public const string BlockedCode = "roster.publish_blocked";
    public const string UnacknowledgedCode = "roster.publish_unacknowledged";

    public async Task<IReadOnlyList<RosterPeriodDto>> ListAsync(DateOnly? from, DateOnly? to, Guid? departmentId, CancellationToken ct)
    {
        var periods = db.Set<RosterPeriod>().AsNoTracking()
            .Where(p => (from == null || p.ToDate >= from) && (to == null || p.FromDate <= to)
                        && (departmentId == null || p.DepartmentId == departmentId || p.DepartmentId == null));
        return await Project(periods, newestFirst: true).Take(200).ToListAsync(ct);
    }

    public async Task<Result<RosterPeriodDto>> GetAsync(Guid id, CancellationToken ct) =>
        await Project(db.Set<RosterPeriod>().AsNoTracking().Where(p => p.Id == id)).FirstOrDefaultAsync(ct) is { } period
            ? period
            : Error.NotFound(nameof(RosterPeriod), id);

    public async Task<Result<Guid>> CreateAsync(CreateRosterPeriodRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        string? departmentName = null;
        if (request.DepartmentId is { } departmentId)
        {
            departmentName = await db.Set<Department>().Where(d => d.Id == departmentId).Select(d => d.Name).FirstOrDefaultAsync(ct);
            if (departmentName is null)
            {
                return Error.Field("departmentId", "Choose a department of this facility.");
            }
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await RosterLocks.LockAsync(db, [facilityId], ct);

        var clash = await db.Set<RosterPeriod>()
            .Where(p => p.FromDate <= request.ToDate && p.ToDate >= request.FromDate
                        && (p.DepartmentId == null || request.DepartmentId == null || p.DepartmentId == request.DepartmentId))
            .Select(p => p.Name)
            .FirstOrDefaultAsync(ct);
        if (clash is not null)
        {
            return Error.Conflict(OverlapCode,
                $"The roster period {clash} already covers some of these days. A department's period and a whole-facility period cannot share a day.");
        }

        var period = new RosterPeriod
        {
            FacilityId = facilityId,
            DepartmentId = request.DepartmentId,
            FromDate = request.FromDate,
            ToDate = request.ToDate,
            Name = string.IsNullOrWhiteSpace(request.Name) ? DefaultName(departmentName, request.FromDate, request.ToDate) : request.Name.Trim(),
            Status = RosterPeriodStatus.Draft,
        };
        db.Add(period);
        await db.SaveChangesAsync(ct);

        // Cells planned on these days before the period existed join it, so it is published (and locked) with them.
        var joined = await db.Set<RosterEntry>()
            .Where(r => r.PeriodId == null && r.Date >= period.FromDate && r.Date <= period.ToDate
                        && (period.DepartmentId == null || db.Set<Employee>().Any(e => e.Id == r.EmployeeId && e.DepartmentId == period.DepartmentId)))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.PeriodId, period.Id), ct);

        audit.Add(new AuditEntry(AuditCategories.Data, "roster.period_created",
            RosterService.Fit($"Roster period {period.Name} ({period.FromDate:dd MMM yyyy} to {period.ToDate:dd MMM yyyy}) opened as a draft with {joined} cell(s) already planned", 1000))
        {
            EntityType = nameof(RosterPeriod),
            EntityId = period.Id.ToString(),
            Details = new { period.DepartmentId, period.FromDate, period.ToDate, joined },
        });
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return period.Id;
    }

    public async Task<Result<RosterPeriodReview>> ReviewAsync(Guid id, CancellationToken ct)
    {
        var period = await db.Set<RosterPeriod>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        return period is null ? Error.NotFound(nameof(RosterPeriod), id) : await ReviewAsync(period, ct);
    }

    public async Task<Result<RosterPeriodDto>> PublishAsync(Guid id, PublishRosterPeriodRequest request, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var period = await LoadLockedAsync(id, request.Version, ct);
        if (period.IsFailure)
        {
            return period.Error!;
        }

        var review = await ReviewAsync(period.Value, ct);
        if (!review.CanPublish)
        {
            return Error.Conflict(BlockedCode,
                $"The roster for {period.Value.Name} breaks rules that block publishing. Fix the highlighted days, then publish.", review);
        }

        if (review.NeedsReason && !RosterService.HasReason(request.Reason))
        {
            return Error.Conflict(UnacknowledgedCode,
                $"The roster for {period.Value.Name} has warnings or days short of the minimum staff. Review them and give the reason for publishing anyway (at least 10 characters).",
                review);
        }

        var now = time.GetUtcNow();
        var published = period.Value.Publish(currentUser.UserId, now);
        if (published.IsFailure)
        {
            return published.Error!;
        }

        var reason = RosterService.HasReason(request.Reason) ? request.Reason!.Trim() : "Published";
        period.Value.RevisionCount = 1;
        db.Add(new RosterRevision
        {
            FacilityId = period.Value.FacilityId,
            PeriodId = period.Value.Id,
            Number = 1,
            Kind = RosterRevisionKind.Published,
            Reason = RosterService.Fit(reason, 1000),
            ChangedBy = currentUser.UserId,
            ChangedByName = roster.ChangedByName,
            ChangedAt = now,
            Acknowledged = RosterService.Acknowledged(
                [.. review.Conflicts.Where(c => c.Severity != ConflictSeverity.Error)],
                [.. review.Gaps.Select(g => $"{g.DepartmentName ?? "Department"} {g.ShiftCode}, {g.Date:dd MMM}: {g.Rostered} of {g.Required} {g.Category} staff")]),
        });

        // Someone rostered with a lapsed council registration is published on the publisher's reason, audited as a save's would be.
        foreach (var entry in RosterService.OverrideAudits(review.Conflicts, reason))
        {
            audit.Add(entry);
        }

        audit.Add(new AuditEntry(AuditCategories.Data, "roster.published",
            RosterService.Fit($"Roster {period.Value.Name} published" + (review.NeedsReason ? $" with {review.Conflicts.Count} warning(s) and {review.Gaps.Count} coverage gap(s): {reason}" : string.Empty), 1000))
        {
            EntityType = nameof(RosterPeriod),
            EntityId = period.Value.Id.ToString(),
            Details = new { warnings = review.Conflicts.Count, gaps = review.Gaps.Count, reason },
        });
        await db.SaveChangesAsync(ct);

        // From now the doctors in it see outpatients only within their duty: bookings outside it are found, and the patients told.
        var rostered = await db.Set<RosterEntry>().AsNoTracking().Where(r => r.PeriodId == period.Value.Id).Select(r => r.EmployeeId).Distinct().ToListAsync(ct);
        await duty.ChangedAsync(
            rostered.SelectMany(e => new[] { (e, period.Value.FromDate), (e, period.Value.ToDate) }), $"roster {period.Value.Name} published", nameof(RosterPeriod), period.Value.Id, ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        var users = await (
                from r in db.Set<RosterEntry>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                join e in db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on r.EmployeeId equals e.Id
                where r.PeriodId == period.Value.Id && e.UserId != null && e.Status != EmployeeStatus.Separated
                select e.UserId!.Value)
            .Distinct()
            .ToListAsync(ct);
        users.Remove(currentUser.UserId ?? Guid.Empty);
        if (users.Count > 0)
        {
            await notifications.NotifyUsersAsync(users, $"Roster published: {period.Value.Name}",
                $"Your duties from {period.Value.FromDate:dd MMM} to {period.Value.ToDate:dd MMM yyyy} are published. See them under My HR.", "/hr/me/roster", "hr", "info", ct);
        }

        return (await GetAsync(period.Value.Id, ct)).Value;
    }

    public async Task<Result<RosterPeriodDto>> LockAsync(Guid id, LockRosterPeriodRequest request, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var period = await LoadLockedAsync(id, request.Version, ct);
        if (period.IsFailure)
        {
            return period.Error!;
        }

        var now = time.GetUtcNow();
        var locked = period.Value.Lock(currentUser.UserId, now);
        if (locked.IsFailure)
        {
            return locked.Error!;
        }

        period.Value.RevisionCount++;
        db.Add(new RosterRevision
        {
            FacilityId = period.Value.FacilityId,
            PeriodId = period.Value.Id,
            Number = period.Value.RevisionCount,
            Kind = RosterRevisionKind.Locked,
            Reason = "Locked for attendance and payroll",
            ChangedBy = currentUser.UserId,
            ChangedByName = roster.ChangedByName,
            ChangedAt = now,
        });
        audit.Add(new AuditEntry(AuditCategories.Data, "roster.locked", $"Roster {period.Value.Name} locked")
        {
            EntityType = nameof(RosterPeriod),
            EntityId = period.Value.Id.ToString(),
        });
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return (await GetAsync(period.Value.Id, ct)).Value;
    }

    public async Task<Result<IReadOnlyList<RosterRevisionDto>>> RevisionsAsync(Guid id, CancellationToken ct)
    {
        if (!await db.Set<RosterPeriod>().AnyAsync(p => p.Id == id, ct))
        {
            return Error.NotFound(nameof(RosterPeriod), id);
        }

        var revisions = await db.Set<RosterRevision>().AsNoTracking().Include(r => r.Changes)
            .Where(r => r.PeriodId == id)
            .OrderByDescending(r => r.Number)
            .ToListAsync(ct);
        return revisions.Select(r => new RosterRevisionDto(r.Id, r.Number, r.Kind, r.Reason, r.ChangedByName, r.ChangedAt, r.Acknowledged,
                [.. r.Changes.OrderBy(c => c.Date).ThenBy(c => c.EmployeeName, StringComparer.Ordinal)
                    .Select(c => new RosterRevisionChangeDto(c.EmployeeId, c.EmployeeName, c.Date, c.Before, c.After))]))
            .ToList();
    }

    /// <summary>
    /// Judges every cell of the period against the rules, with the cells either side of it as context, and finds the days its
    /// departments' shifts fall short of their minimum staff.
    /// </summary>
    internal async Task<RosterPeriodReview> ReviewAsync(RosterPeriod period, CancellationToken ct)
    {
        var entries = await db.Set<RosterEntry>().AsNoTracking().Where(r => r.PeriodId == period.Id).ToListAsync(ct);
        var employeeIds = entries.Select(e => e.EmployeeId).Distinct().ToList();
        var employees = await RosterEmployee.Query(db, db.Set<Employee>().Where(e => employeeIds.Contains(e.Id))).ToDictionaryAsync(e => e.Id, ct);
        var rules = await ruleBook.ForAsync(employees.Values, ct);
        var contextDays = employees.Keys.Select(id => rules(id).ContextDays).DefaultIfEmpty(RosterService.ContextDays).Max();
        var from = period.FromDate.AddDays(-contextDays);
        var to = period.ToDate.AddDays(contextDays);
        var context = await db.Set<RosterEntry>().AsNoTracking()
            .Where(r => employeeIds.Contains(r.EmployeeId) && r.Date >= from && r.Date <= to && r.PeriodId != period.Id)
            .ToListAsync(ct);

        var shiftIds = entries.Concat(context).Where(r => r.ShiftId is not null).Select(r => r.ShiftId!.Value).Distinct().ToList();
        var shifts = await db.Set<Shift>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(s => shiftIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var employment = employees.Values.ToDictionary(e => e.Id, e => new EmploymentWindow(e.JoiningDate, e.LeavingDate, e.Status != EmployeeStatus.Separated));
        var onLeave = await RosterService.FullDayLeaveAsync(db, employeeIds, from, to, ct);
        var registrations = RosterService.RegistrationsByEmployee(await RegistrationStanding.Recorded(db, employeeIds).ToListAsync(ct));

        var conflicts = RosterConflictDetector.Detect(
                entries.Select(r => RosterService.ToAssignment(r.EmployeeId, r.Date, r.ShiftId, r.IsWeekOff, shifts)).ToList(),
                context.Select(r => RosterService.ToAssignment(r.EmployeeId, r.Date, r.ShiftId, r.IsWeekOff, shifts)).ToList(),
                employment,
                onLeave,
                registrations: registrations,
                rules: rules)
            .Select(c => new RosterConflictDto(c.EmployeeId, employees.GetValueOrDefault(c.EmployeeId)?.Name, c.Date, c.Kind, c.Severity, c.Message))
            .ToList();
        var gaps = await coverage.GapsAsync(period, ct);
        var blocked = conflicts.Any(c => c.Severity == ConflictSeverity.Error);
        return new RosterPeriodReview(!blocked, conflicts.Any(c => c.Severity != ConflictSeverity.Error) || gaps.Count > 0, conflicts, gaps);
    }

    /// <summary>The period at the version the person saw, read again under the facility's roster lock.</summary>
    private async Task<Result<RosterPeriod>> LoadLockedAsync(Guid id, uint version, CancellationToken ct)
    {
        var facilityId = await db.Set<RosterPeriod>().Where(p => p.Id == id).Select(p => (Guid?)p.FacilityId).FirstOrDefaultAsync(ct);
        if (facilityId is null)
        {
            return Error.NotFound(nameof(RosterPeriod), id);
        }

        await RosterLocks.LockAsync(db, [facilityId.Value], ct);
        var period = await db.Set<RosterPeriod>().FirstAsync(p => p.Id == id, ct);
        if (period.Version != version)
        {
            return Error.ConcurrencyConflict;
        }

        db.SetExpectedVersion(period, version);
        return period;
    }

    /// <summary>
    /// Each period with its department's name and its cell count. A list is put in order here, on the period and its
    /// department, before the DTO is made: the database cannot sort by a property of a record built through its constructor,
    /// so an order on the DTO failed the month board's list with a server error.
    /// </summary>
    private IQueryable<RosterPeriodDto> Project(IQueryable<RosterPeriod> periods, bool newestFirst = false)
    {
        var rows = from p in periods
                   join d in db.Set<Department>() on p.DepartmentId equals d.Id into departments
                   from d in departments.DefaultIfEmpty()
                   select new { Period = p, DepartmentName = d != null ? d.Name : null };
        if (newestFirst)
        {
            rows = rows.OrderByDescending(r => r.Period.FromDate).ThenBy(r => r.DepartmentName).ThenBy(r => r.Period.Id);
        }

        return rows.Select(r => new RosterPeriodDto(r.Period.Id, r.Period.DepartmentId, r.DepartmentName, r.Period.FromDate, r.Period.ToDate,
            r.Period.Name, r.Period.Status, r.Period.PublishedAt, r.Period.LockedAt, r.Period.RevisionCount,
            db.Set<RosterEntry>().Count(e => e.PeriodId == r.Period.Id), r.Period.Version));
    }

    internal static string DefaultName(string? departmentName, DateOnly from, DateOnly to)
    {
        var dates = from.Day == 1 && to == from.AddMonths(1).AddDays(-1)
            ? from.ToString("MMMM yyyy", CultureInfo.InvariantCulture)
            : $"{from.ToString("dd MMM", CultureInfo.InvariantCulture)} – {to.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)}";
        return $"{departmentName ?? "All departments"} — {dates}";
    }
}
