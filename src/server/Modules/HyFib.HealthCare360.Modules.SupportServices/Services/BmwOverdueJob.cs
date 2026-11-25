using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Modules.SupportServices.Services;

/// <summary>
/// Every quarter of an hour, tells each facility's BMW nodal officer (<c>bmw.manage</c>) of the bags of bio-medical waste kept
/// beyond 48 hours (<see cref="WasteService.NotifyOverdueAsync"/>), once each: untreated waste is not kept longer (Rule 8 of the BMW
/// Management Rules). Runs only on nodes that run jobs (<see cref="PlatformOptions.RunsJobs"/>).
/// </summary>
internal sealed class BmwOverdueJob(
    IServiceScopeFactory scopeFactory, IOptions<PlatformOptions> options, TimeProvider time, JobHeartbeats heartbeats, ILogger<BmwOverdueJob> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunsJobs)
        {
            return;
        }

        heartbeats.Expect(nameof(BmwOverdueJob), Interval);
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
                heartbeats.Beat(nameof(BmwOverdueJob));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The check for bio-medical waste kept beyond 48 hours failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One pass: tells the nodal officers of the bags newly beyond 48 hours; returns how many bags it told them of.</summary>
    internal async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var told = await scope.ServiceProvider.GetRequiredService<WasteService>().NotifyOverdueAsync(ct);
        if (told > 0)
        {
            logger.LogInformation("Told the BMW nodal officers of {Count} bags kept beyond 48 hours", told);
        }

        return told;
    }
}
