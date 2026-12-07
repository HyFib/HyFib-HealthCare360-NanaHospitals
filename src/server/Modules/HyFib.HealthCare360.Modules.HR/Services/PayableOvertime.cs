using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>An approved overtime request selected to be paid, as read from the database.</summary>
internal sealed record SelectedOvertime(Guid Id, Guid EmployeeId, DateOnly WorkDate, TimeOnly StartTime, int Minutes);

/// <summary>
/// What paying approved overtime needs: the facility's overtime terms (their standard monthly hours are also the divisor of the
/// hourly basis), each employee's selected requests with the attendance day each is read on, what the attendance of those days
/// proves and how it was marked, the minutes of those days already paid by something else, the months whose payroll is closed
/// (their attendance is final), and the salary structures of the employees with requests, which may be in force on days of
/// earlier months.
/// </summary>
internal sealed record OvertimeContext(
    IReadOnlyList<OvertimePolicy> Policies,
    ILookup<Guid, ApprovedOvertime> Requests,
    IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), (int Minutes, AttendanceFlags Flags)> Evidence,
    IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), int> PaidBefore,
    IReadOnlySet<int> ClosedMonths,
    IReadOnlyDictionary<Guid, IReadOnlyList<EmployeeSalaryStructure>> Structures)
{
    /// <summary>
    /// Whether the attendance of <paramref name="date"/> is still to be worked out: no attendance for it, in a month whose payroll is
    /// not closed, so the day can still prove overtime. A day of a closed month is final, worked out or not.
    /// </summary>
    public bool NotWorkedOut(Guid employeeId, DateOnly date) =>
        !Evidence.ContainsKey((employeeId, date)) && !ClosedMonths.Contains((date.Year * 100) + date.Month);
}

/// <summary>
/// Approved overtime as it is paid, by a payroll or by an employee's full and final settlement alike: each request read on its
/// attendance day (<see cref="OvertimeDays"/>), up to what that day proves less what was paid for it before, at the hourly wage of
/// the salary structure in force on the day and the terms in force on it (<see cref="OvertimePay.ForPayslip"/>).
/// </summary>
internal static class PayableOvertime
{
    /// <summary>
    /// The facts the <paramref name="requests"/> are paid on. The evidence is read on the attendance day each request is read on
    /// (the night's, for overtime the morning after a night shift), which may be in an earlier month (a late approval); so are the
    /// structures in force on those days.
    /// </summary>
    /// <param name="facilityId">The facility whose overtime terms and payroll months apply.</param>
    /// <param name="requests">The approved requests to be paid.</param>
    /// <param name="payrollRunId">
    /// The payroll being worked out, whose own settlements are not paid before (it is worked out again when it is approved) and whose
    /// month is not closed by it; none for the full and final settlement, before which everything settled was paid.
    /// </param>
    /// <param name="structuresTo">The last day a salary structure that may pay the overtime starts on.</param>
    public static async Task<OvertimeContext> LoadAsync(
        HospitalDbContext db, Guid facilityId, IReadOnlyList<SelectedOvertime> requests, Guid? payrollRunId, DateOnly structuresTo, CancellationToken ct)
    {
        var policies = await db.Set<OvertimePolicy>().AsNoTracking().Where(p => p.FacilityId == facilityId).ToListAsync(ct);
        if (requests.Count == 0)
        {
            return new OvertimeContext(
                policies, Array.Empty<ApprovedOvertime>().ToLookup(_ => Guid.Empty), new Dictionary<(Guid, DateOnly), (int, AttendanceFlags)>(),
                new Dictionary<(Guid, DateOnly), int>(), new HashSet<int>(), new Dictionary<Guid, IReadOnlyList<EmployeeSalaryStructure>>());
        }

        var days = await OvertimeAttendanceDays.ResolveAsync(db, requests.Select(r => new OvertimeStart(r.EmployeeId, r.WorkDate, r.StartTime)), ct);
        var approved = requests.ToLookup(
            r => r.EmployeeId,
            r => new ApprovedOvertime(r.Id, r.WorkDate, r.StartTime, r.Minutes, days[new OvertimeStart(r.EmployeeId, r.WorkDate, r.StartTime)]));

        // Only the employee-days the requests are read on, not every day between the first and the last of them.
        var employeeIds = requests.Select(r => r.EmployeeId).Distinct().ToList();
        var wanted = approved.SelectMany(g => g.Select(r => (EmployeeId: g.Key, Date: r.Day))).ToHashSet();
        var dates = wanted.Select(k => k.Date).Distinct().ToList();
        var evidence = (await db.Set<AttendanceDay>().AsNoTracking()
                .Where(a => employeeIds.Contains(a.EmployeeId) && dates.Contains(a.Date))
                .Select(a => new { a.EmployeeId, a.Date, a.OvertimeMinutes, a.Flags })
                .ToListAsync(ct))
            .Where(a => wanted.Contains((a.EmployeeId, a.Date)))
            .GroupBy(a => (a.EmployeeId, a.Date))
            .ToDictionary(g => g.Key, g => (g.First().OvertimeMinutes, g.First().Flags));

        // What was paid before for the same attendance days (a second request of a day approved after the first was paid): a day is
        // never paid more than it proves, whichever payroll, or the settlement, pays its requests. A paid request is read on its own
        // attendance day too, so those asked for the day after each are looked at as well (the morning after a night shift).
        var askedOn = dates.Concat(dates.Select(d => d.AddDays(1))).Distinct().ToList();
        var others = db.Set<OvertimeSettlement>().AsQueryable();
        if (payrollRunId is { } own)
        {
            others = others.Where(s => s.PayrollRunId == null || s.PayrollRunId != own);
        }

        var settled = await (
                from settlement in others
                join request in db.Set<OvertimeRequest>() on settlement.OvertimeRequestId equals request.Id
                where employeeIds.Contains(settlement.EmployeeId) && askedOn.Contains(request.WorkDate)
                select new { request.EmployeeId, request.WorkDate, request.StartTime, settlement.PaidMinutes })
            .ToListAsync(ct);
        var settledDays = await OvertimeAttendanceDays.ResolveAsync(db, settled.Select(p => new OvertimeStart(p.EmployeeId, p.WorkDate, p.StartTime)), ct);
        var paidBefore = settled
            .Select(p => (Key: (p.EmployeeId, Date: settledDays[new OvertimeStart(p.EmployeeId, p.WorkDate, p.StartTime)]), p.PaidMinutes))
            .Where(p => wanted.Contains(p.Key))
            .GroupBy(p => p.Key)
            .ToDictionary(g => g.Key, g => g.Sum(p => p.PaidMinutes));

        // A month whose payroll is approved, paid or locked is not worked out again (AttendanceService), so what its days prove is final.
        var closed = (await db.Set<PayrollRun>().AsNoTracking()
                .Where(r => r.FacilityId == facilityId && r.Id != payrollRunId && r.Status != PayrollRunStatus.Draft && r.Status != PayrollRunStatus.Processed)
                .Select(r => (r.Year * 100) + r.Month)
                .ToListAsync(ct))
            .ToHashSet();

        var structures = (await db.Set<EmployeeSalaryStructure>().AsNoTracking().Include(s => s.Lines)
                .Where(s => employeeIds.Contains(s.EmployeeId) && s.EffectiveFrom <= structuresTo)
                .ToListAsync(ct))
            .GroupBy(s => s.EmployeeId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<EmployeeSalaryStructure>)[.. g.OrderBy(s => s.EffectiveFrom)]);

