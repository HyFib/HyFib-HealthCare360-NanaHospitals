using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Computes the previous two days' attendance for every facility once a night (after 01:30 IST, so late night-shift
/// out-punches and terminals that reconnect after a WiFi drop are included), and catches up on the days of nights it did not
/// run (<see cref="WindowStart"/>). Runs only on job-running nodes and under a cluster-wide lock; recomputation is idempotent,
/// so a repeated run is harmless. Punches a terminal sends days late recompute their own days as they arrive
/// (<see cref="BiometricIngestionService"/>).
/// </summary>
internal sealed class AttendanceComputationJob(
    IServiceScopeFactory scopeFactory,
    TimeProvider time,
    IOptions<PlatformOptions> options,
    JobHeartbeats heartbeats,
    ILogger<AttendanceComputationJob> logger) : BackgroundService
{
    private static readonly TimeOnly RunAfter = new(1, 30);
    private DateOnly? _lastRun;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunsJobs)
        {
            return;
        }

        heartbeats.Expect(nameof(AttendanceComputationJob), TimeSpan.FromMinutes(15));
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15), time);
        do
        {
            var now = time.LocalNow();
            var today = DateOnly.FromDateTime(now);
            if (_lastRun == today || TimeOnly.FromDateTime(now) < RunAfter)
            {
                heartbeats.Beat(nameof(AttendanceComputationJob));
                continue;
            }

            try
            {
                await RunAsync(today, stoppingToken);
                _lastRun = today;
                heartbeats.Beat(nameof(AttendanceComputationJob));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Nightly attendance computation failed; it will be retried");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunAsync(DateOnly today, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var attendance = scope.ServiceProvider.GetRequiredService<AttendanceService>();

        await using var transaction = await JobLock.TryAcquireAsync(db, JobLock.AttendanceComputation, ct);
        if (transaction is null)
        {
            logger.LogDebug("Attendance computation is running on another node");
            return;
        }

        var facilities = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(e => e.Status != EmployeeStatus.Separated)
            .Select(e => e.FacilityId)
            .Distinct()
            .ToListAsync(ct);

        var total = 0;
        foreach (var facilityId in facilities)
        {
            // The first day someone has no attendance on, not the last day anyone has: a day computed by hand (one employee, a late
            // punch) after nights the run missed does not hide the days before it.
            var uncomputed = await attendance.FirstUncomputedAsync(facilityId, today.AddDays(-AttendanceService.MaxRangeDays), today.AddDays(-3), ct);
            total += await attendance.ComputeAsync(facilityId, WindowStart(today, uncomputed), today.AddDays(-1), null, ct);
        }

        await transaction.CommitAsync(ct);
        logger.LogInformation("Computed {Count} employee-days of attendance for {Facilities} facilities", total, facilities.Count);
    }

    /// <summary>
    /// The first day a night's run computes: the day before yesterday, or, after nights it did not run (the server was off, the
    /// run failed), the first day someone has no attendance on (<see cref="AttendanceService.FirstUncomputedAsync"/>), so those
    /// days are not left uncomputed (payroll would count each as a day's loss of pay); never more than the
    /// <see cref="AttendanceService.MaxRangeDays"/> days one computation covers.
    /// </summary>
    internal static DateOnly WindowStart(DateOnly today, DateOnly? firstUncomputed)
    {
        var from = today.AddDays(-2);
        if (firstUncomputed is { } first && first < from)
        {
            from = first;
        }

        var earliest = today.AddDays(-AttendanceService.MaxRangeDays);
        return from < earliest ? earliest : from;
    }
}
