using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>What exporting a payroll's bank file leaves on the payroll, whichever format it was exported in.</summary>
internal static class PayrollBankFiles
{
    /// <summary>
    /// Records that the payroll's bank file left HC360 (<see cref="PayrollRun.BankFileExportedAt"/>), the first time since it
    /// was approved: from then on it is reopened only once the bank has confirmed the file will not be processed.
    /// </summary>
    public static Task RecordExportAsync(HospitalDbContext db, Guid runId, DateTimeOffset now, CancellationToken ct) =>
        db.Set<PayrollRun>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(r => r.Id == runId && r.BankFileExportedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.BankFileExportedAt, now), ct);
}
