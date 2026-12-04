using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Modules.Interop.Services;

/// <summary>
/// Hourly, erases the records received from other providers through ABDM whose consent has passed its erase date
/// (<see cref="AbdmHealthInformationService.EraseExpiredAsync"/>); they are no longer shown from that moment, and gone
/// within the hour. It also closes the transfers still waiting a day after they were asked for, dropping their keys and
/// telling the consent manager (<see cref="AbdmHealthInformationService.CloseStalledAsync"/>). Runs once at start-up to
/// catch up after downtime. Skipped on API-only nodes.
/// </summary>
internal sealed class AbdmReceivedRecordEraser(
    IServiceScopeFactory scopeFactory,
    TimeProvider time,
    IOptions<PlatformOptions> options,
    JobHeartbeats heartbeats,
    ILogger<AbdmReceivedRecordEraser> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunsJobs)
        {
            return;
        }

        heartbeats.Expect(nameof(AbdmReceivedRecordEraser), Interval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var transfers = scope.ServiceProvider.GetRequiredService<AbdmHealthInformationService>();
                var erased = await transfers.EraseExpiredAsync(stoppingToken);
                if (erased > 0)
                {
                    logger.LogInformation("Erased {Count} record(s) received through ABDM past their consent's erase date", erased);
                }

                var closed = await transfers.CloseStalledAsync(stoppingToken);
                if (closed > 0)
                {
                    logger.LogInformation("Closed {Count} ABDM transfer(s) still waiting a day after they were asked for", closed);
                }

                heartbeats.Beat(nameof(AbdmReceivedRecordEraser));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Erasing records received through ABDM failed; it runs again within the hour");
            }

            try
            {
                await Task.Delay(Interval, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
