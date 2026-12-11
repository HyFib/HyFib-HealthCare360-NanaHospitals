namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>
/// That an approved overtime request was paid, by which payroll, or by the employee's full and final settlement, and how much: the
/// ledger that pays each request exactly once. Written when the payroll is approved, one row for each request it pays (paid minutes
/// above zero), or when the full and final settlement is settled, one row for each request it pays. A request with a row of
/// another payroll, or of the settlement, is not selected again, so an approval that arrives after its month's payroll was
/// approved is paid by the next payroll, or by the settlement of an employee no later payroll pays, and by nothing else. One row
/// per request (a unique index on <see cref="OvertimeRequestId"/>), so two payers settling it at the same moment cannot both pay
/// it: the second is refused. A payroll's are removed when it is reopened, which frees the request for the payroll that pays it
/// again; a settlement's stay, as a settlement is not reopened.
/// </summary>
public sealed class OvertimeSettlement : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid OvertimeRequestId { get; set; }

    /// <summary>The payroll that paid it; none when the employee's full and final settlement paid it.</summary>
    public Guid? PayrollRunId { get; set; }

    /// <summary>The payslip of <see cref="PayrollRunId"/> that paid it; none when the full and final settlement paid it.</summary>
    public Guid? PayslipId { get; set; }

    public Guid EmployeeId { get; set; }

    /// <summary>
    /// The payroll month that paid it: the month of <see cref="PayrollRunId"/>, not always the month the overtime was worked in; for
    /// the full and final settlement, the month of the last working day it is settled to.
    /// </summary>
    public int Year { get; set; }

    /// <inheritdoc cref="Year"/>
    public int Month { get; set; }

    /// <summary>The minutes paid: the request's share of what its day proves, in whole blocks (<see cref="OvertimePay"/>).</summary>
    public int PaidMinutes { get; set; }

    public decimal Amount { get; set; }

    /// <summary>When the payroll that paid it was approved, or the full and final settlement settled.</summary>
    public DateTimeOffset SettledAt { get; set; }
}

/// <summary>Which approved overtime requests a payroll, or an employee's full and final settlement, pays.</summary>
public static class OvertimeSelection
{
    /// <summary>
    /// The approved requests of <paramref name="employees"/> that the payroll <paramref name="payrollRunId"/> pays: worked on or
    /// before the month's end, on or after the employee joined and no later than the day after they left (the morning after their
    /// last night, which <see cref="ReadUpTo"/> then settles on its attendance day, as the settlement does), and not settled by another payroll nor by the employee's full
    /// and final settlement. A request approved after its month's payroll was approved is therefore paid by the next payroll, with
    /// nothing else to remember it. This payroll's own settlements do not count, so the payroll worked out again when it is
    /// approved still pays what it settles.
    /// <para>
    /// One query, the same in memory as in the database: a removed (reopened) settlement is left out here as well as by the
    /// soft-delete filter, so a reopened payroll's requests are free again.
    /// </para>
    /// </summary>
    public static IQueryable<OvertimeRequest> ForPayroll(
        IQueryable<OvertimeRequest> requests,
        IQueryable<OvertimeSettlement> settlements,
        IQueryable<Employee> employees,
        Guid payrollRunId,
        DateOnly periodEnd) =>
        requests.Where(r => r.Status == OvertimeStatus.Approved
                            && r.WorkDate <= periodEnd
                            && employees.Any(e => e.Id == r.EmployeeId && r.WorkDate >= e.JoiningDate
                                                  && (e.LeavingDate == null || r.WorkDate <= e.LeavingDate.Value.AddDays(1)))
                            && !settlements.Any(s => s.OvertimeRequestId == r.Id && (s.PayrollRunId == null || s.PayrollRunId != payrollRunId) && !s.IsDeleted));

    /// <summary>
    /// The requests a payroll pays of an employee who left on <paramref name="leavingDate"/>: those read on an attendance day
    /// (<see cref="ApprovedOvertime.Day"/>) up to it, as the full and final settlement reads them. Overtime read on a later day is not
    /// paid by the payroll, as the settlement does not pay it; the morning after the last night is read on the night's day, so it is.
    /// </summary>
    public static IEnumerable<ApprovedOvertime> ReadUpTo(IEnumerable<ApprovedOvertime> requests, DateOnly? leavingDate) =>
        leavingDate is { } left ? requests.Where(r => r.Day <= left) : requests;

    /// <summary>
    /// The approved requests of <paramref name="employeeId"/> that their full and final settlement may pay: worked on or after the
    /// day they joined, and settled by nothing, no payroll and no settlement before. Whether a request is read on a day up to the
    /// last working day is decided on its attendance day (<see cref="OvertimeDays"/>), which can be the day before the one it was
    /// asked for, so the last working day does not bound the query.
    /// <para>One query, the same in memory as in the database, as <see cref="ForPayroll"/>.</para>
    /// </summary>
    public static IQueryable<OvertimeRequest> ForFullAndFinal(
        IQueryable<OvertimeRequest> requests,
        IQueryable<OvertimeSettlement> settlements,
        Guid employeeId,
        DateOnly joiningDate) =>
        requests.Where(r => r.EmployeeId == employeeId
                            && r.Status == OvertimeStatus.Approved
                            && r.WorkDate >= joiningDate
                            && !settlements.Any(s => s.OvertimeRequestId == r.Id && !s.IsDeleted));
}
