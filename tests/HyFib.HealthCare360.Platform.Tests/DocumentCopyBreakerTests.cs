using System.Diagnostics;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using Microsoft.Extensions.Logging.Abstractions;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// Code review 2026-12-02, B3.13: while Microsoft Graph does not answer, every save used to wait out its whole budget for
/// its document's copy, and a save of several documents as many times over, inside its transaction. Now, once a copy has
/// found OneDrive out of reach, the saves leave their documents to the background copy at once; one save tries again every
/// <see cref="DocumentCopyHealth.SavesWaitAgainAfter"/>, and once a copy goes, every save waits for its copy again.
/// </summary>
public sealed class DocumentCopyBreakerTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(1);
    private static readonly DateTimeOffset Start = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task While_graph_does_not_answer_one_save_a_while_waits_for_its_copy_and_the_others_go_on_at_once()
    {
        var graph = new FakeGraph { PutDelay = TimeSpan.FromSeconds(30) };
        var clock = new Clock(Start);
        var health = new DocumentCopyHealth(clock);
        var options = FakeGraph.Options();
        var folder = new OneDriveFolder(options, new GraphTokens(options, graph.Clients(), graph.Store(), TimeProvider.System), graph.Clients());
        var copier = new DocumentCopier(folder, new DocumentCopySignal(), health, options, NullLogger<DocumentCopier>.Instance);
        int Puts() => graph.Requests.Count(r => r.Method == HttpMethod.Put);

        var first = await CopyAsync(copier, Budget);
        (first.Result.Copied, first.Result.Failure).ShouldBe((false, OneDriveFailure.Unreachable));
        first.Result.Error.ShouldNotBeNull().ShouldContain("took longer than 1 seconds");
        Puts().ShouldBe(1);

        var next = await CopyAsync(copier, Budget);
        (next.Result.Copied, next.Result.Failure).ShouldBe((false, OneDriveFailure.Unreachable));
        next.Result.Error.ShouldNotBeNull().ShouldContain("could not be reached moments ago");
        next.Took.ShouldBeLessThan(TimeSpan.FromMilliseconds(500), "the save goes on at once, its document left to the background copy");
        Puts().ShouldBe(1, "nothing is sent to a Graph that does not answer");

        clock.Now = Start + DocumentCopyHealth.SavesWaitAgainAfter;
        var trial = await CopyAsync(copier, Budget);
        trial.Result.Error.ShouldNotBeNull().ShouldContain("took longer than 1 seconds");
        Puts().ShouldBe(2, "once that long has passed, one save tries again");
        (await CopyAsync(copier, Budget)).Result.Error.ShouldNotBeNull().ShouldContain("could not be reached moments ago");
        Puts().ShouldBe(2, "and the others wait for what it found");

        // Graph answers again: the background copy, which never holds back, finds it so, and the saves copy again.
        graph.PutDelay = TimeSpan.Zero;
        (await CopyAsync(copier, budget: null)).Result.Copied.ShouldBeTrue();
        health.Current.ShouldBeNull();
        (await CopyAsync(copier, Budget)).Result.Copied.ShouldBeTrue();
        Puts().ShouldBe(4);
    }

    [Fact]
    public async Task A_copy_that_failed_for_any_other_reason_holds_back_no_save()
    {
        var graph = new FakeGraph();
        var health = new DocumentCopyHealth(new Clock(Start));
        var options = FakeGraph.Options();
        var folder = new OneDriveFolder(options, new GraphTokens(options, graph.Clients(), graph.Store(), TimeProvider.System), graph.Clients());
        var copier = new DocumentCopier(folder, new DocumentCopySignal(), health, options, NullLogger<DocumentCopier>.Instance);
        graph.Interfere = request => request.Method == HttpMethod.Put ? FakeGraph.Error(System.Net.HttpStatusCode.InsufficientStorage, "quotaLimitReached", "Full.") : null;

        (await CopyAsync(copier, Budget)).Result.Failure.ShouldBe(OneDriveFailure.Full);
        (await CopyAsync(copier, Budget)).Result.Failure.ShouldBe(OneDriveFailure.Full, "Graph answers at once: each save is told why, and waits for nothing");
        graph.Requests.Count(r => r.Method == HttpMethod.Put).ShouldBe(2);
    }

    private static async Task<(DocumentCopyResult Result, TimeSpan Took)> CopyAsync(DocumentCopier copier, TimeSpan? budget)
    {
        var watch = Stopwatch.StartNew();
        var result = await copier.CopyAsync($"2026/12/{Guid.NewGuid():N}.bin", new byte[] { 1, 2, 3 }, budget, Ct);
        return (result, watch.Elapsed);
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
