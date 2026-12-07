using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Daily attendance computation (HR-04): builds each employee-day from the roster (or default shift and weekly off; for staff
/// who work several shifts, the shift read from the punches, <see cref="ShiftDetector"/>), holidays, approved leave and
/// regularisations, allocates punches to days (night shifts!), reads the overtime marked with the terminal's overtime keys
/// (<see cref="OvertimeWindows"/>) and runs the pure <see cref="AttendanceCalculator"/>. Idempotent: re-running for a range recomputes it. Days of a month whose payroll is
/// approved, paid or locked are never changed: that month's pay is settled, so a day recomputed now (late punches, the nightly
/// catch-up, a recompute by hand) would only make the attendance disagree with the pay. Each batch of employees is written in a
/// transaction that holds the months' payroll locks (<see cref="PayrollRunLocks.LockMonthsAsync"/>) and reads which months are
/// closed under them, so a payroll approved while a long compute runs is either seen, and its month left alone, or waits for
/// the batch, whose changed loss of pay, overtime or hours short sends the processed payroll back to draft (finance-01, review
/// of 4 December 2026). Works without a signed-in user (nightly job), so the facility is always explicit.
/// </summary>
public sealed class AttendanceService(HospitalDbContext db, TimeProvider time)
{
    public const int MaxRangeDays = 62;
    private const int EmployeeBatchSize = 100;

    private sealed record EmployeeCalendar(Guid Id, DateOnly JoiningDate, DateOnly? LeavingDate, Guid? DefaultShiftId, Weekday? WeeklyOff, List<Guid> AutoShiftIds);

    /// <summary>
    /// Recomputes <paramref name="from"/>..<paramref name="to"/> (local dates) and returns the number of employee-days written.
    /// Days of months whose payroll is approved, paid or locked are left as they are.
    /// </summary>
    public async Task<int> ComputeAsync(Guid facilityId, DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, CancellationToken ct)
    {
        if (to < from)
        {
            return 0;
        }

        var employeesQuery = db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(e => e.FacilityId == facilityId && !e.IsAttendanceExempt && e.JoiningDate <= to && (e.LeavingDate == null || e.LeavingDate >= from));
        if (employeeIds is { Count: > 0 })
        {
            employeesQuery = employeesQuery.Where(e => employeeIds.Contains(e.Id));
        }

        var employees = await employeesQuery
            .Select(e => new EmployeeCalendar(e.Id, e.JoiningDate, e.LeavingDate, e.DefaultShiftId, e.WeeklyOff, e.AutoShiftIds))
            .ToListAsync(ct);
        if (employees.Count == 0)
        {
            return 0;
        }

        var shifts = await db.Set<Shift>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(s => s.FacilityId == facilityId)
            .ToDictionaryAsync(s => s.Id, s => s.ToTimes(), ct);
        var holidays = (await db.Set<Holiday>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(h => h.FacilityId == facilityId && h.Date >= from.AddDays(-1) && h.Date <= to.AddDays(1) && h.Kind != HolidayKind.Restricted)
                .Select(h => h.Date)
                .ToListAsync(ct))
            .ToHashSet();
        var leaveTypes = await db.Set<LeaveType>().AsNoTracking().ToDictionaryAsync(t => t.Id, ct);

        var written = 0;
        foreach (var batch in employees.Chunk(EmployeeBatchSize))
        {
            written += await ComputeBatchAsync(facilityId, batch, from, to, shifts, holidays, leaveTypes, ct);
            db.ChangeTracker.Clear();
        }

        return written;
    }

    /// <summary>
    /// The first day from <paramref name="from"/> to <paramref name="to"/> on which someone whose attendance is computed (on the
    /// rolls, not exempt) has none: a night the nightly run did not cover, however much was computed by hand on the days after.
    /// Days of months whose payroll is approved, paid or locked are not looked at, since they are not computed again. Null when
    /// there is none.
    /// </summary>
    internal async Task<DateOnly?> FirstUncomputedAsync(Guid facilityId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from)
        {
            return null;
        }

        var employees = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(e => e.FacilityId == facilityId && !e.IsAttendanceExempt && e.JoiningDate <= to && (e.LeavingDate == null || e.LeavingDate >= from))
            .Select(e => new { e.Id, e.JoiningDate, e.LeavingDate })
            .ToListAsync(ct);
        if (employees.Count == 0)
        {
            return null;
        }

        var computed = (await db.Set<AttendanceDay>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(a => a.FacilityId == facilityId && a.Date >= from && a.Date <= to)
                .Select(a => new { a.EmployeeId, a.Date })
                .ToListAsync(ct))
            .Select(a => (a.EmployeeId, a.Date))
            .ToHashSet();
        var closed = await ClosedMonthsAsync(facilityId, from, to, ct);
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            if (!closed.Contains(MonthKey(date))
                && employees.Any(e => e.JoiningDate <= date && (e.LeavingDate is null || e.LeavingDate >= date) && !computed.Contains((e.Id, date))))
            {
                return date;
            }
        }

        return null;
    }

    /// <summary>
    /// The months from <paramref name="from"/>'s to <paramref name="to"/>'s whose payroll at the facility is approved, paid or
    /// locked, so whose days <see cref="ComputeAsync"/> leaves as they are, in words ("November 2026"), oldest first.
    /// </summary>
    public async Task<IReadOnlyList<string>> ClosedMonthNamesAsync(Guid facilityId, DateOnly from, DateOnly to, CancellationToken ct) =>
        to < from
            ? []
            : [.. (await ClosedMonthsAsync(facilityId, from, to, ct)).Order()
                .Select(key => new DateOnly(key / 100, key % 100, 1).ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture))];

    /// <summary>The months (yyyymm) from <paramref name="from"/>'s to <paramref name="to"/>'s whose payroll at the facility is approved, paid or locked.</summary>
    private async Task<IReadOnlySet<int>> ClosedMonthsAsync(Guid facilityId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var (fromKey, toKey) = (MonthKey(from), MonthKey(to));
        return (await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(r => r.FacilityId == facilityId && r.Status != PayrollRunStatus.Draft && r.Status != PayrollRunStatus.Processed
                            && (r.Year * 100) + r.Month >= fromKey && (r.Year * 100) + r.Month <= toKey)
                .Select(r => (r.Year * 100) + r.Month)
                .ToListAsync(ct))
            .ToHashSet();
    }

    private static int MonthKey(DateOnly date) => (date.Year * 100) + date.Month;

    private async Task<int> ComputeBatchAsync(
        Guid facilityId,
        IReadOnlyList<EmployeeCalendar> batch,
        DateOnly from,
        DateOnly to,
        IReadOnlyDictionary<Guid, ShiftTimes> shifts,
        IReadOnlySet<DateOnly> holidays,
        IReadOnlyDictionary<Guid, LeaveType> leaveTypes,
        CancellationToken ct)
    {
        // The months' payroll locks, then which of them are closed, read under the locks: a payroll approved a moment ago is
        // seen, and one approved from now on waits until this batch commits (the caller's transaction, if it has one).
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await PayrollRunLocks.LockMonthsAsync(db, facilityId, from, to, ct);
        var closedMonths = await ClosedMonthsAsync(facilityId, from, to, ct);

        var ids = batch.Select(e => e.Id).ToList();
        var planFrom = from.AddDays(-1);
        var planTo = to.AddDays(1);

        var roster = (await db.Set<RosterEntry>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(r => ids.Contains(r.EmployeeId) && r.Date >= planFrom && r.Date <= planTo)
                .Select(r => new { r.EmployeeId, r.Date, r.ShiftId, r.IsWeekOff })
                .ToListAsync(ct))
            .ToLookup(r => (r.EmployeeId, r.Date));

        var leaves = (await db.Set<LeaveRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(l => ids.Contains(l.EmployeeId) && l.Status == ApprovalStatus.Approved && l.FromDate <= planTo && l.ToDate >= planFrom)
                .ToListAsync(ct))
            .ToLookup(l => l.EmployeeId);

        var regularisations = (await db.Set<AttendanceRegularisation>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(r => ids.Contains(r.EmployeeId) && r.Status == ApprovalStatus.Approved && r.Date >= planFrom && r.Date <= planTo)
                .ToListAsync(ct))
            .ToLookup(r => r.EmployeeId);

        // Each punch with the key it was pressed with: only the overtime keys are given a meaning (OvertimeWindows.KindOf).
        var punchFrom = HrClock.StartOfDayUtc(planFrom);
        var punchTo = HrClock.StartOfDayUtc(planTo.AddDays(1));
        var punches = (await db.Set<AttendancePunch>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(p => p.EmployeeId != null && ids.Contains(p.EmployeeId.Value) && p.PunchedAt >= punchFrom && p.PunchedAt < punchTo)
                .Select(p => new { EmployeeId = p.EmployeeId!.Value, p.PunchedAt, p.StatusCode })
                .ToListAsync(ct))
            .ToLookup(p => p.EmployeeId, p => new DayPunch(HrClock.ToLocal(p.PunchedAt), OvertimeWindows.KindOf(p.StatusCode)));

        var existing = await db.Set<AttendanceDay>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(a => ids.Contains(a.EmployeeId) && a.Date >= from && a.Date <= to)
            .ToDictionaryAsync(a => (a.EmployeeId, a.Date), ct);

        // The days with approved overtime: payroll pays the smaller of what was approved and what the day proves, so only there
        // does a change in the overtime a day proves change pay. Elsewhere it is a figure on a report, and sends nothing back. A
        // request is read on its own day or, the morning after a night shift, on the night's (OvertimeDays): both are counted, as
        // the shifts are being worked out again here.
        var overtimeApproved = (await db.Set<OvertimeRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(r => ids.Contains(r.EmployeeId) && r.Status == OvertimeStatus.Approved && r.WorkDate >= from && r.WorkDate <= planTo)
                .Select(r => new { r.EmployeeId, r.WorkDate })
                .ToListAsync(ct))
            .SelectMany(r => new[] { (r.EmployeeId, r.WorkDate), (r.EmployeeId, r.WorkDate.AddDays(-1)) })
            .ToHashSet();

        // The structures paid by the hour in force during the batch's months: only their payroll pays on a day's hours short
        // (HourlyLopCalculator), so only there does a change in them change pay. Elsewhere it is a figure on a report.
        var (monthStart, monthEnd) = (new DateOnly(from.Year, from.Month, 1), new DateOnly(to.Year, to.Month, 1).AddMonths(1).AddDays(-1));
        var hourly = (await db.Set<EmployeeSalaryStructure>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(s => ids.Contains(s.EmployeeId) && s.PayBasis == PayBasis.Hourly && s.EffectiveFrom <= monthEnd && (s.EffectiveTo == null || s.EffectiveTo >= monthStart))
                .Select(s => new { s.EmployeeId, s.EffectiveFrom, s.EffectiveTo })
                .ToListAsync(ct))
            .ToLookup(s => s.EmployeeId, s => (s.EffectiveFrom, s.EffectiveTo));

        var now = time.GetUtcNow();
        var written = 0;
        var payChanged = new HashSet<(int Year, int Month)>();
        foreach (var employee in batch)
        {
            var calendar = new List<CalendarDay>();
            for (var date = planFrom; date <= planTo; date = date.AddDays(1))
            {
                calendar.Add(CalendarFor(employee, date, roster[(employee.Id, date)].Select(r => (r.ShiftId, r.IsWeekOff)).ToList(), shifts, holidays));
            }

            // Days are planned from the regular punches; every punch is then allocated to them, an overtime that runs past its
            // day's punch window keeps the punch that ends it, and each day's punches are read into regular punches and overtime
            // windows.
            var approved = regularisations[employee.Id].ToList();
            var (plans, allPunches) = PlanDays(calendar, AutoShifts(employee, shifts), [.. punches[employee.Id]], approved);
            var allocated = OvertimeWindows.AttachOpenEnds(PunchAllocator.Allocate(plans.Select(p => p.Plan).ToList(), allPunches, p => p.At));

            foreach (var planned in plans.Where(p => p.Date >= from && p.Date <= to))
            {
                var (date, kind, plan) = (planned.Date, planned.Kind, planned.Plan);
                if (date < employee.JoiningDate || (employee.LeavingDate is { } left && date > left) || closedMonths.Contains(MonthKey(date)))
                {
                    continue;
                }

                var (leaveDays, leaveIsPaid) = LeaveOn(leaves[employee.Id], leaveTypes, date, kind != DayKind.Working);
                var dayRegularisations = approved.Where(r => r.Date == date).ToList();
                var dayPunches = allocated.TryGetValue(date, out var list) ? list : [];
                var (regular, overtimeWindows) = OvertimeWindows.Pair(dayPunches);
                var input = new AttendanceDayInput(
                    date,
                    kind,
                    plan.Shift,
                    regular,
                    leaveDays,
                    leaveIsPaid,
                    IsOnDuty: dayRegularisations.Any(r => r.Kind == RegularisationKind.OnDuty),
                    IsRegularised: dayRegularisations.Count > 0,
                    OvertimeWindows: overtimeWindows);
                var outcome = AttendanceCalculator.Calculate(input);
                if (planned.IsDetected)
                {
                    outcome = outcome with { Flags = outcome.Flags | AttendanceFlags.AutoShift };
                }

                // What payroll counts for a day with no computed attendance: a day's loss of pay (LopCalculator), no overtime, and,
                // for staff paid by the hour, a standard day short (the default terms' 8 hours; under other terms the payroll
                // approval's re-check still sees a difference).
                var (lossOfPayBefore, overtimeBefore, shortfallBefore) = (1m, 0, (int?)OvertimeTerms.Default.StandardDayMinutes);
                if (existing.TryGetValue((employee.Id, date), out var day))
                {
                    (lossOfPayBefore, overtimeBefore, shortfallBefore) = (day.LopDays, day.OvertimeMinutes, day.ShortfallMinutes);
                }
                else
                {
                    day = new AttendanceDay { FacilityId = facilityId, EmployeeId = employee.Id, Date = date };
                    db.Add(day);
                }

                if (day.Apply(outcome, planned.Shift, HrClock.ToUtc, dayPunches.Count, now).IsSuccess)
                {
                    written++;
                    if (ChangesPay(
                            lossOfPayBefore, day.LopDays, overtimeBefore, day.OvertimeMinutes, overtimeApproved.Contains((employee.Id, date)), shortfallBefore,
                            day.ShortfallMinutes, PaidByTheHourIn(hourly[employee.Id], date)))
                    {
                        payChanged.Add((date.Year, date.Month));
                    }
                }
            }
        }

        // A processed payroll was worked out with the loss of pay, the overtime proved for approved overtime and the hours short of
        // staff paid by the hour as they were (a correction approved since, leave decided, punches that came late): payroll pays all
        // three, so its month goes back to draft, to be processed again before it can be approved.
        if (payChanged.Count > 0)
        {
            await PayrollReprocessing.SendBackFacilityMonthsAsync(db, facilityId, payChanged, ct);
        }

        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return written;
    }

    /// <summary>
    /// Whether a day worked out again changes what a payroll pays, so that a processed payroll of its month goes back to draft: its
    /// loss of pay changed; the overtime it proves changed and overtime was approved for it (payroll pays the smaller of the two);
    /// or its hours short changed and the employee is paid by the hour that month. Hours short worked out for the first time on a
    /// day computed before they were recorded (none before) change no pay: a payroll by the hour refuses such a day rather than
    /// paying it.
    /// </summary>
    internal static bool ChangesPay(
        decimal lossOfPayBefore, decimal lossOfPayNow, int overtimeBefore, int overtimeNow, bool overtimeApproved, int? shortfallBefore, int? shortfallNow,
        bool paidByTheHour) =>
        lossOfPayNow != lossOfPayBefore
        || (overtimeApproved && overtimeNow != overtimeBefore)
        || (paidByTheHour && shortfallBefore is { } before && shortfallNow != before);

    /// <summary>
    /// Whether a structure paid by the hour is in force at some time in <paramref name="date"/>'s month: the payroll of that month
    /// then reads the day's hours short, for the month's loss of pay (on the structure in force at its end) or for the part of a
    /// revised month that structure pays.
    /// </summary>
    internal static bool PaidByTheHourIn(IEnumerable<(DateOnly From, DateOnly? To)> hourlyStructures, DateOnly date)
    {
        var monthStart = new DateOnly(date.Year, date.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        return hourlyStructures.Any(s => s.From <= monthEnd && (s.To is null || s.To >= monthStart));
    }

    /// <summary>
    /// Roster first (a rostered shift wins even on a public holiday — hospitals run 24×7), then rostered week off,
    /// holiday, fixed weekly off, and finally the default shift. A day the roster does not decide may have its shift read
    /// from the punches afterwards (<see cref="ShiftDetector"/>).
    /// </summary>
    internal static CalendarDay CalendarFor(
        Guid? defaultShiftId,
        Weekday? weeklyOff,
        DateOnly date,
        IReadOnlyList<(Guid? ShiftId, bool IsWeekOff)> rosterCells,
        IReadOnlyDictionary<Guid, ShiftTimes> shifts,
        IReadOnlySet<DateOnly> holidays)
    {
        if (ShiftChoice.Rostered([.. rosterCells.Select(c => c.ShiftId).OfType<Guid>()], shifts) is { } rostered)
        {
            return new CalendarDay(date, DayKind.Working, rostered, IsRostered: true);
        }

        if (rosterCells.Any(c => c.IsWeekOff))
        {
            return new CalendarDay(date, DayKind.WeekOff, null, IsRostered: true);
        }

        if (holidays.Contains(date))
        {
            return new CalendarDay(date, DayKind.Holiday, null, IsRostered: false);
        }

        if (weeklyOff is { } off && ToWeekday(date) == off)
        {
            return new CalendarDay(date, DayKind.WeekOff, null, IsRostered: false);
        }

        return new CalendarDay(
            date,
            DayKind.Working,
            defaultShiftId is { } usual && shifts.TryGetValue(usual, out var times) ? new ShiftChoice(usual, times) : null,
            IsRostered: false);
    }

    private static CalendarDay CalendarFor(
        EmployeeCalendar employee,
        DateOnly date,
        IReadOnlyList<(Guid? ShiftId, bool IsWeekOff)> rosterCells,
        IReadOnlyDictionary<Guid, ShiftTimes> shifts,
        IReadOnlySet<DateOnly> holidays) =>
        CalendarFor(employee.DefaultShiftId, employee.WeeklyOff, date, rosterCells, shifts, holidays);

    /// <summary>
    /// The days of <paramref name="calendar"/> as planned, and the punches to allocate to them: those from the terminals and the
    /// times of approved corrections. The shift of a day without a roster entry is read from its punches and corrected
    /// in-times (auto shift). A corrected out-time with no in-time is then placed by the day's shift (a night shift's morning
    /// out-punch is the next day's), so it falls in that day's punch window. The computation and the live board both plan
    /// days here, so they agree.
    /// </summary>
    internal static (IReadOnlyList<PlannedDay> Plans, IReadOnlyList<DateTime> Punches) PlanDays(
        IReadOnlyList<CalendarDay> calendar,
        IReadOnlyList<ShiftChoice> autoShifts,
        IReadOnlyList<DateTime> punches,
        IReadOnlyList<AttendanceRegularisation> approved)
    {
        var plans = ShiftDetector.Plan(calendar, autoShifts, punches.Concat(approved.Select(r => r.RequestedArrival).OfType<DateTime>()));
        var shiftOn = plans.ToDictionary(p => p.Date, p => p.Shift?.Times);
        return (plans, [.. punches.Concat(approved.SelectMany(r => r.RequestedPunches(shiftOn.GetValueOrDefault(r.Date))))]);
    }

    /// <summary>
    /// The days of <paramref name="calendar"/> as planned, and the punches to allocate to them, for punches whose key is known
    /// (<see cref="DayPunch"/>). The shift is read from the regular punches only: an overtime job at night (OT-In 21:00, OT-Out
    /// 02:00) must not make the day look like a night shift, nor a call-in on a week off like a shift worked. The overtime
    /// punches are allocated with the regular ones, and the times of approved corrections as regular punches, so a corrected
    /// return time closes an overtime left unclosed (<see cref="OvertimeWindows.Pair"/>).
    /// </summary>
    internal static (IReadOnlyList<PlannedDay> Plans, IReadOnlyList<DayPunch> Punches) PlanDays(
        IReadOnlyList<CalendarDay> calendar,
        IReadOnlyList<ShiftChoice> autoShifts,
        IReadOnlyList<DayPunch> punches,
        IReadOnlyList<AttendanceRegularisation> approved)
    {
        var (plans, regular) = PlanDays(calendar, autoShifts, [.. punches.Where(p => p.Kind == PunchKind.Regular).Select(p => p.At)], approved);
        return (plans, [.. punches.Where(p => p.Kind != PunchKind.Regular), .. regular.Select(at => new DayPunch(at, PunchKind.Regular))]);
    }

    /// <summary>
    /// The shifts a day's shift is read from: the employee's other shifts and the usual one. None when the employee has no
    /// other shifts, so their days are planned on the usual shift as before.
    /// </summary>
    internal static IReadOnlyList<ShiftChoice> AutoShifts(Guid? defaultShiftId, IReadOnlyCollection<Guid> autoShiftIds, IReadOnlyDictionary<Guid, ShiftTimes> shifts) =>
        autoShiftIds.Count == 0
            ? []
            : [.. autoShiftIds.Append(defaultShiftId ?? Guid.Empty).Distinct()
                .Where(shifts.ContainsKey)
                .Select(id => new ShiftChoice(id, shifts[id]))];

    private static IReadOnlyList<ShiftChoice> AutoShifts(EmployeeCalendar employee, IReadOnlyDictionary<Guid, ShiftTimes> shifts) =>
        AutoShifts(employee.DefaultShiftId, employee.AutoShiftIds, shifts);

    /// <summary>Approved leave on a date: its fraction and whether it is paid. Holidays/week offs count only for calendar-day types.</summary>
    private static (decimal Days, bool IsPaid) LeaveOn(IEnumerable<LeaveRequest> leaves, IReadOnlyDictionary<Guid, LeaveType> types, DateOnly date, bool isNonWorkingDay)
    {
        decimal days = 0;
        var paid = true;
        foreach (var leave in leaves)
        {
            var portion = leave.PortionOn(date);
            if (portion <= 0 || !types.TryGetValue(leave.LeaveTypeId, out var type) || (isNonWorkingDay && !type.CountsNonWorkingDays))
            {
                continue;
            }

            days += portion;
            paid &= type.IsPaid;
        }

        return (Math.Min(days, 1), paid);
    }

    internal static Weekday ToWeekday(DateOnly date) => date.DayOfWeek == DayOfWeek.Sunday ? Weekday.Sunday : (Weekday)(int)date.DayOfWeek;
}
