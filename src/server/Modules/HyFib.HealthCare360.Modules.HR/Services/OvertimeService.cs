using System.Globalization;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Overtime;
using HyFib.HealthCare360.Platform.Notifications;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Overtime applied for in the application and approved twice (maker-checker): first by an Operations Department manager, then by
/// HR, two different people, neither of whom asked for it nor is the employee it is paid to (<see cref="OvertimeRequest"/> keeps
/// those rules, by user id). The approvals say overtime may be paid; payroll pays the smaller of them and what the attendance
/// reader proves, so this service also shows each request with the reader's evidence for its day, and a month's reconciliation
/// of the two.
/// </summary>
public sealed class OvertimeService(
    HospitalDbContext db,
    ICurrentUser currentUser,
    CurrentEmployee currentEmployee,
    HrApprovers approvers,
    INotificationService notifications,
    IAuditLogger audit,
    TimeProvider time)
{
    /// <summary>Refused: a version of the terms in a month whose payroll, or a later one's, is approved, paid or locked.</summary>
    public const string PolicyClosedMonthCode = "overtime.policy_closed_month";

    /// <summary>Refused: overtime that overlaps another pending or approved request of the employee.</summary>
    public const string OverlapCode = "overtime.overlap";

    /// <summary>Refused: overtime of an employee exempt from attendance, whose overtime no reader can prove.</summary>
    public const string AttendanceExemptCode = "overtime.attendance_exempt";

    /// <summary>
    /// Refused: overtime asked for, or finally approved, for an employee whose full and final settlement has been settled. Nothing
    /// would pay it: no payroll pays an employee once they have left, and the settlement is not settled again.
    /// </summary>
    public const string SettledOnLeavingCode = "overtime.settled_on_leaving";

    private const string SettledOnLeaving =
        "The employee's full and final settlement has been settled, so nothing would pay this overtime: no payroll pays an employee who has left, and the settlement is not settled again.";

    private const string ApproverLink = "/hr/overtime";
    private const string EmployeeLink = "/hr/me/overtime";

    // ---- Applying ----------------------------------------------------------------------------------------------------

    /// <summary>The signed-in employee asks for their own overtime.</summary>
    public async Task<Result<Guid>> RaiseOwnAsync(IOvertimeApplication application, CancellationToken ct)
    {
        var employee = await currentEmployee.IdAsync(ct);
        return employee.IsFailure ? employee.Error! : await RaiseAsync(employee.Value, application, onBehalf: false, ct);
    }

    /// <summary>HR asks for an employee's overtime (the employee did not, or cannot); it still goes through both approvals.</summary>
    public Task<Result<Guid>> RaiseOnBehalfAsync(Guid employeeId, IOvertimeApplication application, CancellationToken ct) =>
        RaiseAsync(employeeId, application, onBehalf: true, ct);

    private async Task<Result<Guid>> RaiseAsync(Guid employeeId, IOvertimeApplication application, bool onBehalf, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Error.Forbidden("auth.required", "Sign in first.");
        }

        var employee = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (employee is null)
        {
            return Error.NotFound(nameof(Employee), employeeId);
        }

        // On someone's behalf only for the facility one works in: the permission to do so is held for that facility.
        if (onBehalf && currentUser.FacilityId != employee.FacilityId)
        {
            return Error.Forbidden("hr.not_approver", "Only HR of the employee's facility asks for overtime on their behalf.");
        }

        // Overtime the morning after a night shift is read on the night's attendance (OvertimeDays), so it is the employee's to ask for
        // when they were on the rolls that night, as on the night of their last working day.
        if (!employee.IsEmployedOn(application.WorkDate)
            && !employee.IsEmployedOn((await OvertimeAttendanceDays.ResolveAsync(
                db, [new OvertimeStart(employeeId, application.WorkDate, application.StartTime)], ct)).Single().Value))
        {
            var night = employee.LeavingDate is { } left && application.WorkDate == left.AddDays(1)
                ? " Overtime the morning after a night shift on their last working day is read on that night: work the night's attendance out first."
                : string.Empty;
            return Error.Rule("overtime.not_employed", "The employee was not on the rolls on that date." + night);
        }

        // The settlement paid what was approved before it; overtime approved after it would be paid by nothing. Refused here, where it
        // can be explained.
        if (await StatutoryService.FullAndFinalSettledAsync(db, employeeId, ct))
        {
            return Error.Rule(SettledOnLeavingCode, SettledOnLeaving);
        }

        // Overtime is paid up to what the reader proves, and staff exempt from attendance do not punch: a request of theirs could
        // be approved twice and still never be paid. Refused here, where it can be explained, rather than left to payroll.
        if (employee.IsAttendanceExempt)
        {
            return Error.Rule(AttendanceExemptCode,
                "The employee is exempt from attendance, so the reader cannot prove overtime and it would not be paid. Record their attendance first (Employees → attendance exemption), then apply.");
        }

        var terms = await TermsAsync(employee.FacilityId, application.WorkDate, ct);
        var raised = OvertimeRequest.Raise(
            employee.FacilityId, employeeId, application.WorkDate, application.StartTime, application.EndTime, application.Category, application.Location,
            application.Place, application.Reason, userId, RequesterName(), onBehalf, terms, time.LocalToday(), time.GetUtcNow());
        if (raised.IsFailure)
        {
            return raised.Error!;
        }

        var request = raised.Value;

        // The same hours are not applied for twice, whoever asks: compared as the actual times, so a night overtime over midnight
        // meets the next morning's.
        var neighbours = await db.Set<OvertimeRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(r => r.EmployeeId == employeeId && r.WorkDate >= request.WorkDate.AddDays(-1) && r.WorkDate <= request.WorkDate.AddDays(1)
                        && (r.Status == OvertimeStatus.PendingOperations || r.Status == OvertimeStatus.PendingHr || r.Status == OvertimeStatus.Approved))
            .ToListAsync(ct);
        if (neighbours.Any(r => r.Overlaps(request.StartsAt, request.Minutes)))
        {
            return Error.Conflict(OverlapCode, "Another request of the employee covers some of these hours.");
        }

        db.Add(request);
        await db.SaveChangesAsync(ct);

        await notifications.NotifyPermissionHoldersAsync(HRPermissions.OvertimeOperations, employee.FacilityId,
            "Overtime to approve",
            $"{employee.FullName}: {Hours(request.Minutes)} h of overtime on {request.WorkDate:dd MMM yyyy} waits for Operations' approval.",
            ApproverLink, "hr", "info", ct);
        return request.Id;
    }

    /// <summary>Withdraws a request that is still waiting: by whoever asked for it, or by the employee it is for.</summary>
    public async Task<Result> CancelAsync(Guid id, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Error.Forbidden("auth.required", "Sign in first.");
        }

        var request = await db.Set<OvertimeRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(r => r.Id == id, ct);
        if (request is null)
        {
            return Error.NotFound(nameof(OvertimeRequest), id);
        }

        var cancelled = request.Cancel(userId, await EmployeeUserIdAsync(request.EmployeeId, ct), time.GetUtcNow());
        if (cancelled.IsSuccess)
        {
            await db.SaveChangesAsync(ct);
        }

        return cancelled;
    }

    // ---- Deciding ----------------------------------------------------------------------------------------------------

    /// <summary>Operations' decision, the first approval. <paramref name="text"/> is the note of an approval, the reason of a rejection.</summary>
    public Task<Result> DecideForOperationsAsync(Guid id, bool approve, string? text, CancellationToken ct) =>
        DecideAsync(id, OvertimeStage.Operations, approve, text, ct);

    /// <summary>HR's decision, the second and final approval. <paramref name="text"/> is the note of an approval, the reason of a rejection.</summary>
    public Task<Result> DecideForHrAsync(Guid id, bool approve, string? text, CancellationToken ct) =>
        DecideAsync(id, OvertimeStage.Hr, approve, text, ct);

    private async Task<Result> DecideAsync(Guid id, OvertimeStage stage, bool approve, string? text, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Error.Forbidden("auth.required", "Sign in first.");
        }

        // The decision, and the payroll it sends back, are saved together or not at all. The month's payroll is locked first, so a
        // payroll approved meanwhile is seen and one approved after waits: it then finds this request approved and pays it.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;

        // Read under the signed-in facility's filter: an approver decides the requests of the facility they work in.
        var request = await db.Set<OvertimeRequest>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (request is null)
        {
            return Error.NotFound(nameof(OvertimeRequest), id);
        }

        if (stage == OvertimeStage.Hr && approve)
        {
            // Asked for before the employee's full and final settlement and approved after it, it would be paid by nothing (the settlement
            // waits for the requests waiting when it is settled, so only one asked for at that very moment comes here).
            if (await StatutoryService.FullAndFinalSettledAsync(db, request.EmployeeId, ct))
            {
                return Error.Rule(SettledOnLeavingCode, SettledOnLeaving);
            }

            await PayrollRunLocks.LockMonthsAsync(db, request.FacilityId, request.WorkDate, request.WorkDate, ct);
        }

        var employeeUserId = await EmployeeUserIdAsync(request.EmployeeId, ct);
        var (name, now) = (RequesterName(), time.GetUtcNow());
        var result = (stage, approve) switch
        {
            (OvertimeStage.Operations, true) => request.ApproveByOperations(userId, name, text, employeeUserId, now),
            (OvertimeStage.Operations, false) => request.RejectByOperations(userId, name, text, employeeUserId, now),
            (_, true) => request.ApproveByHr(userId, name, text, employeeUserId, now),
            _ => request.RejectByHr(userId, name, text, employeeUserId, now),
        };
        if (result.IsFailure)
        {
            return result;
        }

        // An approved request is paid by the payroll of its month (or the next that is not yet approved): the processed runs
        // from that month are worked out again and pick it up.
        if (request.Status == OvertimeStatus.Approved)
        {
            await PayrollReprocessing.SendBackFacilityRunsFromAsync(db, request.FacilityId, request.WorkDate, ct);
        }

        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        await NotifyDecisionAsync(request, stage, approve, text, userId, ct);
        return Result.Success();
    }

    private async Task NotifyDecisionAsync(OvertimeRequest request, OvertimeStage stage, bool approve, string? text, Guid decidedBy, CancellationToken ct)
    {
        var names = await EmployeeNames.ByIdAsync(db, [request.EmployeeId], ct);
        var who = names.TryGetValue(request.EmployeeId, out var employee) ? employee.Name : "The employee";
        var what = $"{Hours(request.Minutes)} h of overtime on {request.WorkDate:dd MMM yyyy}";

        if (approve && stage == OvertimeStage.Operations)
        {
            await notifications.NotifyPermissionHoldersAsync(HRPermissions.OvertimeApprove, request.FacilityId,
                "Overtime to approve", $"{who}: {what} was approved by Operations and waits for HR's approval.", ApproverLink, "hr", "info", ct);
            await approvers.NotifyEmployeeAsync(request.EmployeeId, "Overtime approved by Operations",
                $"Your {what} was approved by Operations. HR approves it next.", EmployeeLink, ct);
            return;
        }

        var title = approve ? "Overtime approved" : "Overtime rejected";
        var body = approve
            ? $"Your {what} was approved. It is paid with payroll, up to the overtime your attendance shows."
            : $"Your {what} was rejected by {(stage == OvertimeStage.Operations ? "Operations" : "HR")}." + (string.IsNullOrWhiteSpace(text) ? string.Empty : $" Reason: {text.Trim()}");
        await approvers.NotifyEmployeeAsync(request.EmployeeId, title, body, EmployeeLink, ct);

        // Whoever asked for it on the employee's behalf hears too (the employee, who asked for their own, is told above).
        var employeeUserId = await EmployeeUserIdAsync(request.EmployeeId, ct);
        if (request.RaisedOnBehalf && request.RequestedByUserId != decidedBy && request.RequestedByUserId != employeeUserId)
        {
            await notifications.NotifyUsersAsync([request.RequestedByUserId], title, $"{who}: {what}. {(approve ? "Approved." : "Rejected.")}", ApproverLink, "hr", "info", ct);
        }
    }

    // ---- Lists ---------------------------------------------------------------------------------------------------------

    /// <summary>The signed-in employee's own requests, from any facility: waiting ones first, then the latest day.</summary>
    public async Task<Result<PagedResult<OvertimeRequestDto>>> MineAsync(PageRequest page, CancellationToken ct)
    {
        var employee = await currentEmployee.IdAsync(ct);
        if (employee.IsFailure)
        {
            return employee.Error!;
        }

        var requests = db.Set<OvertimeRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().Where(r => r.EmployeeId == employee.Value);
        return await PageAsync(requests, page, ct);
    }

    /// <summary>Requests waiting for Operations' approval at the signed-in facility, the oldest day first.</summary>
    public Task<PagedResult<OvertimeRequestDto>> OperationsQueueAsync(PageRequest page, CancellationToken ct) =>
        PageAsync(db.Set<OvertimeRequest>().AsNoTracking().Where(r => r.Status == OvertimeStatus.PendingOperations), page, ct, oldestFirst: true);

    /// <summary>Requests Operations approved, waiting for HR's, at the signed-in facility, the oldest day first.</summary>
    public Task<PagedResult<OvertimeRequestDto>> HrQueueAsync(PageRequest page, CancellationToken ct) =>
        PageAsync(db.Set<OvertimeRequest>().AsNoTracking().Where(r => r.Status == OvertimeStatus.PendingHr), page, ct, oldestFirst: true);

    /// <summary>Every request of the signed-in facility, with the filters HR uses.</summary>
    public Task<PagedResult<OvertimeRequestDto>> AllAsync(
        PageRequest page, OvertimeStatus? status, DateOnly? from, DateOnly? to, Guid? employeeId, Guid? departmentId, CancellationToken ct)
    {
        var requests = db.Set<OvertimeRequest>().AsNoTracking();
        if (status is { } s)
        {
            requests = requests.Where(r => r.Status == s);
        }

        if (from is { } start)
        {
            requests = requests.Where(r => r.WorkDate >= start);
        }

        if (to is { } end)
        {
            requests = requests.Where(r => r.WorkDate <= end);
        }

        if (employeeId is { } one)
        {
            requests = requests.Where(r => r.EmployeeId == one);
        }

        if (departmentId is { } department)
        {
            var members = db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(e => e.DepartmentId == department).Select(e => e.Id);
            requests = requests.Where(r => members.Contains(r.EmployeeId));
        }

        return PageAsync(requests, page, ct);
    }

    private async Task<PagedResult<OvertimeRequestDto>> PageAsync(IQueryable<OvertimeRequest> requests, PageRequest page, CancellationToken ct, bool oldestFirst = false)
    {
        var ordered = oldestFirst
            ? requests.OrderBy(r => r.WorkDate).ThenBy(r => r.RequestedAt)
            : requests.OrderByDescending(r => r.Status == OvertimeStatus.PendingOperations || r.Status == OvertimeStatus.PendingHr).ThenByDescending(r => r.WorkDate).ThenBy(r => r.RequestedAt);
        var rows = await ordered.ToPagedResultAsync(page, ct);
        var dtos = await ToDtosAsync(rows.Items, ct);
        return new PagedResult<OvertimeRequestDto>(dtos, rows.Page, rows.PageSize, rows.TotalCount);
    }

    /// <summary>
    /// The requests named (employee, department, from any facility: an employee who moved keeps the requests of the branch they
    /// worked at), each with the reader's evidence for its day and the payroll that paid it, read in queries of their own.
    /// </summary>
    private async Task<List<OvertimeRequestDto>> ToDtosAsync(IReadOnlyList<OvertimeRequest> requests, CancellationToken ct)
    {
        var employeeIds = requests.Select(r => r.EmployeeId).Distinct().ToList();
        var names = await EmployeeNames.ByIdAsync(db, employeeIds, ct);
        var departmentOf = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(e => employeeIds.Contains(e.Id)).Select(e => new { e.Id, e.DepartmentId }).ToDictionaryAsync(e => e.Id, e => e.DepartmentId, ct);
        var departmentIds = departmentOf.Values.OfType<Guid>().Distinct().ToList();
        var departmentNames = await db.Set<Department>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(d => departmentIds.Contains(d.Id)).Select(d => new { d.Id, d.Name }).ToDictionaryAsync(d => d.Id, d => d.Name, ct);
        var evidence = await EvidenceAsync(requests, ct);
        var paidIn = await PaidInAsync(requests, ct);

        return [.. requests.Select(r =>
        {
            var (code, name) = names.TryGetValue(r.EmployeeId, out var n) ? n : (string.Empty, string.Empty);
            var department = departmentOf.GetValueOrDefault(r.EmployeeId) is { } departmentId ? departmentNames.GetValueOrDefault(departmentId) : null;
            return new OvertimeRequestDto(
                r.Id, r.EmployeeId, code, name, department, r.WorkDate, r.StartTime, r.EndTime, r.Minutes, r.Category, r.Location, r.Place, r.Reason, r.Status,
                r.RequestedByName, r.RequestedAt, r.RaisedOnBehalf, r.OperationsApproverName, r.OperationsDecidedAt, r.OperationsNote, r.HrApproverName,
                r.HrDecidedAt, r.HrNote, r.RejectedAtStage, r.RejectionReason, r.CancelledAt,
                evidence.GetValueOrDefault(r.Id) ?? new OvertimeEvidenceDto(false, 0, 0, AttendanceFlags.None), r.Version,
                paidIn.GetValueOrDefault(r.Id));
        })];
    }

    /// <summary>
    /// What paid each approved request, from the settlements a payroll's approval, or the employee's full and final settlement, wrote
    /// (one in force per request; a reopened payroll's are removed). Read from any facility, as the requests are.
    /// </summary>
    private async Task<Dictionary<Guid, OvertimePaidInDto>> PaidInAsync(IReadOnlyList<OvertimeRequest> requests, CancellationToken ct)
    {
        var approved = requests.Where(r => r.Status == OvertimeStatus.Approved).Select(r => r.Id).ToList();
        if (approved.Count == 0)
        {
            return [];
        }

        return await db.Set<OvertimeSettlement>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(s => approved.Contains(s.OvertimeRequestId))
            .ToDictionaryAsync(s => s.OvertimeRequestId, s => new OvertimePaidInDto(s.PayrollRunId, s.Year, s.Month), ct);
    }

    /// <summary>
    /// What the attendance proves for each request, by request: read on the attendance day the request is read on, as payroll reads
    /// it (<see cref="OvertimeDays"/>: the night's, for overtime the morning after a night shift). A request whose day is not
    /// worked out yet has no entry.
    /// </summary>
    private async Task<Dictionary<Guid, OvertimeEvidenceDto>> EvidenceAsync(IReadOnlyList<OvertimeRequest> requests, CancellationToken ct)
    {
        if (requests.Count == 0)
        {
            return [];
        }

        var dayOf = await OvertimeAttendanceDays.ResolveAsync(db, requests.Select(StartOf), ct);

        // Only the days the requests are read on (a page holds a few dozen), not every day between the first and the last of them.
        var employeeIds = requests.Select(r => r.EmployeeId).Distinct().ToList();
        var wanted = dayOf.Select(d => (d.Key.EmployeeId, Date: d.Value)).ToHashSet();
        var dates = wanted.Select(k => k.Date).Distinct().ToList();
        var days = (await db.Set<AttendanceDay>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(a => employeeIds.Contains(a.EmployeeId) && dates.Contains(a.Date))
                .Select(a => new { a.EmployeeId, a.Date, a.WorkedMinutes, a.OvertimeMinutes, a.Flags, a.OvertimeWindowMinutes })
                .ToListAsync(ct))
            .Where(a => wanted.Contains((a.EmployeeId, a.Date)))
            .ToDictionary(a => (a.EmployeeId, a.Date));

        var evidence = new Dictionary<Guid, OvertimeEvidenceDto>(requests.Count);
        foreach (var request in requests)
        {
            var date = dayOf[StartOf(request)];
            if (days.TryGetValue((request.EmployeeId, date), out var day))
            {
                evidence[request.Id] = new OvertimeEvidenceDto(
                    true, day.WorkedMinutes, day.OvertimeMinutes, day.Flags, day.OvertimeWindowMinutes, date == request.WorkDate ? null : date);
            }
        }

        return evidence;
    }

    /// <summary>A request as its attendance day is decided (<see cref="OvertimeAttendanceDays"/>).</summary>
    private static OvertimeStart StartOf(OvertimeRequest request) => new(request.EmployeeId, request.WorkDate, request.StartTime);

    // ---- Reconciliation --------------------------------------------------------------------------------------------------

    /// <summary>
    /// A month's overtime at the signed-in facility, employee-day by employee-day: what the reader proves, what was approved, what
    /// waits, and what payroll will pay (the smaller of the first two, in whole blocks), with what needs HR's attention. Each
    /// request is on the attendance day it is read on, as payroll reads it (<see cref="OvertimeDays"/>): overtime asked for the
    /// morning after a night shift is on the night's day, so that asked for the 1st after the night of the month before's last day
    /// is in that month.
    /// </summary>
    public async Task<Result<OvertimeReconciliationDto>> ReconcileAsync(int year, int month, CancellationToken ct)
    {
        if (year is < 2000 or > 2100)
        {
            return Error.Field("year", "Choose a year between 2000 and 2100.");
        }

        if (month is < 1 or > 12)
        {
            return Error.Field("month", "Choose a month from 1 to 12.");
        }

        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Forbidden("auth.facility_required", "Choose the facility first.");
        }

        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var dayAfter = last.AddDays(1);
        var asked = await db.Set<OvertimeRequest>().AsNoTracking()
            .Where(r => r.WorkDate >= first && r.WorkDate <= dayAfter
                        && (r.Status == OvertimeStatus.PendingOperations || r.Status == OvertimeStatus.PendingHr || r.Status == OvertimeStatus.Approved))
            .ToListAsync(ct);
        var dayOf = await OvertimeAttendanceDays.ResolveAsync(db, asked.Select(StartOf), ct);
        var requests = asked.Select(r => (Request: r, Date: dayOf[StartOf(r)])).Where(r => r.Date >= first && r.Date <= last).ToList();
        var requested = requests.Select(r => r.Request.EmployeeId).Distinct().ToList();

        // The days the reader proves overtime for, those with an OT-In nothing closed (HR corrects the return time before payroll),
        // and the days of employees with requests (to tell "not worked out" from "none proved").
        var days = await db.Set<AttendanceDay>().AsNoTracking()
            .Where(a => a.Date >= first && a.Date <= last
                        && (a.OvertimeMinutes > 0 || a.Flags.HasFlag(AttendanceFlags.OvertimeUnclosed) || requested.Contains(a.EmployeeId)))
            .Select(a => new { a.EmployeeId, a.Date, a.OvertimeMinutes, a.Flags })
            .ToListAsync(ct);
        var policies = await db.Set<OvertimePolicy>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(p => p.FacilityId == facilityId).ToListAsync(ct);

        // Every day read tells whether a request's day was worked out; only days with overtime proved or asked for are listed (the
        // other days of an employee with a request prove nothing and ask for nothing).
        var evidence = days.ToDictionary(a => (a.EmployeeId, a.Date), a => (a.OvertimeMinutes, a.Flags));
        var keys = days.Where(a => a.OvertimeMinutes > 0 || a.Flags.HasFlag(AttendanceFlags.OvertimeUnclosed)).Select(a => (a.EmployeeId, a.Date))
            .Concat(requests.Select(r => (r.Request.EmployeeId, r.Date))).Distinct().ToList();
        var names = await EmployeeNames.ByIdAsync(db, keys.Select(k => k.EmployeeId), ct);

        var employees = keys.GroupBy(k => k.EmployeeId).Select(group =>
        {
            var rows = group.OrderBy(k => k.Date).Select(k =>
            {
                var onDay = requests.Where(r => r.Request.EmployeeId == k.EmployeeId && r.Date == k.Date).Select(r => r.Request).ToList();
                var computed = evidence.TryGetValue(k, out var day);
                var result = OvertimeReconciliation.Reconcile(
                    computed,
                    day.OvertimeMinutes,
                    onDay.Where(r => r.Status == OvertimeStatus.Approved).Sum(r => r.Minutes),
                    onDay.Where(r => r.IsPending).Sum(r => r.Minutes),
                    OvertimeTerms.InForce(policies, k.Date).BlockMinutes,
                    day.Flags.HasFlag(AttendanceFlags.OvertimeUnclosed));
                return new OvertimeReconciliationDayDto(
                    k.Date, computed, result.EvidencedMinutes, result.ApprovedMinutes, result.PendingMinutes, result.PayableMinutes, result.Exceptions, day.Flags);
            }).ToList();
            var (code, name) = names.TryGetValue(group.Key, out var n) ? n : (string.Empty, string.Empty);
            return new OvertimeReconciliationEmployeeDto(group.Key, code, name, Totals(rows), rows);
        }).OrderBy(e => e.EmployeeCode, StringComparer.Ordinal).ToList();

        return new OvertimeReconciliationDto(year, month, employees, Totals(employees.SelectMany(e => e.Days)));
    }

    private static OvertimeReconciliationTotalsDto Totals(IEnumerable<OvertimeReconciliationDayDto> days)
    {
        var list = days.ToList();
        return new OvertimeReconciliationTotalsDto(
            list.Count, list.Sum(d => d.EvidencedMinutes), list.Sum(d => d.ApprovedMinutes), list.Sum(d => d.PendingMinutes), list.Sum(d => d.PayableMinutes),
            list.Count(d => d.Exceptions.Count > 0));
    }

    // ---- Policy ----------------------------------------------------------------------------------------------------------

    /// <summary>The terms in force at the facility on <paramref name="date"/>: the policy version from the latest date on or before it, else the defaults.</summary>
    public async Task<OvertimeTerms> TermsAsync(Guid facilityId, DateOnly date, CancellationToken ct) =>
        OvertimeTerms.InForce(
            await db.Set<OvertimePolicy>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(p => p.FacilityId == facilityId && p.EffectiveFrom <= date).ToListAsync(ct),
            date);

    /// <summary>The signed-in facility's versions of the overtime terms, the terms in force today and the defaults.</summary>
    public async Task<OvertimePoliciesDto> PoliciesAsync(CancellationToken ct)
    {
        var versions = await db.Set<OvertimePolicy>().AsNoTracking().OrderBy(p => p.EffectiveFrom).ToListAsync(ct);
        var today = time.LocalToday();
        return new OvertimePoliciesDto(TermsDto(OvertimeTerms.Default), TermsDto(OvertimeTerms.InForce(versions, today)), today,
            [.. versions.Select(p => new OvertimePolicyDto(p.Id, p.EffectiveFrom, p.StandardMonthlyHours, p.RateMultiplier, p.BlockMinutes, p.ApplyWithinDays, p.Notes, p.CreatedAt, p.Version))]);
    }

    /// <summary>
    /// Adds a version of the terms. Refused when a payroll of its month or a later one is approved (the terms would no longer match
    /// what was paid), and when the facility already has a version from that date. The payrolls processed from its month are
    /// worked out again with it.
    /// </summary>
    public async Task<Result<OvertimePolicyDto>> AddPolicyAsync(AddOvertimePolicyRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Forbidden("auth.facility_required", "Choose the facility first.");
        }

        var terms = new OvertimeTerms(request.StandardMonthlyHours, request.RateMultiplier, request.BlockMinutes, request.ApplyWithinDays);
        if (terms.Problem() is { } problem)
        {
            return Error.Rule("overtime.policy_invalid", problem);
        }

        var from = request.EffectiveFrom;
        if (from.Day != 1)
        {
            return Error.Field("effectiveFrom", "Use the first day of the month the terms take effect.");
        }

        // The month's payroll is locked before its status is read, so one approved meanwhile is seen, not missed.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await PayrollRunLocks.LockMonthsAsync(db, facilityId, from, from, ct);
        var key = (from.Year * 100) + from.Month;
        var closed = await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .AnyAsync(r => r.FacilityId == facilityId && (r.Year * 100) + r.Month >= key && r.Status != PayrollRunStatus.Draft && r.Status != PayrollRunStatus.Processed, ct);
        if (closed)
        {
            return Error.Rule(PolicyClosedMonthCode,
                $"Payroll for {from:MMMM yyyy} or a later month is already approved, so new overtime terms cannot start then: they would not match what was paid.");
        }

        if (await db.Set<OvertimePolicy>().AnyAsync(p => p.FacilityId == facilityId && p.EffectiveFrom == from, ct))
        {
            return Error.Conflict("overtime.policy_exists", "There are already overtime terms from that date. Add a version from a later date instead.");
        }

        var policy = new OvertimePolicy
        {
            FacilityId = facilityId,
            EffectiveFrom = from,
            StandardMonthlyHours = terms.StandardMonthlyHours,
            RateMultiplier = terms.RateMultiplier,
            BlockMinutes = terms.BlockMinutes,
            ApplyWithinDays = terms.ApplyWithinDays,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
        };
        db.Add(policy);

        // Payrolls processed from this month were worked out on the terms before it: they go back to draft, to be processed again.
        var sentBack = await PayrollReprocessing.SendBackFacilityRunsFromAsync(db, facilityId, from, ct);
        audit.Add(new AuditEntry(AuditCategories.Admin, "payroll.overtime_policy_added",
            $"Overtime terms from {from:MMM yyyy}: {terms.RateMultiplier.ToString("0.##", CultureInfo.InvariantCulture)} times the hourly wage over {terms.StandardMonthlyHours.ToString("0.##", CultureInfo.InvariantCulture)} hours, in blocks of {terms.BlockMinutes} minutes")
        {
            EntityType = nameof(OvertimePolicy),
            EntityId = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Details = new { terms, request.Notes, payrollsToProcessAgain = sentBack },
            Severity = AuditSeverity.Warning,
        });
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return new OvertimePolicyDto(policy.Id, policy.EffectiveFrom, policy.StandardMonthlyHours, policy.RateMultiplier, policy.BlockMinutes, policy.ApplyWithinDays, policy.Notes, policy.CreatedAt, policy.Version);
    }

    private static OvertimeTermsDto TermsDto(OvertimeTerms t) => new(t.StandardMonthlyHours, t.RateMultiplier, t.BlockMinutes, t.ApplyWithinDays, t.StandardDayMinutes);

    // ---- Helpers ---------------------------------------------------------------------------------------------------------

    /// <summary>The employee's own login, if they have one (the employee does not decide their own overtime).</summary>
    private Task<Guid?> EmployeeUserIdAsync(Guid employeeId, CancellationToken ct) =>
        db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(e => e.Id == employeeId).Select(e => e.UserId).FirstOrDefaultAsync(ct);

    /// <summary>The signed-in user's name, kept on the request so it reads the same after the account changes.</summary>
    private string RequesterName() => currentUser.DisplayName ?? currentUser.UserName ?? "Unknown";

    private static string Hours(int minutes) => (minutes / 60m).ToString("0.##", CultureInfo.InvariantCulture);
}
