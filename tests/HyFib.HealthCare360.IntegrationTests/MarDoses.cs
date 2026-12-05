using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A dose on the round brought to its round now, for a test that gives it now. The chart puts an order's doses up to a day
/// ahead, and a dose on the round is charted as given no sooner than the ward's grace period before it is due (30 minutes,
/// <see cref="MarRules.DefaultGrace"/>): without this, whether the next dose may be given would depend on the time of day the
/// test runs.
/// </summary>
internal static class MarDoses
{
    /// <summary>The dose, still due, is due a minute ago; its new version (the row's xmin moves with any change).</summary>
    public static async Task<uint> DueNowAsync(HospitalServer server, Guid entryId)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        var moved = await db.Set<MedicationAdministration>().IgnoreQueryFilters()
            .Where(d => d.Id == entryId && d.Status == MarStatus.Due)
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.ScheduledAt, now.AddMinutes(-1)), ct);
        moved.ShouldBe(1, "the dose is on the chart and still due");
        return await db.Set<MedicationAdministration>().IgnoreQueryFilters().Where(d => d.Id == entryId).Select(d => d.Version).SingleAsync(ct);
    }
}
