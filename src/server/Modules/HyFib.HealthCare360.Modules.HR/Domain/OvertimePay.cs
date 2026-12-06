using System.Globalization;

namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>An approved overtime request, as payroll pays it.</summary>
/// <param name="StartTime">When it starts on its day: the requests of one day share what the reader proves in this order.</param>
/// <param name="Minutes">The minutes approved.</param>
public sealed record ApprovedOvertime(Guid RequestId, DateOnly WorkDate, TimeOnly StartTime, int Minutes);

/// <summary>One approved overtime request on a payslip: what was approved, what the reader proves, what is paid and at what rate.</summary>
/// <param name="ApprovedMinutes">The minutes approved for the request.</param>
/// <param name="EvidencedMinutes">
/// The overtime the attendance of the request's day proves, for all the day's requests together, less what another payroll has
/// already paid for the same day.
/// </param>
/// <param name="PaidMinutes">
/// What is paid: the day's requests together are paid the smaller of the minutes approved and the minutes proved, in whole blocks
/// (<see cref="OvertimeReconciliation.Payable"/>), shared out in the order they start, each taking what it asked for while any is left.
/// </param>
/// <param name="HourlyWage">The hourly wage of the salary structure in force on the day (<see cref="OvertimePay.HourlyWage"/>).</param>
/// <param name="Multiplier">The multiple of the hourly wage paid for an overtime hour, from the terms in force on the day.</param>
/// <param name="Amount"><paramref name="PaidMinutes"/> at <paramref name="Multiplier"/> times <paramref name="HourlyWage"/>, to the paisa.</param>
public sealed record OvertimePayItem(
    Guid RequestId, DateOnly WorkDate, int ApprovedMinutes, int EvidencedMinutes, int PaidMinutes, decimal HourlyWage, decimal Multiplier, decimal Amount);

/// <summary>What payroll knows of a day an employee has approved overtime on.</summary>
/// <param name="Computed">The day's attendance was worked out; until it is, the day proves nothing either way and nothing is paid for it.</param>
/// <param name="OvertimeMinutes">The overtime the day's attendance proves (<see cref="AttendanceDay.OvertimeMinutes"/>).</param>
/// <param name="Flags">How the day was marked on the reader: an OT-In never closed, an overtime start not marked.</param>
/// <param name="Closed">
/// The payroll of the day's month is approved, paid or locked, so its attendance is not worked out again: what the day proves is
/// final, unless that payroll is reopened.
/// </param>
/// <param name="PaidBefore">Minutes of the day other payrolls have already paid.</param>
/// <param name="HourlyWage">The hourly wage of the salary structure in force on the day (<see cref="OvertimePay.HourlyWage"/>).</param>
/// <param name="Terms">The overtime terms in force on the day.</param>
public sealed record OvertimeDayFacts(bool Computed, int OvertimeMinutes, AttendanceFlags Flags, bool Closed, int PaidBefore, decimal HourlyWage, OvertimeTerms Terms);

/// <summary>The overtime one payslip pays: an item for each request, and what payroll should know about them.</summary>
public sealed record OvertimePayslip(IReadOnlyList<OvertimePayItem> Items, IReadOnlyList<string> Warnings)
{
    public int PaidMinutes => Items.Sum(i => i.PaidMinutes);

    public decimal Amount => Items.Sum(i => i.Amount);
}

/// <summary>
/// What approved overtime pays (the Code on Wages, 2019, s.14): for each employee-day, the smaller of the minutes approved and the
/// minutes the attendance reader proves, rounded down to the policy's block, at the terms' multiple of the hourly wage. The
/// structure and the terms are those in force on the day worked, so overtime of November paid with December's salary is paid as
/// November would have paid it.
/// </summary>
public static class OvertimePay
{
    /// <summary>
    /// The ordinary hourly wage of a salary structure: its wages for a full month as the Code on Wages defines them (s.2(y); the
    /// heads it leaves out count only above half of all the pay, <see cref="ProvidentFund.Wages"/>), divided by the standard
    /// monthly hours, to the paisa, so the payslip shows the rate it pays at. The amounts are the structure's for a full month as
    /// the payroll reads them (a percentage head is that share of the basic, <see cref="PayrollCalculator.FullMonthEarnings"/>),
    /// whatever the month's attendance. The overtime head itself and pay on leaving are not in it.
    /// </summary>
    public static decimal HourlyWage(IReadOnlyList<SalaryLineInput> lines, decimal standardMonthlyHours)
    {
        if (standardMonthlyHours <= 0)
        {
            return 0;
        }

        var earnings = PayrollCalculator.FullMonthEarnings(lines)
            .Where(e => e.Line.Code != SalaryComponent.OvertimeCode && e.Line.Treatment != WageTreatment.PaidOnLeaving)
            .ToList();
        var wages = ProvidentFund.Wages(
            earnings.Where(e => e.Line.Treatment == WageTreatment.Wages).Sum(e => e.Amount),
            earnings.Where(e => e.Line.Treatment == WageTreatment.Excluded).Sum(e => e.Amount));
        return Money.Round(Money.Round(wages) / standardMonthlyHours);
    }

