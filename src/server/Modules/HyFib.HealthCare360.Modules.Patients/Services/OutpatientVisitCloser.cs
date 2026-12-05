using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Modules.Patients.Services;

/// <summary>
/// Completes out-patient visits by themselves (SRS OPW-07): where the facility enforces the steps the doctor's finish leaves a
/// visit in progress while the pharmacy and the bills are open, and nothing else closes it once they are settled. A visit is
/// completed when it is an out-patient visit or a teleconsultation in progress at such a facility, the doctor is done
/// (<see cref="DoctorDone"/>), no step is outstanding at <see cref="OutpatientGate.CompleteVisit"/>, and it was visited within
/// the last <see cref="LookBackDays"/> days. Each visit is completed as the desk completes it (<see cref="VisitService"/>:
/// the visit's lock, the journey read again, the token finished, <see cref="VisitCompleted"/> raised), in its own transaction.
/// </summary>
public sealed class OutpatientVisitCloser(
    HospitalDbContext db,
    OutpatientJourneyService journey,
    VisitService visits,
    TimeProvider time,
    ILogger<OutpatientVisitCloser> logger)
{
    /// <summary>Only visits from this many days back are looked at.</summary>
    public const int LookBackDays = 7;

    /// <summary>The most visits completed in one run; the rest wait for the next.</summary>
    public const int BatchSize = 200;

    /// <summary>The most visits looked at in one run, so a run stays short when many are waiting on a step.</summary>
    public const int ScanLimit = 1000;

    /// <summary>
    /// The doctor is done when the visit's queue token is completed, or, for a visit with no token, when the consultation step
    /// is done or overridden.
    /// </summary>
    public static bool DoctorDone(TokenStatus? token, IReadOnlyList<JourneyStep> steps) =>
        token is { } status
            ? status == TokenStatus.Completed
            : steps.Any(s => s.Step == OutpatientStep.Consultation && (s.Status == OutpatientStepStatus.Done || s.Status == OutpatientStepStatus.Overridden));

    /// <summary>Whether the visit is ready to complete by itself, as far as its token and steps show.</summary>
    public static bool Ready(TokenStatus? token, IReadOnlyList<JourneyStep> steps) =>
        DoctorDone(token, steps) && !OutpatientJourneyService.Outstanding(steps, OutpatientGate.CompleteVisit).Any();

    /// <summary>Completes every visit that is ready, oldest first, and returns how many were completed.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var since = time.GetUtcNow().AddDays(-LookBackDays);
        string[] facility = [HospitalDbContext.FacilityFilter];
        var candidates = await db.Set<Visit>().AsNoTracking().IgnoreQueryFilters(facility)
            .Where(v => (v.Type == VisitType.OutPatient || v.Type == VisitType.Telehealth)
                        && v.Status == VisitStatus.InProgress && v.VisitedAt >= since)
            .Select(v => new
            {
                Visit = v,
                Token = db.Set<QueueToken>().IgnoreQueryFilters(facility)
                    .Where(t => t.VisitId == v.Id).Select(t => (TokenStatus?)t.Status).FirstOrDefault(),
            })
            .Where(x => x.Token == null || x.Token == TokenStatus.Completed)
            .OrderBy(x => x.Visit.VisitedAt).ThenBy(x => x.Visit.Id)
            .Take(ScanLimit)
            .ToListAsync(ct);

        var enforced = new Dictionary<Guid, bool>();
        var completed = 0;
        foreach (var candidate in candidates)
        {
            if (completed >= BatchSize)
            {
                break;
            }

            var visit = candidate.Visit;
            try
            {
                if (!enforced.TryGetValue(visit.FacilityId, out var mandatory))
                {
                    enforced[visit.FacilityId] = mandatory = await journey.MandatoryAsync(visit.FacilityId, ct);
                }

                if (!mandatory || !Ready(candidate.Token, await journey.StepsAsync(visit, ct)))
                {
                    continue;
                }

                var result = await visits.CompleteAutomaticallyAsync(visit.Id, ct);
                if (result.IsSuccess)
                {
                    completed++;
                }
                else
                {
                    logger.LogDebug("Visit {VisitNumber} was left open: {Reason}", visit.VisitNumber, result.Error!.Message);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                db.ChangeTracker.Clear();
                logger.LogWarning(ex, "Visit {VisitNumber} could not be completed automatically; skipped", visit.VisitNumber);
            }
        }

        return completed;
    }
}

/// <summary>
/// Every 2 minutes on nodes that run jobs: completes the out-patient visits whose every step is resolved
/// (<see cref="OutpatientVisitCloser"/>).
/// </summary>
internal sealed class OutpatientVisitCloserJob(
    IServiceScopeFactory scopeFactory,
    IOptions<PlatformOptions> options,
    TimeProvider time,
    JobHeartbeats heartbeats,
    ILogger<OutpatientVisitCloserJob> logger) : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunsJobs)
        {
            return;
        }

        heartbeats.Expect(nameof(OutpatientVisitCloserJob), Interval);
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var completed = await scope.ServiceProvider.GetRequiredService<OutpatientVisitCloser>().RunOnceAsync(stoppingToken);
                if (completed > 0)
                {
                    logger.LogInformation("Out-patient visits: {Count} completed automatically", completed);
                }

                heartbeats.Beat(nameof(OutpatientVisitCloserJob));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Completing out-patient visits failed; it will run again in {Minutes} minutes", Interval.TotalMinutes);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
