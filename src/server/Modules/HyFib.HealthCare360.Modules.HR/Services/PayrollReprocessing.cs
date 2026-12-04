using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Sends processed payrolls back to draft when something their payslips were worked out with changes for some employees: the
/// minimum wage they are compared with (their designation, its staff category, their employment type, the state of their salary
/// structure), their pay (a salary structure, their attendance exemption), the ESI ceiling (their disability), or their loss of
/// pay (attendance recomputed, leave decided). Every facility's month with a payslip of theirs; an approved month keeps what it
/// was worked out with. A change to a month's inputs sends it back too (<see cref="PayrollRunLocks.OpenForInputsAsync"/>).
/// </summary>
internal static class PayrollReprocessing
{
    /// <summary>Marks the facility's processed runs of <paramref name="months"/> to be processed again; how many.</summary>
    public static async Task<int> SendBackFacilityMonthsAsync(HospitalDbContext db, Guid facilityId, IReadOnlyCollection<(int Year, int Month)> months, CancellationToken ct)
    {
        var keys = months.Select(m => (m.Year * 100) + m.Month).Distinct().ToList();
        var runs = await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(r => r.FacilityId == facilityId && r.Status == PayrollRunStatus.Processed && keys.Contains((r.Year * 100) + r.Month)).ToListAsync(ct);
        return runs.Count(r => r.NeedsReprocessing());
    }

    /// <summary>Marks the processed runs with a payslip of any of <paramref name="employeeIds"/> to be processed again; how many.</summary>
    public static async Task<int> SendBackRunsOfAsync(HospitalDbContext db, IReadOnlyCollection<Guid> employeeIds, CancellationToken ct)
    {
        var runIds = db.Set<Payslip>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(p => employeeIds.Contains(p.EmployeeId)).Select(p => p.PayrollRunId);
        var runs = await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(r => r.Status == PayrollRunStatus.Processed && runIds.Contains(r.Id)).ToListAsync(ct);
        return runs.Count(r => r.NeedsReprocessing());
    }

    /// <summary>
    /// Marks the facility's processed runs for <paramref name="from"/>'s month and after to be processed again; how many. A
    /// salary structure from that month changes the pay, the state its minimum wage is looked up in, or brings a new employee in.
    /// </summary>
    public static async Task<int> SendBackFacilityRunsFromAsync(HospitalDbContext db, Guid facilityId, DateOnly from, CancellationToken ct)
    {
        var key = (from.Year * 100) + from.Month;
        var runs = await db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(r => r.FacilityId == facilityId && r.Status == PayrollRunStatus.Processed && (r.Year * 100) + r.Month >= key).ToListAsync(ct);
        return runs.Count(r => r.NeedsReprocessing());
    }
}
