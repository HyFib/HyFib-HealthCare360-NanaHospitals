namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>
/// Loss of pay (LOP) for a payroll month of a structure paid by the hour (<see cref="PayBasis.Hourly"/>): the minutes short of
/// the schedule are charged at the hourly rate, the month's pay divided by the standard monthly hours, and turned into the days
/// of loss of pay <see cref="PayrollCalculator"/> takes (salary × payable days ÷ days in month), so the calculator is the same
/// for both bases and full attendance pays the full month in every month.
/// <para>
/// It mirrors <see cref="LopCalculator"/>: days before joining or after leaving are not payable; a day without computed
/// attendance counts as absent, a whole standard day short, and is reported so payroll can fix the data before approving;
/// attendance-exempt staff lose pay only for their unpaid leave, a standard day for each day of it (half for half a day); the
/// manual override wins.
/// </para>
/// <para>
/// A computed day whose hours short are not known (<see cref="AttendanceLopDay.ShortfallMinutes"/> null: worked out before they
/// were recorded) is not charged and not paid as a full day either: it is counted in
/// <see cref="LopResult.StaleAttendanceDays"/>, and payroll refuses the payslip until the month's attendance is worked out again.
/// Reading it as no time short would pay every absent day of it in full.
/// </para>
/// </summary>
public static class HourlyLopCalculator
{
    /// <summary>
    /// The decimals the days of loss of pay are kept to (a payslip's days, numeric(8,4)): the deduction is then within paise of
    /// the hours short at the hourly rate, ₹0.33 at most on ₹2,00,000 a month, where two decimals could be ₹33 out.
    /// </summary>
    public const int DayDecimals = 4;

    public static LopResult Compute(
        int year,
        int month,
        DateOnly joiningDate,
        DateOnly? leavingDate,
        bool attendanceExempt,
        IReadOnlyList<AttendanceLopDay> attendance,
        OvertimeTerms terms,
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
        if (lopDaysOverride is { } manual)
        {
            var overridden = Math.Clamp(manual, 0, employedDays);
            return new LopResult(daysInMonth, employedDays, employedDays - overridden, overridden, 0);
        }

        var byDate = attendance
            .Where(a => a.Date >= start && a.Date <= end)
            .GroupBy(a => a.Date)
            .ToDictionary(g => g.Key, g => g.First());

        decimal shortMinutes = 0;
        var missing = 0;
        var stale = 0;
        if (attendanceExempt)
        {
            shortMinutes = byDate.Values.Sum(a => a.UnpaidLeaveDays) * terms.StandardDayMinutes;
        }
        else
        {
            for (var date = start; date <= end; date = date.AddDays(1))
            {
                if (!byDate.TryGetValue(date, out var day))
                {
                    missing++;
                    shortMinutes += terms.StandardDayMinutes;
                }
                else if (day.ShortfallMinutes is { } minutes)
                {
                    shortMinutes += minutes;
                }
                else
                {
                    stale++;
                }
            }
        }

        var lop = Math.Clamp(Math.Round(shortMinutes / 60m * daysInMonth / terms.StandardMonthlyHours, DayDecimals, MidpointRounding.AwayFromZero), 0, employedDays);
        var charged = (int)Math.Round(shortMinutes, MidpointRounding.AwayFromZero);
        return new LopResult(daysInMonth, employedDays, employedDays - lop, lop, missing, charged, stale);
    }
}
