using HyFib.HealthCare360.Modules.Privacy;
using HyFib.HealthCare360.Modules.Privacy.Domain;
using HyFib.HealthCare360.Modules.Privacy.Services;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A DPIA's number and the DPIA commit together (review T4): a DPIA whose save fails takes no number, so the register of
/// DPIAs has no gap. Before, the number was taken in a commit of its own, and kept whatever happened to the save. In the
/// sequential collection, so that no other test numbers a DPIA meanwhile.
/// </summary>
[Collection(FeatureSwitchCollection.Name)]
public sealed class DpiaNumberingTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_dpia_whose_save_fails_takes_no_number()
    {
        var before = await LastNumberAsync();

        await using (var scope = server.Services.CreateAsyncScope())
        {
            // Something the database refuses is saved with the DPIA (an auditor's name longer than its column), so the save fails.
            scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Add(new DataAudit
            {
                PeriodFrom = server.Today.AddYears(-1),
                PeriodTo = server.Today.AddDays(-1),
                Auditor = new string('A', 300),
                Scope = "All processing",
                NextDue = server.Today.AddMonths(6),
            });
            await Should.ThrowAsync<DbUpdateException>(() => scope.ServiceProvider.GetRequiredService<SdfService>().CreateAsync(Dpia(), Ct));
        }

        (await LastNumberAsync()).ShouldBe(before, "the number went back with the DPIA that was not saved");
    }

    /// <summary>The last DPIA number the register issued (0 before the first).</summary>
    private async Task<long> LastNumberAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<NumberSeries>().AsNoTracking()
            .Where(s => s.Key == PrivacyNumberSeries.Dpia.Key && s.FacilityId == null)
            .Select(s => (long?)s.CurrentValue).FirstOrDefaultAsync(Ct) ?? 0;
    }

    private SaveDpiaRequest Dpia() => new(
        "Lab reports by WhatsApp", "Patients receive their lab reports as PDF documents on WhatsApp.", ["Name", "Mobile number", "Lab results"],
        "Patients", "To give patients their reports quickly.",
        [new DpiaRisk("A report sent to a wrong number", RiskLevel.Medium, RiskLevel.High)],
        [new DpiaMitigation("Numbers are confirmed with a code before use", "IT")],
        server.Today.AddMonths(6));
}