        return new OvertimeContext(policies, approved, evidence, paidBefore, closed, structures);
    }

    /// <summary>
    /// What <paramref name="requests"/> of one employee pay (<see cref="OvertimePay.ForPayslip"/>), each attendance day at the hourly
    /// wage of the structure in force on it and the terms in force on it: overtime of an earlier month is paid as that month would
    /// have paid it.
    /// </summary>
    /// <param name="year">The year of the payroll, or of the settlement's last working day: a day of another year is named with its year.</param>
    /// <param name="fallback">The structure that pays a day no structure of the employee was in force on, nor followed.</param>
    /// <param name="linesOf">A structure's pay heads as the payroll calculator reads them.</param>
    public static OvertimePayslip Pay(
        IEnumerable<ApprovedOvertime> requests, Guid employeeId, int year, OvertimeContext overtime, EmployeeSalaryStructure fallback,
        Func<EmployeeSalaryStructure, IReadOnlyList<SalaryLineInput>> linesOf) =>
        OvertimePay.ForPayslip(requests, year, date =>
        {
            var structure = StructureOn(overtime.Structures.GetValueOrDefault(employeeId), date) ?? fallback;
            var terms = OvertimeTerms.InForce(overtime.Policies, date);
            var computed = overtime.Evidence.TryGetValue((employeeId, date), out var evidence);
            return new OvertimeDayFacts(
                computed,
                evidence.Minutes,
                evidence.Flags,
                overtime.ClosedMonths.Contains((date.Year * 100) + date.Month),
                overtime.PaidBefore.GetValueOrDefault((employeeId, date)),
                OvertimePay.HourlyWage(linesOf(structure), terms.StandardMonthlyHours),
                terms);
        });

    /// <summary>
    /// The structure in force on <paramref name="date"/>; before the first one, the first, as a month's first structure pays from the
    /// month's start.
    /// </summary>
    private static EmployeeSalaryStructure? StructureOn(IReadOnlyList<EmployeeSalaryStructure>? structures, DateOnly date) =>
        structures?.LastOrDefault(s => s.IsEffectiveOn(date)) ?? structures?.FirstOrDefault(s => s.EffectiveFrom > date);
}
