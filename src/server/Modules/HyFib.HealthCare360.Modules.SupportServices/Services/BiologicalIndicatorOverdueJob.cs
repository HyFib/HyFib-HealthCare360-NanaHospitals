using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Modules.SupportServices.Services;

/// <summary>
/// Every quarter of an hour, tells each facility's CSSD staff who record biological indicators (<c>cssd.release</c>) of every BI
/// still unread past the facility's longest incubation (<see cref="SterilizationService.NotifyOverdueBiologicalIndicatorsAsync"/>),
/// once each: such a BI no longer counts as its sterilizer's BI test, so it is never left unread silently. Runs only on nodes
/// that run jobs (<see cref="PlatformOptions.RunsJobs"/>).
/// </summary>
internal sealed class BiologicalIndicatorOverdueJob(
    IServiceScopeFactory scopeFactory, IOptions<PlatformOptions> options, TimeProvider time, JobHeartbeats heartbeats, ILogger<BiologicalIndicatorOverdueJob> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunsJobs)
        {
            return;
        }

        heartbeats.Expect(nameof(BiologicalIndicatorOverdueJob), Interval);
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var told = await scope.ServiceProvider.GetRequiredService<SterilizationService>().NotifyOverdueBiologicalIndicatorsAsync(stoppingToken);
                if (told > 0)
                {
                    logger.LogInformation("Told CSSD of {Count} biological indicators unread past the longest incubation", told);
                }

                heartbeats.Beat(nameof(BiologicalIndicatorOverdueJob));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The check for biological indicators unread past the longest incubation failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
