using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Rotation patterns (ROS-05): repeating sequences of shift codes, applied to a group of staff to fill a draft period. The
/// cells are saved as the planner's would be, with the same checks.
/// </summary>
public sealed class RotationService(HospitalDbContext db, ICurrentUser currentUser, IAuditLogger audit, RosterService roster)
{
    public const string NotDraftCode = "roster.rotation_not_draft";
    public const string UnknownShiftCode = "roster.rotation_unknown_shift";

    public async Task<IReadOnlyList<RotationPatternDto>> ListAsync(bool includeInactive, CancellationToken ct) =>
        (await db.Set<RotationPattern>().AsNoTracking().Where(p => includeInactive || p.IsActive).OrderBy(p => p.Name).ToListAsync(ct))
            .Select(ToDto)
            .ToList();

    public async Task<Result<Guid>> CreateAsync(SaveRotationPatternRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var steps = await StepsAsync(request.Steps, ct);
        if (steps.IsFailure)
        {
            return steps.Error!;
        }

        var pattern = new RotationPattern { FacilityId = facilityId, Name = request.Name.Trim(), Steps = steps.Value, IsActive = request.IsActive };
        db.Add(pattern);
        await db.SaveChangesAsync(ct);
        return pattern.Id;
    }

    public async Task<Result> UpdateAsync(Guid id, SaveRotationPatternRequest request, CancellationToken ct)
    {
        var pattern = await db.Set<RotationPattern>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (pattern is null)
        {
            return Error.NotFound(nameof(RotationPattern), id);
        }

        var steps = await StepsAsync(request.Steps, ct);
        if (steps.IsFailure)
        {
            return steps.Error!;
        }

        db.SetExpectedVersion(pattern, request.Version!.Value);
        pattern.Name = request.Name.Trim();
        pattern.Steps = steps.Value;
        pattern.IsActive = request.IsActive;
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken ct)
    {
        var pattern = await db.Set<RotationPattern>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (pattern is null)
        {
            return Error.NotFound(nameof(RotationPattern), id);
        }

        db.Remove(pattern);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// Fills a draft period with a rotation for its members, each from their start step on the first day filled. Days already
    /// planned are kept unless the request overwrites them. Refused outside a draft: a published roster changes cell by cell,
    /// with a reason.
    /// </summary>
    public async Task<Result<RosterSaveResult>> ApplyAsync(Guid periodId, ApplyRotationRequest request, CancellationToken ct)
    {
        var period = await db.Set<RosterPeriod>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == periodId, ct);
        if (period is null)
        {
            return Error.NotFound(nameof(RosterPeriod), periodId);
        }

        if (period.Status != RosterPeriodStatus.Draft)
        {
            return Error.Rule(NotDraftCode, $"The roster for {period.Name} is {period.Status.ToString().ToLowerInvariant()}: a rotation fills only a draft.");
        }

        var pattern = await db.Set<RotationPattern>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.PatternId && p.IsActive, ct);
        if (pattern is null)
        {
            return Error.NotFound(nameof(RotationPattern), request.PatternId);
        }

        var from = request.From ?? period.FromDate;
        var to = request.To ?? period.ToDate;
        if (from < period.FromDate || to > period.ToDate)
        {
            return Error.Field("from", $"Choose days within the period, {period.FromDate:dd MMM yyyy} to {period.ToDate:dd MMM yyyy}.");
        }

        var memberIds = request.Members.Select(m => m.EmployeeId).Distinct().ToList();
        var members = await db.Set<Employee>().AsNoTracking()
            .Where(e => memberIds.Contains(e.Id) && e.Status != EmployeeStatus.Separated)
            .Select(e => new { e.Id, e.FullName, e.DepartmentId })
            .ToListAsync(ct);
        if (members.Count != memberIds.Count)
        {
            return Error.Field("members", "Choose staff of this facility who are on the rolls.");
        }

        if (period.DepartmentId is { } departmentId && members.FirstOrDefault(m => m.DepartmentId != departmentId) is { } outsider)
        {
            return Error.Field("members", $"{outsider.FullName} is not in the department this period rosters.");
        }

        var codes = pattern.Steps.Where(s => s != RotationGenerator.OffCode).Distinct().ToList();
        var shifts = await db.Set<Shift>().AsNoTracking().Where(s => codes.Contains(s.Code) && s.IsActive).ToDictionaryAsync(s => s.Code, s => s.Id, ct);
        if (codes.FirstOrDefault(c => !shifts.ContainsKey(c)) is { } missing)
        {
            return Error.Rule(UnknownShiftCode, $"The rotation {pattern.Name} uses the shift {missing}, which is no longer an active shift here. Change the rotation first.");
        }

        var cells = RotationGenerator.Generate(pattern.Steps, [.. request.Members.Select(m => new RotationMember(m.EmployeeId, m.StartStep))], from, from, to);
        if (!request.Overwrite)
        {
            var planned = (await db.Set<RosterEntry>().AsNoTracking()
                    .Where(r => memberIds.Contains(r.EmployeeId) && r.Date >= from && r.Date <= to)
                    .Select(r => new { r.EmployeeId, r.Date })
                    .ToListAsync(ct))
                .Select(r => (r.EmployeeId, r.Date))
                .ToHashSet();
            cells = [.. cells.Where(c => !planned.Contains((c.EmployeeId, c.Date)))];
        }

        if (cells.Count == 0)
        {
            return new RosterSaveResult(0, 0, []);
        }

        var assignments = cells.Select(c => new RosterAssignmentInput(c.EmployeeId, c.Date, c.IsOff ? null : shifts[c.Code], c.IsOff, null)).ToList();
        audit.Add(new AuditEntry(AuditCategories.Data, "roster.rotation_applied",
            RosterService.Fit($"Rotation {pattern.Name} applied to {members.Count} staff in {period.Name}, {from:dd MMM} to {to:dd MMM yyyy}"
                + (request.Overwrite ? ", replacing what was planned" : ", on the days not yet planned"), 1000))
        {
            EntityType = nameof(RosterPeriod),
            EntityId = period.Id.ToString(),
            Details = new { patternId = pattern.Id, pattern.Steps, members = request.Members, from, to, request.Overwrite, cells = cells.Count },
        });

        // Nothing replaced is checked against a version: the planner asked for the period's days to be overwritten.
        return await roster.SaveAsync(new SaveRosterRequest(assignments, ReplaceExisting: request.Overwrite), checkVersions: false, ct);
    }

    /// <summary>The steps as stored, each an active shift of the facility or OFF.</summary>
    private async Task<Result<List<string>>> StepsAsync(IReadOnlyList<string> requested, CancellationToken ct)
    {
        var steps = requested.Select(RotationGenerator.Normalize).ToList();
        var codes = steps.Where(s => s != RotationGenerator.OffCode).Distinct().ToList();
        var known = await db.Set<Shift>().Where(s => codes.Contains(s.Code) && s.IsActive).Select(s => s.Code).ToListAsync(ct);
        return codes.FirstOrDefault(c => !known.Contains(c)) is { } unknown
            ? Error.Field("steps", $"{unknown} is not an active shift here. Use the shift codes, or {RotationGenerator.OffCode} for a week off.")
            : steps;
    }

    private static RotationPatternDto ToDto(RotationPattern p) => new(p.Id, p.Name, p.Steps, p.IsActive, p.Version);
}
