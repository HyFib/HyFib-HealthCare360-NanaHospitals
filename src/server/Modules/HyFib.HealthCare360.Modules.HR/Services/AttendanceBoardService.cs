using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Attendance;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// The live attendance board (HR-04): where everyone whose attendance is kept stands now, read from the punches as they come
/// in, since a day's attendance is computed only once it is over (<see cref="AttendanceComputationJob"/>). Days are planned as
/// the computation plans them (roster, usual shift and weekly off, holidays, the shift read from the punches, approved
/// corrections: <see cref="AttendanceService.PlanDays"/>), so the board and the next morning's sheet agree
/// (<see cref="AttendanceNow"/>). Covers the signed-in user's facility, the day before yesterday to tomorrow: the shift read
/// on yesterday depends on the punches kept by the day before it, and a night shift that began yesterday may still be running.
/// </summary>
public sealed class AttendanceBoardService(HospitalDbContext db, TimeProvider time)
{
    public async Task<AttendanceBoardDto> BoardAsync(Guid? departmentId, CancellationToken ct)
    {
        var asOf = time.GetUtcNow();
        var now = HrClock.ToLocal(asOf);
        var today = DateOnly.FromDateTime(now);
        var (planFrom, planTo) = (today.AddDays(-2), today.AddDays(1));

        var employees = await db.Set<Employee>().AsNoTracking()
            .Where(e => !e.IsAttendanceExempt && e.JoiningDate <= today && (e.LeavingDate == null || e.LeavingDate >= today)
                        && (departmentId == null || e.DepartmentId == departmentId))
            .Select(e => new { e.Id, e.EmployeeCode, e.FullName, e.DepartmentId, e.DesignationId, e.DefaultShiftId, e.WeeklyOff, e.AutoShiftIds })
            .ToListAsync(ct);

        var devices = await db.Set<BiometricDevice>().AsNoTracking().OrderBy(d => d.Name).ToListAsync(ct);
        var terminals = devices.Where(d => d.IsActive)
            .Select(d => new BoardTerminalDto(d.Id, d.Name, d.Location, d.Connection, d.LastHandshakeAt, BiometricPullService.IsOnline(d, asOf)))
            .ToList();
        if (employees.Count == 0)
        {
            return new AttendanceBoardDto(asOf, today, [], terminals);
        }

        var shifts = await db.Set<Shift>().AsNoTracking().ToDictionaryAsync(s => s.Id, ct);
        var times = shifts.ToDictionary(s => s.Key, s => s.Value.ToTimes());
        var holidays = (await db.Set<Holiday>().AsNoTracking()
                .Where(h => h.Date >= planFrom && h.Date <= planTo && h.Kind != HolidayKind.Restricted)
                .Select(h => h.Date)
                .ToListAsync(ct))
            .ToHashSet();
        var roster = (await db.Set<RosterEntry>().AsNoTracking()
                .Where(r => r.Date >= planFrom && r.Date <= planTo)
                .Select(r => new { r.EmployeeId, r.Date, r.ShiftId, r.IsWeekOff })
                .ToListAsync(ct))
            .ToLookup(r => (r.EmployeeId, r.Date), r => (r.ShiftId, r.IsWeekOff));
        var leaves = (await db.Set<LeaveRequest>().AsNoTracking()
                .Where(l => l.Status == ApprovalStatus.Approved && l.FromDate <= planTo && l.ToDate >= planFrom)
                .ToListAsync(ct))
            .ToLookup(l => l.EmployeeId);
        var regularisations = (await db.Set<AttendanceRegularisation>().AsNoTracking()
                .Where(r => r.Status == ApprovalStatus.Approved && r.Date >= planFrom && r.Date <= planTo)
                .ToListAsync(ct))
            .ToLookup(r => r.EmployeeId);
        var punchFrom = HrClock.StartOfDayUtc(planFrom);
        var punchTo = HrClock.StartOfDayUtc(planTo.AddDays(1));
        var punches = (await db.Set<AttendancePunch>().AsNoTracking()
                .Where(p => p.EmployeeId != null && p.PunchedAt >= punchFrom && p.PunchedAt < punchTo)
                .Select(p => new { EmployeeId = p.EmployeeId!.Value, p.PunchedAt, p.BiometricDeviceId, p.StatusCode })
                .ToListAsync(ct))
            .ToLookup(p => p.EmployeeId, p => (At: HrClock.ToLocal(p.PunchedAt), DeviceId: p.BiometricDeviceId, Kind: OvertimeWindows.KindOf(p.StatusCode)));
        var departments = await db.Set<Department>().AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Name, ct);
        var designations = await db.Set<Designation>().AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Name, ct);
        var deviceNames = devices.ToDictionary(d => d.Id, d => d.Name);

        var rows = new List<AttendanceBoardRow>(employees.Count);
        foreach (var employee in employees)
        {
            var calendar = new List<CalendarDay>();
            var leaveDays = new Dictionary<DateOnly, decimal>();
            for (var date = planFrom; date <= planTo; date = date.AddDays(1))
            {
                calendar.Add(AttendanceService.CalendarFor(employee.DefaultShiftId, employee.WeeklyOff, date, [.. roster[(employee.Id, date)]], times, holidays));
                leaveDays[date] = leaves[employee.Id].Sum(l => l.PortionOn(date));
            }

            var approved = regularisations[employee.Id].ToList();
            var own = punches[employee.Id].ToList();
            // Read as the computation reads them: the shift from the regular punches, the overtime keys as overtime.
            var (plans, dayPunches) = AttendanceService.PlanDays(
                calendar, AttendanceService.AutoShifts(employee.DefaultShiftId, employee.AutoShiftIds, times), [.. own.Select(p => new DayPunch(p.At, p.Kind))], approved);
            var onDuty = approved.Where(r => r.Kind == RegularisationKind.OnDuty).Select(r => r.Date).ToHashSet();
            var live = AttendanceNow.At(now, plans, dayPunches, leaveDays, onDuty);

            // The terminal of the latest punch, unless that punch is a corrected time.
            var lastDevice = live.LastPunch is { } last ? own.Where(p => p.At == last).Select(p => p.DeviceId).FirstOrDefault() : null;
            var shift = live.Shift is { } choice ? shifts.GetValueOrDefault(choice.Id) : null;
            rows.Add(new AttendanceBoardRow(
                employee.Id,
                employee.EmployeeCode,
                employee.FullName,
                employee.DepartmentId,
                employee.DepartmentId is { } departmentKey ? departments.GetValueOrDefault(departmentKey) : null,
                employee.DesignationId is { } designationKey ? designations.GetValueOrDefault(designationKey) : null,
                live.Status,
                live.Date,
                live.Kind,
                shift?.Code,
                shift?.Name,
                live.Shift is { } started ? HrClock.ToUtc(started.Times.StartOn(live.Date)) : null,
                live.Shift is { } ending ? HrClock.ToUtc(ending.Times.EndOn(live.Date)) : null,
                live.IsDetected,
                live.FirstIn is { } firstIn ? HrClock.ToUtc(firstIn) : null,
                live.LastPunch is { } lastPunch ? HrClock.ToUtc(lastPunch) : null,
                lastDevice is { } deviceId ? deviceNames.GetValueOrDefault(deviceId) : null,
                live.PunchCount,
                live.LateMinutes,
                live.EarlyExitMinutes,
                live.LeaveDays));
        }

        return new AttendanceBoardDto(asOf, today, [.. rows.OrderBy(r => r.EmployeeName, StringComparer.OrdinalIgnoreCase)], terminals);
    }
}
