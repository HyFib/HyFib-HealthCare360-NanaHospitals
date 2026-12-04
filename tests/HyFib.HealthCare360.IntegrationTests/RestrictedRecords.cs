using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A patient's record made restricted (VIP) or put in a sensitive category after a test has written their care, as the
/// front office or the MRD would (the care is written first: a doctor or nurse may not write into a record closed to them).
/// The change is made in the database itself, as other tests of the restricted-record rule make it.
/// </summary>
internal static class RestrictedRecords
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task MakeVipAsync(HospitalServer server, Guid patientId, bool vip = true)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>().IgnoreQueryFilters()
            .Where(p => p.Id == patientId).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsVip, vip), Ct);
    }

    public static async Task PutInCategoryAsync(HospitalServer server, Guid patientId, SensitiveCategory category)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>().IgnoreQueryFilters()
            .Where(p => p.Id == patientId).ExecuteUpdateAsync(s => s.SetProperty(p => p.SensitiveCategories, category), Ct);
    }

    /// <summary>The patient's full name, as the record has it.</summary>
    public static async Task<string> FullNameAsync(HospitalServer server, Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.Id == patientId).Select(p => p.FullName).SingleAsync(Ct);
    }

    /// <summary>The audit events of an action a user wrote since <paramref name="since"/>, newest first.</summary>
    public static async Task<List<AuditEvent>> AuditAsync(HospitalServer server, string action, DateTimeOffset since)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.Action == action && e.OccurredAt >= since)
            .OrderByDescending(e => e.Id)
            .ToListAsync(Ct);
    }
}
