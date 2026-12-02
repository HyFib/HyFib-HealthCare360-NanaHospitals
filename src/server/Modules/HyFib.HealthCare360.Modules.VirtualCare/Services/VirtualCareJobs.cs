using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Hubs;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Modules.VirtualCare.Services;

/// <summary>
/// Every minute: escalates critical RPM alerts nobody acknowledged within the facility's escalation time (RPM-03,
/// <c>rpm.alertEscalationMinutes</c>, default 15; <see cref="RpmEscalationService"/>). Every 15 minutes: marks video
/// consultations nobody started as missed, and raises device-silence alerts for RPM devices that have sent nothing for
/// <c>rpm.deviceSilenceHours</c> (RPM-05, default 24 h). Runs only on nodes that run jobs; each device alerts once per
/// silence (the flag clears on the next reading), and each level of an escalation is claimed in the database, so a second
/// node or a restart never climbs it twice.
/// </summary>
internal sealed class VirtualCareJobs(
    IServiceScopeFactory scopeFactory,
    IOptions<PlatformOptions> options,
    TimeProvider time,
    JobHeartbeats heartbeats,
    ILogger<VirtualCareJobs> logger) : BackgroundService
{
    /// <summary>How often missed consultations and silent devices are looked for.</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    /// <summary>How often unacknowledged critical alerts are looked at: their escalation time is counted in minutes.</summary>
    internal static readonly TimeSpan EscalationInterval = TimeSpan.FromMinutes(1);

    /// <summary>The heartbeat of the 15-minute sweep (missed consultations, silent devices), apart from escalation's.</summary>
    internal const string SweepHeartbeat = nameof(VirtualCareJobs) + ".Sweep";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunsJobs)
        {
            return;
        }

        // Two schedules, each with its own heartbeat: escalation every minute, the sweep every 15 minutes. A sweep that fails
        // every time stalls in System health even while escalation goes on.
        heartbeats.Expect(nameof(VirtualCareJobs), EscalationInterval);
        heartbeats.Expect(SweepHeartbeat, Interval);
        using var timer = new PeriodicTimer(EscalationInterval, time);
        DateTimeOffset? swept = null;
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var escalated = await scope.ServiceProvider.GetRequiredService<VirtualCareMonitor>().EscalateUnacknowledgedAsync(stoppingToken);
                if (escalated > 0)
                {
                    logger.LogInformation("Virtual care monitor: {Escalated} unacknowledged critical alert(s) escalated", escalated);
                }

                heartbeats.Beat(nameof(VirtualCareJobs));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Escalating unacknowledged RPM alerts failed; it will run again in {Minutes} minute(s)", EscalationInterval.TotalMinutes);
            }

            var now = time.GetUtcNow();
            if (swept is { } last && now - last < Interval)
            {
                continue;
            }

            swept = now;
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var monitor = scope.ServiceProvider.GetRequiredService<VirtualCareMonitor>();
                var missed = await monitor.CloseMissedSessionsAsync(stoppingToken);
                var silent = await monitor.RaiseSilenceAlertsAsync(stoppingToken);
                if (missed + silent > 0)
                {
                    logger.LogInformation("Virtual care monitor: {Missed} missed consultation(s), {Silent} silent device(s)", missed, silent);
                }

                heartbeats.Beat(SweepHeartbeat);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Virtual care monitoring cycle failed; it will run again in {Minutes} minutes", Interval.TotalMinutes);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

/// <summary>One monitoring pass (scoped unit of work).</summary>
internal sealed class VirtualCareMonitor(
    HospitalDbContext db,
    RpmAlertService alerts,
    RpmEscalationService escalations,
    VirtualCareSettings settings,
    TelehealthBroadcaster broadcaster,
    TimeProvider time)
{
    private const int BatchSize = 200;

    /// <summary>Climbs the escalation levels due of critical alerts nobody acknowledged; returns how many alerts climbed.</summary>
    public Task<int> EscalateUnacknowledgedAsync(CancellationToken ct) => escalations.EscalateDueAsync(ct);

    public async Task<int> CloseMissedSessionsAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var overdueBefore = now - TelehealthSession.MissedAfter;
        var overdue = await db.Set<TelehealthSession>()
            .Where(s => (s.Status == TelehealthStatus.Scheduled || s.Status == TelehealthStatus.WaitingRoom) && s.ScheduledEndAt < overdueBefore)
            .OrderBy(s => s.ScheduledEndAt)
            .Take(BatchSize)
            .ToListAsync(ct);

        var missed = overdue.Where(s => s.MarkMissedIfOverdue(now)).ToList();
        if (missed.Count == 0)
        {
            return 0;
        }

        await db.SaveChangesAsync(ct);
        foreach (var session in missed)
        {
            await broadcaster.SessionChangedAsync(session, ct);
        }

        return missed.Count;
    }

    /// <summary>
    /// Raises a silence alert for each assigned device of an active enrolment that has sent nothing for its facility's
    /// threshold (<see cref="RpmDevice.IsSilent"/>), at most <see cref="BatchSize"/> a round, the longest silent first. Each
    /// facility's threshold is applied in the query, so a batch holds only devices silent past it: devices merely quiet for
    /// a while (a BP monitor used twice a day) never fill it and keep real silences from alerting. Those over the batch
    /// alert at the next round, as each alerted device drops out until its next reading.
    /// </summary>
    public async Task<int> RaiseSilenceAlertsAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var watched =
            from d in db.Set<RpmDevice>()
            join e in db.Set<RpmEnrollment>() on d.EnrollmentId equals (Guid?)e.Id
            where d.IsActive && d.SilenceAlertRaisedAt == null && e.Status == RpmEnrollmentStatus.Active
            select new { Device = d, Enrollment = e };
        var facilities = await watched.Select(x => x.Device.FacilityId).Distinct().OrderBy(f => f).ToListAsync(ct);
        var raised = new List<RpmAlert>();
        foreach (var facilityId in facilities)
        {
            var threshold = await settings.DeviceSilenceAsync(facilityId, ct);
            var silentSince = now - threshold;
            var candidates = await watched
                .Where(x => x.Device.FacilityId == facilityId && (x.Device.LastSeenAt ?? x.Device.AssignedAt ?? x.Device.CreatedAt) <= silentSince)
                .OrderBy(x => x.Device.LastSeenAt ?? x.Device.AssignedAt ?? x.Device.CreatedAt)
                .ThenBy(x => x.Device.Id)
                .Take(BatchSize - raised.Count)
                .ToListAsync(ct);
            foreach (var candidate in candidates.Where(c => c.Device.IsSilent(now, threshold)))
            {
                raised.Add(await alerts.RaiseSilenceAsync(candidate.Enrollment, candidate.Device, threshold, now, ct));
            }

            if (raised.Count >= BatchSize)
            {
                break;
            }
        }

        if (raised.Count == 0)
        {
            return 0;
        }

        await db.SaveChangesAsync(ct);
        await alerts.NotifyInAppAsync(raised, ct);
        return raised.Count;
    }
}
