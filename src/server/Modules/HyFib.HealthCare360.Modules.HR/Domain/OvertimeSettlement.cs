namespace HyFib.HealthCare360.Modules.HR.Domain;

/// <summary>
/// That an approved overtime request was paid, by which payroll and how much: the ledger that pays each request exactly once.
/// Written when the payroll is approved, one row for each request it pays (paid minutes above zero). A request with a row of
/// another payroll is not selected again, so an approval that arrives after its month's payroll was approved is paid by the next
/// payroll, and by no other. One row per request (a unique index on <see cref="OvertimeRequestId"/>), so two payrolls approved at
/// the same moment cannot both pay it: the second is refused. Removed when the payroll is reopened, which frees the request for
/// the payroll that pays it again.
/// </summary>
public sealed class OvertimeSettlement : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid OvertimeRequestId { get; set; }
    public Guid PayrollRunId { get; set; }
    public Guid PayslipId { get; set; }
    public Guid EmployeeId { get; set; }

    /// <summary>The payroll month that paid it: the month of <see cref="PayrollRunId"/>, not always the month the overtime was worked in.</summary>
    public int Year { get; set; }

    /// <inheritdoc cref="Year"/>
    public int Month { get; set; }

    /// <summary>The minutes paid: the request's share of what its day proves, in whole blocks (<see cref="OvertimePay"/>).</summary>
    public int PaidMinutes { get; set; }

    public decimal Amount { get; set; }

    /// <summary>When the payroll that paid it was approved.</summary>
    public DateTimeOffset SettledAt { get; set; }
}

/// <summary>Which approved overtime requests a payroll pays.</summary>
public static class OvertimeSelection
{
    /// <summary>
    /// The approved requests of <paramref name="employees"/> that the payroll <paramref name="payrollRunId"/> pays: worked on or
    /// before the month's end and on or after the employee joined, and not settled by another payroll. A request approved after
    /// its month's payroll was approved is therefore paid by the next payroll, with nothing else to remember it. This payroll's
    /// own settlements do not count, so the payroll worked out again when it is approved still pays what it settles.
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
                            && employees.Any(e => e.Id == r.EmployeeId && r.WorkDate >= e.JoiningDate)
                            && !settlements.Any(s => s.OvertimeRequestId == r.Id && s.PayrollRunId != payrollRunId && !s.IsDeleted));
}
