using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Features.Rostering;

/// <summary>/api/v1/hr/shifts and /api/v1/hr/roster — shift master and duty roster (HR-03).</summary>
internal static class RosterEndpoints
{
    /// <summary>The board shows a month and the days around it that complete its weeks.</summary>
    public const int MaxBoardDays = 42;

    public const int DefaultBoardPageSize = 50;

    public const int MaxBoardPageSize = 100;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/hr").WithTags("HR");

        group.MapGet("/shifts", ListShifts).RequireAnyPermission(HRPermissions.RosterManage, HRPermissions.AttendanceManage, HRPermissions.EmployeesRead);
        group.MapPost("/shifts", (SaveShiftRequest r, HospitalDbContext db, ICurrentUser u, CancellationToken ct) => SaveShift(null, r, db, u, ct))
            .RequirePermission(HRPermissions.RosterManage).WithValidation<SaveShiftRequest>();
        group.MapPut("/shifts/{id:guid}", (Guid id, SaveShiftRequest r, HospitalDbContext db, ICurrentUser u, CancellationToken ct) => SaveShift(id, r, db, u, ct))
            .RequirePermission(HRPermissions.RosterManage).WithValidation<SaveShiftRequest>().RequireVersion();

        group.MapGet("/roster", GetRoster).RequireAnyPermission(HRPermissions.RosterManage, HRPermissions.AttendanceManage);
        group.MapGet("/roster/board", GetBoard).RequireAnyPermission(HRPermissions.RosterManage, HRPermissions.AttendanceManage);
        group.MapPost("/roster/check", async (SaveRosterRequest r, RosterService roster, CancellationToken ct) => TypedResults.Ok(await roster.CheckAsync(r, ct)))
            .RequirePermission(HRPermissions.RosterManage).WithValidation<SaveRosterRequest>();
        group.MapPut("/roster", async (SaveRosterRequest r, RosterService roster, CancellationToken ct) => (await roster.SaveAsync(r, checkVersions: true, ct)).ToOk())
            .RequirePermission(HRPermissions.RosterManage).WithValidation<SaveRosterRequest>();
        group.MapPost("/roster/copy-week", async (CopyRosterWeekRequest r, RosterService roster, CancellationToken ct) => (await roster.CopyWeekAsync(r, ct)).ToOk())
            .RequirePermission(HRPermissions.RosterManage).WithValidation<CopyRosterWeekRequest>();
        group.MapDelete("/roster/{id:guid}", async (Guid id, string? reason, RosterService roster, CancellationToken ct) => (await roster.RemoveAsync(id, reason, ct)).ToNoContent())
            .RequirePermission(HRPermissions.RosterManage);
    }

    private static async Task<IResult> ListShifts(bool? includeInactive, HospitalDbContext db, CancellationToken ct)
    {
        var shifts = await db.Set<Shift>().AsNoTracking()
            .Where(s => includeInactive == true || s.IsActive)
            .OrderBy(s => s.StartTime).ThenBy(s => s.Code)
            .ToListAsync(ct);
        return TypedResults.Ok(shifts.Select(ToDto).ToList());
    }

    private static async Task<IResult> SaveShift(Guid? id, SaveShiftRequest request, HospitalDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var code = request.Code.Trim().ToUpperInvariant();
        if (await db.Set<Shift>().AnyAsync(s => s.Code == code && s.Id != id, ct))
        {
            return Error.Conflict("shift.code_in_use", $"Shift code {code} is already used.").ToProblem();
        }

        Shift shift;
        if (id is { } existingId)
        {
            var found = await db.Set<Shift>().FirstOrDefaultAsync(s => s.Id == existingId, ct);
            if (found is null)
            {
                return Error.NotFound(nameof(Shift), existingId).ToProblem();
            }

            shift = found;
            if (request.Version is { } version)
            {
                db.SetExpectedVersion(shift, version);
            }
        }
        else
        {
            if (user.FacilityId is not { } facilityId)
            {
                return Error.Rule("facility.required", "Select a facility first.").ToProblem();
            }

            shift = new Shift { FacilityId = facilityId };
            db.Add(shift);
        }

        var net = new ShiftTimes(request.StartTime, request.EndTime, request.BreakMinutes, 0, 0, 0, 0).NetMinutes;
        shift.Code = code;
        shift.Name = request.Name.Trim();
        shift.StartTime = request.StartTime;
        shift.EndTime = request.EndTime;
        shift.BreakMinutes = request.BreakMinutes;
        shift.GraceMinutes = request.GraceMinutes;
        shift.IsNightShift = request.IsNightShift;
        shift.FullDayMinutes = request.FullDayMinutes ?? Math.Max(30, net - 30);
        shift.HalfDayMinutes = request.HalfDayMinutes ?? Math.Max(30, net / 2);
        shift.OvertimeThresholdMinutes = request.OvertimeThresholdMinutes;
        shift.Color = string.IsNullOrWhiteSpace(request.Color) ? null : request.Color.ToUpperInvariant();
        shift.IsActive = request.IsActive;
        shift.AllowsOpd = request.AllowsOpd;

        if (shift.HalfDayMinutes >= shift.FullDayMinutes)
        {
            return Error.Field("halfDayMinutes", "A half day must be shorter than a full day.").ToProblem();
        }

        await db.SaveChangesAsync(ct);
        return id is null ? TypedResults.Created($"/api/v1/hr/shifts/{shift.Id}", new { shift.Id }) : TypedResults.NoContent();
    }

    private static async Task<IResult> GetRoster(DateOnly from, DateOnly to, Guid? departmentId, Guid? employeeId, HospitalDbContext db, CancellationToken ct)
    {
        if (to < from || to.DayNumber - from.DayNumber > 62)
        {
            return Error.Field("to", "Choose a range of at most 62 days.").ToProblem();
        }

        var rows = await (
                from r in db.Set<RosterEntry>().AsNoTracking()
                join e in db.Set<Employee>() on r.EmployeeId equals e.Id
                join s in db.Set<Shift>() on r.ShiftId equals s.Id into shifts
                from s in shifts.DefaultIfEmpty()
                where r.Date >= @from && r.Date <= to
                      && (departmentId == null || e.DepartmentId == departmentId)
                      && (employeeId == null || r.EmployeeId == employeeId)
                orderby e.FullName, r.Date, s != null ? s.StartTime : TimeOnly.MinValue
                select new RosterEntryDto(
                    r.Id, r.EmployeeId, e.EmployeeCode, e.FullName, r.Date, r.ShiftId, s != null ? s.Code : null, s != null ? s.Name : null,
                    s != null ? s.Color : null, s != null ? (TimeOnly?)s.StartTime : null, s != null ? (TimeOnly?)s.EndTime : null, r.IsWeekOff, r.Notes,
                    r.Version, r.PeriodId))
            .ToListAsync(ct);
        return TypedResults.Ok(rows);
    }

    /// <summary>
    /// The roster board (ROS-08): a page of the facility's staff on the rolls on some day of the range (or with a cell in it),
    /// by department and name, each with their cells. Filtered by department, staff category (of the designation) and a name
    /// or code; paged on the server, so a hospital of any size is planned without a cap on the staff shown.
    /// </summary>
    private static async Task<IResult> GetBoard(
        DateOnly from, DateOnly to, Guid? departmentId, StaffCategory? category, string? search, int? page, int? pageSize, HospitalDbContext db, CancellationToken ct)
    {
        if (to < from || to.DayNumber - from.DayNumber >= MaxBoardDays)
        {
            return Error.Field("to", $"Choose a range of at most {MaxBoardDays} days.").ToProblem();
        }

        var request = PageRequest.Create(page, Math.Min(pageSize ?? DefaultBoardPageSize, MaxBoardPageSize), search);
        var employees = db.Set<Employee>().AsNoTracking()
            .Where(e => (e.JoiningDate <= to && (e.LeavingDate == null || e.LeavingDate >= @from))
                        || db.Set<RosterEntry>().Any(r => r.EmployeeId == e.Id && r.Date >= @from && r.Date <= to));
        if (departmentId is not null)
        {
            employees = employees.Where(e => e.DepartmentId == departmentId);
        }

        if (request.SearchTerm is { } term)
        {
            var like = term.ToLikePattern();
            var code = term.ToUpperInvariant();
            employees = employees.Where(e => EF.Functions.ILike(e.FullName, like, QueryExtensions.LikeEscape) || e.EmployeeCode == code || e.EmployeeCode.EndsWith(code));
        }

        var rows = from e in employees
                   join d in db.Set<Department>() on e.DepartmentId equals d.Id into departments
                   from d in departments.DefaultIfEmpty()
                   join g in db.Set<Designation>() on e.DesignationId equals g.Id into designations
                   from g in designations.DefaultIfEmpty()
                   where category == null || (g != null && g.Category == category)
                   orderby d == null ? 1 : 0, d!.Name, e.FullName, e.EmployeeCode
                   select new
                   {
                       e.Id,
                       e.EmployeeCode,
                       e.FullName,
                       e.DepartmentId,
                       DepartmentName = d != null ? d.Name : null,
                       DesignationName = g != null ? g.Name : null,
                       Category = g != null ? (StaffCategory?)g.Category : null,
                       IsDoctor = e.PractitionerId != null,
                   };
        var total = await rows.CountAsync(ct);
        var people = await rows.Skip(request.Skip).Take(request.Take).ToListAsync(ct);
        var ids = people.Select(p => p.Id).ToList();
        var entries = (await (
                    from r in db.Set<RosterEntry>().AsNoTracking()
                    join s in db.Set<Shift>() on r.ShiftId equals s.Id into shifts
                    from s in shifts.DefaultIfEmpty()
                    where ids.Contains(r.EmployeeId) && r.Date >= @from && r.Date <= to
                    orderby r.Date, s != null ? s.StartTime : TimeOnly.MinValue
                    select new { r, s })
                .ToListAsync(ct))
            .ToLookup(x => x.r.EmployeeId);
        var items = people.Select(p => new RosterBoardRowDto(
                p.Id, p.EmployeeCode, p.FullName, p.DepartmentId, p.DepartmentName, p.DesignationName, p.Category, p.IsDoctor,
                [.. entries[p.Id].Select(x => new RosterEntryDto(
                    x.r.Id, p.Id, p.EmployeeCode, p.FullName, x.r.Date, x.r.ShiftId, x.s?.Code, x.s?.Name, x.s?.Color, x.s?.StartTime, x.s?.EndTime,
                    x.r.IsWeekOff, x.r.Notes, x.r.Version, x.r.PeriodId))]))
            .ToList();
        return TypedResults.Ok(new PagedResult<RosterBoardRowDto>(items, request.Page, request.Take, total));
    }

    internal static ShiftDto ToDto(Shift s) => new(
        s.Id, s.Code, s.Name, s.StartTime, s.EndTime, s.BreakMinutes, s.GraceMinutes, s.IsNightShift, s.HalfDayMinutes, s.FullDayMinutes,
        s.OvertimeThresholdMinutes, s.ToTimes().DurationMinutes, s.Color, s.IsActive, s.Version, s.AllowsOpd);
}
