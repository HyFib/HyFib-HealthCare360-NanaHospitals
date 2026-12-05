using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Coverage minimums (ROS-04): the fewest staff of a category each department needs on a shift, and the coverage of the
/// current facility's roster against them, day by day. Drafts count: this is what HR plans with.
/// </summary>
public sealed class RosterCoverageService(HospitalDbContext db, ICurrentUser currentUser)
{
    public const string ExistsCode = "roster.minimum_exists";

    public async Task<IReadOnlyList<CoverageMinimumDto>> ListAsync(Guid? departmentId, CancellationToken ct) =>
        await (
                from m in db.Set<CoverageMinimum>().AsNoTracking()
                join d in db.Set<Department>() on m.DepartmentId equals d.Id into departments
                from d in departments.DefaultIfEmpty()
                join s in db.Set<Shift>() on m.ShiftId equals s.Id into shifts
                from s in shifts.DefaultIfEmpty()
                where departmentId == null || m.DepartmentId == departmentId
                orderby d.Name, s.StartTime, m.Category
                select new CoverageMinimumDto(m.Id, m.DepartmentId, d != null ? d.Name : null, m.ShiftId, s != null ? s.Code : null, m.Category, m.Minimum, m.Version))
            .ToListAsync(ct);

    public async Task<Result<Guid>> CreateAsync(CreateCoverageMinimumRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        if (!await db.Set<Department>().AnyAsync(d => d.Id == request.DepartmentId, ct))
        {
            return Error.Field("departmentId", "Choose a department of this facility.");
        }

        if (!await db.Set<Shift>().AnyAsync(s => s.Id == request.ShiftId && s.IsActive, ct))
        {
            return Error.Field("shiftId", "Choose an active shift of this facility.");
        }

        if (await db.Set<CoverageMinimum>().AnyAsync(m => m.DepartmentId == request.DepartmentId && m.ShiftId == request.ShiftId && m.Category == request.Category, ct))
        {
            return Error.Conflict(ExistsCode, "The department already has a minimum for this shift and staff category: change that one.");
        }

        var minimum = new CoverageMinimum
        {
            FacilityId = facilityId,
            DepartmentId = request.DepartmentId,
            ShiftId = request.ShiftId,
            Category = request.Category,
            Minimum = request.Minimum,
        };
        db.Add(minimum);
        await db.SaveChangesAsync(ct);
        return minimum.Id;
    }

    public async Task<Result> UpdateAsync(Guid id, UpdateCoverageMinimumRequest request, CancellationToken ct)
    {
        var minimum = await db.Set<CoverageMinimum>().FirstOrDefaultAsync(m => m.Id == id, ct);
        if (minimum is null)
        {
            return Error.NotFound(nameof(CoverageMinimum), id);
        }

        db.SetExpectedVersion(minimum, request.Version);
        minimum.Minimum = request.Minimum;
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken ct)
    {
        var minimum = await db.Set<CoverageMinimum>().FirstOrDefaultAsync(m => m.Id == id, ct);
        if (minimum is null)
        {
            return Error.NotFound(nameof(CoverageMinimum), id);
        }

        db.Remove(minimum);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>Every minimum of the department (every department when null) on every day from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public async Task<Result<IReadOnlyList<CoverageDayDto>>> CoverageAsync(DateOnly from, DateOnly to, Guid? departmentId, bool shortOnly, CancellationToken ct)
    {
        if (to < from || to.DayNumber - from.DayNumber >= RosterPeriod.MaxDays)
        {
            return Error.Field("to", $"Choose up to {RosterPeriod.MaxDays} days, ending on or after the first.");
        }

        var days = await CountAsync(from, to, departmentId, ct);
        return Result<IReadOnlyList<CoverageDayDto>>.Ok(shortOnly ? [.. days.Where(d => d.IsShort)] : days);
    }

    /// <summary>The days a period's departments (all the facility's for a whole-facility period) fall short of their minimums.</summary>
    internal async Task<IReadOnlyList<CoverageDayDto>> GapsAsync(RosterPeriod period, CancellationToken ct) =>
        [.. (await CountAsync(period.FromDate, period.ToDate, period.DepartmentId, ct)).Where(d => d.IsShort)];

    private async Task<IReadOnlyList<CoverageDayDto>> CountAsync(DateOnly first, DateOnly last, Guid? departmentId, CancellationToken ct)
    {
        var minimums = await db.Set<CoverageMinimum>().AsNoTracking()
            .Where(m => departmentId == null || m.DepartmentId == departmentId)
            .ToListAsync(ct);
        if (minimums.Count == 0)
        {
            return [];
        }

        var departmentIds = minimums.Select(m => m.DepartmentId).Distinct().ToList();
        var duties = await (
                from r in db.Set<RosterEntry>().AsNoTracking()
                join e in db.Set<Employee>().AsNoTracking() on r.EmployeeId equals e.Id
                join g in db.Set<Designation>() on e.DesignationId equals g.Id into designations
                from g in designations.DefaultIfEmpty()
                where r.Date >= first && r.Date <= last && r.ShiftId != null && e.DepartmentId != null && departmentIds.Contains(e.DepartmentId.Value)
                select new CoverageDuty(r.EmployeeId, r.Date, r.ShiftId!.Value, e.DepartmentId, g != null ? (StaffCategory?)g.Category : null))
            .ToListAsync(ct);
        var onLeave = await RosterService.FullDayLeaveAsync(db, [.. duties.Select(d => d.EmployeeId).Distinct()], first, last, ct);
        var counts = CoverageCalculator.Count(
            minimums.Select(m => new CoverageNeed(m.DepartmentId, m.ShiftId, m.Category, m.Minimum)), duties, first, last, onLeave);

        var shiftIds = minimums.Select(m => m.ShiftId).Distinct().ToList();
        var shifts = await db.Set<Shift>().AsNoTracking().Where(s => shiftIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var departments = await db.Set<Department>().AsNoTracking().Where(d => departmentIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, ct);
        return [.. counts
            .Select(c => new CoverageDayDto(c.Date, c.DepartmentId, departments.GetValueOrDefault(c.DepartmentId), c.ShiftId,
                shifts.GetValueOrDefault(c.ShiftId)?.Code ?? "?", c.Category, c.Required, c.Rostered))
            .OrderBy(c => c.Date)
            .ThenBy(c => c.DepartmentName, StringComparer.Ordinal)
            .ThenBy(c => shifts.GetValueOrDefault(c.ShiftId)?.StartTime)
            .ThenBy(c => c.Category)];
    }
}
