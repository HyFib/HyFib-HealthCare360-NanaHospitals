namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>Loss-of-pay facts of one computed attendance day.</summary>
/// <param name="ShortfallMinutes">
/// How far the day fell short of its schedule beyond grace, plus its unpaid leave (<see cref="AttendanceDay.ShortfallMinutes"/>):
/// what staff paid by the hour lose (<see cref="HourlyLopCalculator"/>). Null on a day worked out before hours short were
/// recorded, which cannot be paid by the hour; the day-basis <see cref="LopCalculator"/> does not read it.
/// </param>
public sealed record AttendanceLopDay(DateOnly Date, decimal AbsentDays, decimal UnpaidLeaveDays, int? ShortfallMinutes = 0);

/// <param name="ShortfallMinutes">The minutes short the hourly basis charged (<see cref="HourlyLopCalculator"/>); 0 on the day basis.</param>
/// <param name="StaleAttendanceDays">
/// Days of the employed part of the month whose attendance was worked out before hours short were recorded, so the hourly basis
/// cannot pay them (<see cref="HourlyLopCalculator"/>): the month's attendance must be worked out again first. 0 on the day basis.
/// </param>
public sealed record LopResult(
    int DaysInMonth, int EmployedDays, decimal PayableDays, decimal LopDays, int MissingAttendanceDays, int ShortfallMinutes = 0, int StaleAttendanceDays = 0)
{
    /// <summary>
    /// The month's loss of pay when salary structures split it (a revision during the month), each part worked out on its own
    /// basis, by the day or by the hour: the parts' days on the rolls, payable days, loss of pay, days without attendance, minutes
    /// short and stale days added up. The parts cover the month's days once each, so this is what the month's earnings were paid on.
    /// </summary>
    public static LopResult Sum(IReadOnlyList<LopResult> parts) => new(
        parts[0].DaysInMonth,
        parts.Sum(p => p.EmployedDays),
        parts.Sum(p => p.PayableDays),
        parts.Sum(p => p.LopDays),
        parts.Sum(p => p.MissingAttendanceDays),
        parts.Sum(p => p.ShortfallMinutes),
        parts.Sum(p => p.StaleAttendanceDays));
}

/// <summary>
/// Loss of pay (LOP) for a payroll month on the calendar-day basis common in India (salary × payable days ÷ days in
/// month). Days before joining or after leaving are simply not payable. For employees who punch, a day without any
/// computed attendance counts as absent — and is reported, so payroll can fix missing data before approving.
/// Attendance-exempt staff lose pay only for unpaid leave. A manual override (from payroll inputs) wins.
/// </summary>
public static class LopCalculator
{
    public static LopResult Compute(
        int year,
        int month,
        DateOnly joiningDate,
        DateOnly? leavingDate,
        bool attendanceExempt,
        IReadOnlyList<AttendanceLopDay> attendance,
        decimal? lopDaysOverride = null)
    {
        var daysInMonth = DateTime.DaysInMonth(year, month);
        var monthStart = new DateOnly(year, month, 1);
        var monthEnd = new DateOnly(year, month, daysInMonth);
        var start = joiningDate > monthStart ? joiningDate : monthStart;
        var end = leavingDate is { } left && left < monthEnd ? left : monthEnd;
        if (end < start)
        {
            return new LopResult(daysInMonth, 0, 0, 0, 0);
        }

        var employedDays = end.DayNumber - start.DayNumber + 1;
        var byDate = attendance
            .Where(a => a.Date >= start && a.Date <= end)
            .GroupBy(a => a.Date)
            .ToDictionary(g => g.Key, g => g.First());

        decimal lop = 0;
        var missing = 0;
        if (lopDaysOverride is { } manual)
        {
            lop = manual;
        }
        else if (attendanceExempt)
        {
            lop = byDate.Values.Sum(a => a.UnpaidLeaveDays);
        }
        else
        {
            for (var date = start; date <= end; date = date.AddDays(1))
            {
                if (byDate.TryGetValue(date, out var day))
                {
                    lop += day.AbsentDays + day.UnpaidLeaveDays;
                }
                else
                {
                    missing++;
                    lop += 1;
                }
            }
        }

        lop = Math.Clamp(lop, 0, employedDays);
        return new LopResult(daysInMonth, employedDays, employedDays - lop, lop, missing);
    }
}