    /// <summary>
    /// Pays one employee-day: the day's approved requests together are paid the smaller of their minutes and
    /// <paramref name="evidencedMinutes"/>, rounded down to the block (<see cref="OvertimeReconciliation.Payable"/>, the rule the
    /// reconciliation shows), shared out in the order the requests start. A request another payroll already paid is not given
    /// here: its minutes are in <paramref name="paidBefore"/>, which the reader's evidence has already paid for, so the day is never
    /// paid more than it proves.
    /// </summary>
    /// <param name="requests">The day's approved requests not yet paid, all of one employee and one day.</param>
    /// <param name="evidencedMinutes">The overtime the day's attendance proves (<see cref="AttendanceDay.OvertimeMinutes"/>).</param>
    /// <param name="hourlyWage">The hourly wage of the structure in force on the day.</param>
    /// <param name="terms">The overtime terms in force on the day.</param>
    /// <param name="paidBefore">Minutes of the same day that other payrolls have paid already.</param>
    public static IReadOnlyList<OvertimePayItem> PayDay(IReadOnlyList<ApprovedOvertime> requests, int evidencedMinutes, decimal hourlyWage, OvertimeTerms terms, int paidBefore = 0)
    {
        var evidence = Math.Max(0, evidencedMinutes - Math.Max(0, paidBefore));
        var left = OvertimeReconciliation.Payable(requests.Sum(r => r.Minutes), evidence, terms.BlockMinutes);
        var items = new List<OvertimePayItem>(requests.Count);
        foreach (var request in requests.OrderBy(r => r.StartTime).ThenBy(r => r.RequestId))
        {
            var paid = Math.Clamp(request.Minutes, 0, left);
            left -= paid;
            items.Add(new OvertimePayItem(
                request.RequestId, request.WorkDate, request.Minutes, evidence, paid, hourlyWage, terms.RateMultiplier, Amount(paid, hourlyWage, terms.RateMultiplier)));
        }

        return items;
    }

    /// <summary><paramref name="paidMinutes"/> at <paramref name="multiplier"/> times the hourly wage, rounded to the paisa as the rest of the payroll rounds money.</summary>
    public static decimal Amount(int paidMinutes, decimal hourlyWage, decimal multiplier) => Money.Round(paidMinutes * hourlyWage * multiplier / 60m);

    /// <summary>
    /// The overtime of one payslip: each day of the employee's approved requests that no payroll has paid (<see cref="PayDay"/>),
    /// and a warning for what will not be paid as it was approved, so payroll can have it put right before approving: a day
    /// whose attendance is not worked out yet (not paid now: the first payroll after it is worked out pays it), more approved
    /// than the reader proves, an OT-In never closed, an overtime start not marked with OT-In.
    /// <para>
    /// A request stays unpaid, and comes back to every payroll, until one pays it something. One whose day's month is closed
    /// (<see cref="OvertimeDayFacts.Closed"/>) and that still pays nothing, or whose day was never worked out, is left out
    /// silently: what the day proves can no longer change, so the warning would come back every month to no purpose. The
    /// approvers saw the reader's evidence beside the request, and the reconciliation of its month shows it.
    /// </para>
    /// </summary>
    /// <param name="requests">The employee's approved requests not yet paid, from joining to the payroll month's end.</param>
    /// <param name="payrollYear">The payroll's year: a day of another year is named with its year.</param>
    /// <param name="facts">What payroll knows of a day the requests are for.</param>
    public static OvertimePayslip ForPayslip(IEnumerable<ApprovedOvertime> requests, int payrollYear, Func<DateOnly, OvertimeDayFacts> facts)
    {
        var items = new List<OvertimePayItem>();
        var warnings = new List<string>();
        foreach (var day in requests.GroupBy(r => r.WorkDate).OrderBy(g => g.Key))
        {
            var date = day.Key;
            var known = facts(date);
            var approved = day.Sum(r => r.Minutes);
            var when = date.ToString(date.Year == payrollYear ? "dd MMM" : "dd MMM yyyy", CultureInfo.InvariantCulture);
            if (!known.Computed)
            {
                if (!known.Closed)
                {
                    warnings.Add($"Overtime approved {Hours(approved)} h on {when} is not paid this month: the day's attendance has not been worked out yet. The first payroll after it is worked out pays it.");
                }

                continue;
            }

            var paid = PayDay([.. day], known.OvertimeMinutes, known.HourlyWage, known.Terms, known.PaidBefore);
            var paidMinutes = paid.Sum(i => i.PaidMinutes);
            if (known.Closed && paidMinutes == 0)
            {
                continue;
            }

            items.AddRange(paid);
            var proved = Math.Max(0, known.OvertimeMinutes - Math.Max(0, known.PaidBefore));
            if (approved > proved)
            {
                var reader = known.OvertimeMinutes > 0 ? $"the reader shows {Hours(known.OvertimeMinutes)} h" : "the reader shows none";
                var before = known.PaidBefore > 0 ? $", {Hours(known.PaidBefore)} h of it paid by an earlier payroll" : string.Empty;
                warnings.Add($"Overtime approved {Hours(approved)} h on {when}, {reader}{before}: {(paidMinutes > 0 ? $"{Hours(paidMinutes)} h paid" : "not paid")}.");
            }

            if (known.Flags.HasFlag(AttendanceFlags.OvertimeUnclosed))
            {
                warnings.Add($"An OT-In on {when} was never closed: correct the return time to pay it.");
            }

            if (known.Flags.HasFlag(AttendanceFlags.OvertimeStartInferred))
            {
                warnings.Add($"The start of the overtime on {when} was not marked with OT-In.");
            }
        }

        return new OvertimePayslip(items, warnings);
    }

    /// <summary>Minutes as hours with up to two decimals: "6.5", "1.83", "8".</summary>
    public static string Hours(int minutes) => (minutes / 60m).ToString("0.##", CultureInfo.InvariantCulture);
}
