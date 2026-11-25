using System.Collections.Concurrent;
using HyFib.HealthCare360.Platform.Networking;

namespace HyFib.HealthCare360.Platform.Hosting;

/// <summary>
/// When each background job last finished a pass, on the server that runs the jobs (gap review P2: there was no alert when
/// a job stopped). A job says how often it runs when it starts (<see cref="Expect"/>) and reports each pass that ends without
/// failing (<see cref="Beat"/>). One that has not for twice its interval and ten minutes more has stalled: it died, hangs,
/// or fails every time. System health says so, critically, which tells IT on-call (<see cref="Warning"/>). A job that
/// stopped because the server let the jobs go to another is not counted: only the server running the jobs looks.
/// </summary>
public sealed class JobHeartbeats(TimeProvider time)
{
    /// <summary>The warning naming the background jobs that have stalled.</summary>
    public const string StalledCode = "jobs.stalled";

    /// <summary>The grace on top of twice a job's interval before it counts as stalled.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, Entry> _jobs = new(StringComparer.Ordinal);

    /// <summary>A job's beat: how often it runs, since when it is expected to, and when it last finished a pass.</summary>
    public sealed record Entry(TimeSpan Every, DateTimeOffset ExpectedSince, DateTimeOffset? LastBeat);

    /// <summary>The job starts, and runs every <paramref name="every"/>: from now on, it is expected to finish passes.</summary>
    public void Expect(string job, TimeSpan every)
    {
        var now = time.GetUtcNow();
        _jobs.AddOrUpdate(job, _ => new Entry(every, now, null), (_, old) => old with { Every = every, ExpectedSince = now });
    }

    /// <summary>The job finished a pass without failing.</summary>
    public void Beat(string job)
    {
        var now = time.GetUtcNow();
        _jobs.AddOrUpdate(job, _ => new Entry(TimeSpan.Zero, now, now), (_, old) => old with { LastBeat = now });
    }

    /// <summary>What is known of each job, by name.</summary>
    public IReadOnlyDictionary<string, Entry> Jobs => _jobs;

    /// <summary>The jobs that have not finished a pass for twice their interval and <see cref="Grace"/> more, by name.</summary>
    public IReadOnlyList<string> Stalled(DateTimeOffset now) =>
        [.. _jobs.Where(j => j.Value.Every > TimeSpan.Zero && Due(j.Value, now)).Select(j => j.Key).Order(StringComparer.Ordinal)];

    /// <summary>The warning naming the stalled jobs, or null when none has.</summary>
    public HealthWarning? Warning(DateTimeOffset now) =>
        Stalled(now) is { Count: > 0 } stalled
            ? new HealthWarning(StalledCode, "critical",
                $"{(stalled.Count == 1 ? "A background job has stopped finishing its work" : $"{stalled.Count} background jobs have stopped finishing their work")}: {string.Join(", ", stalled.Take(10))}"
                + (stalled.Count > 10 ? " and more" : string.Empty) + ". Check the server's log for the errors, and restart the HC360 Server service if they do not recover.")
            : null;

    private static bool Due(Entry entry, DateTimeOffset now)
    {
        var since = entry.LastBeat is { } beat && beat > entry.ExpectedSince ? beat : entry.ExpectedSince;
        return now - since > (2 * entry.Every) + Grace;
    }
}
