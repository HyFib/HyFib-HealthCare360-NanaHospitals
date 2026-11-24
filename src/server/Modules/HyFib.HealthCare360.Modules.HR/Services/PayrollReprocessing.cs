using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Sends processed payrolls back to draft when something their payslips were worked out with changes for some employees: the
/// minimum wage they are compared with (their designation, its staff category, their employment type) or the ESI ceiling (their
/// disability). Every facility's month with a payslip of theirs; an approved month keeps what it was worked out with.
/// </summary>
internal static class PayrollReprocessing
{
    /// <summary>Marks the processed runs with a payslip of any of <paramref name="employeeIds"/> to be processed again; how many.</summary>
    public static async Task<int> SendBackRunsOfAsync(HospitalDbContext db, IReadOnlyCollection<Guid> employeeIds, CancellationToken ct)
    {
        var runIds = db.Set<Payslip>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(p => employeeIds.Contains(p.EmployeeId)).Select(p => p.PayrollRunId);
        var runs = await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(r => r.Status == PayrollRunStatus.Processed && runIds.Contains(r.Id)).ToListAsync(ct);
        return runs.Count(r => r.NeedsReprocessing());
    }
}
