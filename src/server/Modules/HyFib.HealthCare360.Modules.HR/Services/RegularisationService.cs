using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Attendance;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Attendance regularisation with approval (HR-04): employees (or HR on their behalf) request a correction, the
/// reporting manager or HR decides, and approved corrections are fed into the attendance calculation for the day. Nobody
/// decides a correction of their own attendance (<see cref="OwnCode"/>), and a day of a month whose payroll is approved is not
/// corrected (<see cref="PayrollClosedCode"/>): its pay is settled.
/// </summary>
public sealed class RegularisationService(
    HospitalDbContext db,
    ICurrentUser currentUser,
    HrApprovers approvers,
    AttendanceService attendance,
    TimeProvider time)
{
    /// <summary>Requests older than this are refused so payroll months can close.</summary>
    public const int MaxAgeDays = 45;

    /// <summary>Refused: a decision on a correction of one's own attendance.</summary>
    public const string OwnCode = "hr.attendance_own";

    /// <summary>Refused: a correction of a day of a month whose payroll is approved, paid or locked.</summary>
    public const string PayrollClosedCode = "attendance.payroll_closed";

    /// <param name="onBehalf">HR (or the reporting manager) asks for the employee, not the employee for themself.</param>
    public async Task<Result<Guid>> RequestAsync(Guid employeeId, RequestRegularisationRequest request, bool onBehalf, CancellationToken ct)
    {
        var employee = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (employee is null)
        {
            return Error.NotFound(nameof(Employee), employeeId);
        }

        // On someone's behalf only as one who decides their corrections: HR of their facility, or their reporting manager.
        if (onBehalf && (await approvers.EnsureCanDecideAsync(employee.Id, employee.FacilityId, HRPermissions.AttendanceManage, ct)).IsFailure)
        {
            return Error.Forbidden("hr.not_approver", "Only HR of the employee's facility, or their reporting manager, asks for a correction on their behalf.");
        }

        if (!employee.IsEmployedOn(request.Date))
        {
            return Error.Rule("regularisation.not_employed", "The employee was not on the rolls on that date.");
        }

        var locked = await db.Set<AttendanceDay>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .AnyAsync(a => a.EmployeeId == employeeId && a.Date == request.Date && a.IsLocked, ct);
        if (locked)
        {
            return Error.Rule("attendance.locked", "Payroll for that month is locked; attendance can no longer be corrected.");
        }

        // The month's payroll is locked before its status is read, so one approved meanwhile is seen, not missed.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await PayrollRunLocks.LockMonthsAsync(db, employee.FacilityId, request.Date, request.Date, ct);
        if (await PayrollClosedAsync(employee.FacilityId, request.Date, ct) is { } closed)
        {
            return closed;
        }

        var pending = await db.Set<AttendanceRegularisation>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .AnyAsync(r => r.EmployeeId == employeeId && r.Date == request.Date && r.Status == ApprovalStatus.Pending, ct);
        if (pending)
        {
            return Error.Conflict("regularisation.pending", "A request for this date is already waiting for approval.");
        }

        var regularisation = new AttendanceRegularisation
        {
            FacilityId = employee.FacilityId,
            EmployeeId = employeeId,
            Date = request.Date,
            Kind = request.Kind,
            RequestedIn = request.RequestedIn,
            RequestedOut = request.RequestedOut,
            Reason = request.Reason.Trim(),
            Status = ApprovalStatus.Pending,
            RequestedByUserId = currentUser.UserId,
        };
        db.Add(regularisation);
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        await approvers.NotifyRequestAsync(employeeId, employee.FacilityId, HRPermissions.AttendanceManage,
            "Attendance correction to review",
            $"{employee.FullName} asked to regularise {request.Date:dd MMM yyyy} ({request.Kind}).",
            "/hr/attendance/regularisations", ct);
        return regularisation.Id;
    }

    public async Task<Result> DecideAsync(Guid id, bool approve, string? note, CancellationToken ct)
    {
        var regularisation = await db.Set<AttendanceRegularisation>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .FirstOrDefaultAsync(r => r.Id == id, ct);
        if (regularisation is null)
        {
            return Error.NotFound("Regularisation", id);
        }

        var approver = await approvers.EnsureCanDecideAsync(regularisation.EmployeeId, regularisation.FacilityId, HRPermissions.AttendanceManage, ct);
        if (approver.IsFailure)
        {
            return approver.Error!;
        }

        // Asked for by a colleague on one's behalf, it is still one's own attendance, and own pay: someone else decides it.
        if (currentUser.UserId is { } userId && await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .AnyAsync(e => e.Id == regularisation.EmployeeId && e.UserId == userId, ct))
        {
            return Error.Forbidden(OwnCode, "This is your own attendance, so your manager or someone else in HR decides the correction.");
        }

        // The decision and the attendance (and payroll) it changes are saved together, or neither is; the month's payroll is locked
        // before its status is read, so one approved meanwhile is seen, not missed.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        if (approve)
        {
            await PayrollRunLocks.LockMonthsAsync(db, regularisation.FacilityId, regularisation.Date, regularisation.Date, ct);
            if (await PayrollClosedAsync(regularisation.FacilityId, regularisation.Date, ct) is { } closed)
            {
                return closed;
            }
        }

        var now = time.GetUtcNow();
        var result = approve ? regularisation.Approve(approver.Value, now, note) : regularisation.Reject(approver.Value, now, note);
        if (result.IsFailure)
        {
            return result;
        }

        await db.SaveChangesAsync(ct);
        if (approve)
        {
            await attendance.ComputeAsync(regularisation.FacilityId, regularisation.Date, regularisation.Date, [regularisation.EmployeeId], ct);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        await approvers.NotifyEmployeeAsync(regularisation.EmployeeId,
            approve ? "Attendance correction approved" : "Attendance correction rejected",
            $"Your request for {regularisation.Date:dd MMM yyyy} was {(approve ? "approved" : "rejected")}." + (string.IsNullOrWhiteSpace(note) ? string.Empty : $" Note: {note.Trim()}"),
            "/hr/me/attendance", ct);
        return Result.Success();
    }

    /// <summary>
    /// The refusal when <paramref name="date"/>'s month has an approved, paid or locked payroll at <paramref name="facilityId"/>:
    /// the correction would change the day's attendance and not the pay already settled. Null when it has none.
    /// </summary>
    private async Task<Error?> PayrollClosedAsync(Guid facilityId, DateOnly date, CancellationToken ct)
    {
        var closed = await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .AnyAsync(r => r.FacilityId == facilityId && r.Year == date.Year && r.Month == date.Month
                           && r.Status != PayrollRunStatus.Draft && r.Status != PayrollRunStatus.Processed, ct);
        return closed
            ? Error.Rule(PayrollClosedCode,
                $"Payroll for {date:MMMM yyyy} is already approved, so the attendance of {date:dd MMM yyyy} is no longer corrected: it would not change that month's pay. Ask HR to settle the day (arrears in this month's payroll).")
            : null;
    }

    /// <summary>Withdraws the employee's own pending request.</summary>
    public async Task<Result> CancelOwnAsync(Guid id, Guid employeeId, CancellationToken ct)
    {
        var regularisation = await db.Set<AttendanceRegularisation>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .FirstOrDefaultAsync(r => r.Id == id && r.EmployeeId == employeeId, ct);
        if (regularisation is null)
        {
            return Error.NotFound("Regularisation", id);
        }

        var result = regularisation.Cancel();
        if (result.IsSuccess)
        {
            await db.SaveChangesAsync(ct);
        }

        return result;
    }
}
