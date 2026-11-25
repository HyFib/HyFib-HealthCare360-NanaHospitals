using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Every minute: reads each active terminal set to be read by HC360 whose interval has passed, and tells HR once
/// about terminals that have gone quiet (INT-BIO). Runs only on job-running nodes; terminals are read a few at a time,
/// each under its own cluster-wide lock and in its own scope, so an unreachable terminal does not hold up the others.
/// </summary>
internal sealed class BiometricPullJob(
    IServiceScopeFactory scopeFactory,
    TimeProvider time,
    IOptions<PlatformOptions> options,
    JobHeartbeats heartbeats,
    ILogger<BiometricPullJob> logger) : BackgroundService
{
    /// <summary>How many terminals are read at the same time.</summary>
    internal const int ReadsAtOnce = 4;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunsJobs)
        {
            return;
        }

        heartbeats.Expect(nameof(BiometricPullJob), TimeSpan.FromMinutes(1));
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RunOnceAsync(stoppingToken);

                // A pass counts unless every terminal it had failed: one unreachable terminal does not make the job look
                // stalled, but a job that reads nothing at all does (JobHeartbeats).
                if (!LastPassFailedEveryTerminal)
                {
                    heartbeats.Beat(nameof(BiometricPullJob));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Reading attendance terminals failed; it is tried again in a minute");
            }
        }
    }

    /// <summary>Whether the last run had terminals to read and not one of them could be read (each failed, or was unreachable).</summary>
    internal bool LastPassFailedEveryTerminal { get; private set; }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        List<Guid> due;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var now = time.GetUtcNow();
            var terminals = await db.Set<BiometricDevice>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(d => d.IsActive && d.Connection == BiometricConnection.Pull)
                .Select(d => new { d.Id, d.LastPullAt, d.PullEveryMinutes })
                .ToListAsync(ct);
            due = terminals
                .Where(d => d.LastPullAt is null || now - d.LastPullAt.Value >= TimeSpan.FromMinutes(Math.Clamp(d.PullEveryMinutes, 1, BiometricDevice.MaxPullMinutes)))
                .OrderBy(d => d.LastPullAt)
                .Select(d => d.Id)
                .ToList();
        }

        // A few at a time: an unreachable terminal waits out its timeout without holding up the others.
        var failed = 0;
        await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = ReadsAtOnce, CancellationToken = ct }, async (id, token) =>
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<BiometricPullService>().PullAsync(id, token);
                if (result.Success && result.Punches is { Accepted: > 0 } punches)
                {
                    logger.LogInformation("Read {Accepted} new punches from attendance terminal {DeviceId}", punches.Accepted, id);
                }

                // A terminal that could not be read (unreachable, or its address refused) is a failed read too.
                if (!result.Success)
                {
                    Interlocked.Increment(ref failed);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Reading attendance terminal {DeviceId} failed; it is tried again at its next read", id);
                Interlocked.Increment(ref failed);
            }
        });

        LastPassFailedEveryTerminal = due.Count > 0 && failed == due.Count;

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var quiet = await scope.ServiceProvider.GetRequiredService<BiometricPullService>().ReportQuietTerminalsAsync(ct);
            if (quiet > 0)
            {
                logger.LogWarning("{Count} attendance terminal(s) have gone quiet; HR has been told", quiet);
            }
        }
    }
}
