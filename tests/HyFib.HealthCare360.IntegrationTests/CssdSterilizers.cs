using HyFib.HealthCare360.Modules.SupportServices.Domain.Cssd;
using HyFib.HealthCare360.Modules.SupportServices.Features.Cssd;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A sterilizer made fit for loads through the API, as CSSD does on its first use, after the upgrade or after a failed
/// biological indicator (BI): an empty BI test cycle run in it, completed within the validated parameters, and its BI read
/// as passed. A sterilizer with no passed empty BI test cycle on record takes nothing else (AAMI ST79 qualification).
/// </summary>
internal static class CssdSterilizers
{
    private const string Loads = "/api/v1/cssd/loads";

    /// <summary>Puts <paramref name="sterilizer"/> in use: a passing empty BI test cycle, unless its status shows it in use already.</summary>
    public static async Task EnsureInUseAsync(ApiClient cssd, string sterilizer)
    {
        var key = SterilizerKeys.Of(sterilizer);
        var status = (await cssd.GetAsync<List<SterilizerStatusDto>>("/api/v1/cssd/sterilizers")).SingleOrDefault(s => s.Key == key);
        if (status is null || status.OutOfUse is not null)
        {
            await PassingTestCycleAsync(cssd, sterilizer, startedAt: null, server: null);
        }
    }

    /// <summary>
    /// Runs a passing empty BI test cycle in <paramref name="sterilizer"/>, its start dated back to <paramref name="startedAt"/>
    /// for a test that sets the days.
    /// </summary>
    public static Task<LoadDto> QualifyAsync(HospitalServer server, ApiClient cssd, string sterilizer, DateTimeOffset startedAt) =>
        PassingTestCycleAsync(cssd, sterilizer, startedAt, server);

    /// <summary>An empty BI test cycle of <paramref name="sterilizer"/> as CSSD loads it.</summary>
    public static CreateLoadRequest TestCycle(string sterilizer) =>
        new(sterilizer, SterilizationMethod.Steam, "134 °C BI test", false, null, null, [], CarriesBiologicalIndicator: true);

    private static async Task<LoadDto> PassingTestCycleAsync(ApiClient cssd, string sterilizer, DateTimeOffset? startedAt, HospitalServer? server)
    {
        var test = await cssd.PostAsync<LoadDto>(Loads, TestCycle(sterilizer));
        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/start");
        if (startedAt is { } at && server is not null)
        {
            await using var scope = server.Services.CreateAsyncScope();
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<SterilizationLoad>().IgnoreQueryFilters()
                .Where(l => l.Id == test.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.StartedAt, at).SetProperty(l => l.LoadedAt, at.AddMinutes(-15)),
                    TestContext.Current.CancellationToken)).ShouldBe(1);
        }

        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
        return await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Pass, "BI-QUAL"));
    }
}
