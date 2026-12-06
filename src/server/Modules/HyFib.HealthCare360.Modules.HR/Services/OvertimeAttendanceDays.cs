using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>An overtime request as its attendance day is decided: whose it is, the day it starts as asked for, and when it starts.</summary>
internal readonly record struct OvertimeStart(Guid EmployeeId, DateOnly WorkDate, TimeOnly StartTime);

/// <summary>
/// The attendance day each overtime request is read on (<see cref="OvertimeDays.AttendanceDate"/>), from the shifts its day and the
/// day before were worked out on: payroll, the approvers' evidence and the reconciliation all read a request's overtime there, where
/// the reader put its OT-In. A day not worked out has no shift, so a request whose day before was not worked out is read on its own day.
/// </summary>
internal static class OvertimeAttendanceDays
{
    public static async Task<Dictionary<OvertimeStart, DateOnly>> ResolveAsync(HospitalDbContext db, IEnumerable<OvertimeStart> requests, CancellationToken ct)
    {
        var starts = requests.Distinct().ToList();
        if (starts.Count == 0)
        {
            return [];
        }

        var employeeIds = starts.Select(s => s.EmployeeId).Distinct().ToList();
        var dates = starts.SelectMany(s => new[] { s.WorkDate, s.WorkDate.AddDays(-1) }).Distinct().ToList();
        var wanted = starts.SelectMany(s => new[] { (s.EmployeeId, s.WorkDate), (s.EmployeeId, s.WorkDate.AddDays(-1)) }).ToHashSet();

        // The shift each day was planned on, as the computation saved it (a double duty's first shift and the others with it).
        var days = (await db.Set<AttendanceDay>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(a => employeeIds.Contains(a.EmployeeId) && dates.Contains(a.Date) && a.ShiftId != null)
                .Select(a => new { a.EmployeeId, a.Date, ShiftId = a.ShiftId!.Value, a.CombinedShiftIds })
                .ToListAsync(ct))
            .Where(a => wanted.Contains((a.EmployeeId, a.Date)))
            .ToList();
        if (days.Count == 0)
        {
            return starts.ToDictionary(s => s, s => s.WorkDate);
        }

        // A shift edited or retired since keeps the id the day was worked out on; its times now are the nearest there is.
        var shiftIds = days.SelectMany(d => d.CombinedShiftIds.Prepend(d.ShiftId)).Distinct().ToList();
        var times = (await db.Set<Shift>().IgnoreQueryFilters().AsNoTracking().Where(s => shiftIds.Contains(s.Id)).ToListAsync(ct))
            .ToDictionary(s => s.Id, s => s.ToTimes());
        var shiftOf = new Dictionary<(Guid EmployeeId, DateOnly Date), ShiftTimes>();
        foreach (var day in days)
        {
            var known = day.CombinedShiftIds.Prepend(day.ShiftId).Where(times.ContainsKey).Select(id => times[id]).ToList();
            if (known.Count > 0)
            {
                shiftOf[(day.EmployeeId, day.Date)] = ShiftTimes.Combine(known);
            }
        }

        return starts.ToDictionary(s => s, s => OvertimeDays.AttendanceDate(
            s.WorkDate,
            s.StartTime,
            shiftOf.GetValueOrDefault((s.EmployeeId, s.WorkDate.AddDays(-1))),
            shiftOf.GetValueOrDefault((s.EmployeeId, s.WorkDate))));
    }
}
