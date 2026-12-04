using System.Security.Cryptography;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// The OneDrive copy's edges the review of the DL-1 fix found: a whole read of the drive passes over a file it cannot
/// place (in a folder HC360 may not read) rather than fail every run, and takes a package (a OneNote notebook) for the
/// folder it is; Graph asking HC360 to slow down (429 Too Many Requests) is waited for and the request sent again, and
/// trips no save's breaker; and the standby reads the whole drive once a day, so that documents in a folder renamed or
/// moved into the folder, which Graph's delta gives without what is in it, are fetched all the same.
/// </summary>
public sealed class OneDriveDeltaEdgeTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-delta-edge-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task A_whole_read_takes_packages_as_folders_and_passes_over_files_in_folders_it_may_not_read()
    {
        var (graph, folder) = Folder();
        graph.Packages.Add("HC360/Notebook");
        graph.Hidden.Add("HC360/Private");
        graph.Put("HC360/Notebook/Section.one", [1]);
        graph.Put("HC360/Private/secret.bin", [2]);
        graph.Put("HC360/files/2026/12/a.bin", [3]);

        var changes = await folder.ChangesAsync(null, Ct);

        changes.Files.Select(f => f.Path).ShouldBe(["Notebook/Section.one", "files/2026/12/a.bin"]);
        changes.Unplaced.ShouldBe(0, "a whole read gave every folder it lets HC360 see: no failure every run for a file behind one it does not");
    }

    [Fact]
    public async Task Graph_asking_to_slow_down_is_waited_for_and_the_request_sent_again()
    {
        var (graph, folder) = Folder();
        graph.Put("HC360/files/2026/12/a.bin", [1]);
        graph.Throttle = 2;

        var changes = await folder.ChangesAsync(null, Ct);

        changes.Files.Select(f => f.Path).ShouldBe(["files/2026/12/a.bin"]);
        graph.Throttle.ShouldBe(0, "both 429s were answered, and the requests sent again");
    }

    [Fact]
    public async Task Graph_asking_a_save_to_slow_down_longer_than_it_waits_trips_no_breaker()
    {
        var (graph, folder) = Folder();
        var health = new DocumentCopyHealth(TimeProvider.System);
        var copier = new DocumentCopier(folder, new DocumentCopySignal(), health, FakeGraph.Options(), NullLogger<DocumentCopier>.Instance);
        graph.ThrottleFor = TimeSpan.FromMinutes(1);
        graph.Throttle = 1;

        var copy = await copier.CopyAsync("2026/12/0193a0000000700080000000000000d2.bin", new byte[] { 1 }, TimeSpan.FromSeconds(15), Ct);

        (copy.Copied, copy.Failure).ShouldBe((false, OneDriveFailure.Unreachable));
        health.Current.ShouldBeNull("Graph answers: it is not out of reach");
        health.SaveMayCopy().ShouldBeTrue("the next save tries its copy");
        (await copier.CopyAsync("2026/12/0193a0000000700080000000000000d3.bin", new byte[] { 2 }, TimeSpan.FromSeconds(15), Ct)).Copied.ShouldBeTrue();
    }

    [Fact]
    public async Task The_standby_reads_the_whole_drive_once_a_day_and_so_fetches_what_the_delta_never_gave()
    {
        var (graph, folder) = Folder();
        var directories = new DataDirectories(new PlatformOptions { DataDirectory = _root });
        directories.EnsureCreated();
        var clock = new Clock(Start);
        var mirror = new DocumentMirror(folder, directories, clock, NullLogger<DocumentMirror>.Instance);
        var (first, second) = (Document(), Document());
        graph.Put($"HC360/files/2026/12/{first.Name}", first.Bytes);
        (await mirror.RunAsync("HC360-STANDBY", Ct)).Fetched.ShouldBe(1);

        // A document the delta never gives, as one in a folder renamed or moved into the folder: the kept link is past it.
        graph.Put($"HC360/files/2026/12/{second.Name}", second.Bytes);
        var state = JsonNode.Parse(await File.ReadAllTextAsync(mirror.StateFile, Ct))!;
        state["delta"]!["link"] = (await folder.ChangesAsync(null, Ct)).Next.Link;
        await File.WriteAllTextAsync(mirror.StateFile, state.ToJsonString(), Ct);

        clock.Now = Start.AddHours(1);
        (await mirror.RunAsync("HC360-STANDBY", Ct)).Fetched.ShouldBe(0, "the delta from the kept link does not give it");

        clock.Now = Start + DocumentMirror.WholeEvery;
        var whole = await mirror.RunAsync("HC360-STANDBY", Ct);
        (whole.Fetched, whole.Kept, whole.Failed).ShouldBe((1, 1, 0), "a day on, the whole drive is read: it is fetched");
        (await File.ReadAllBytesAsync(Path.Combine(directories.Files, "2026", "12", second.Name), Ct)).ShouldBe(second.Bytes);
    }

    private static (FakeGraph Graph, OneDriveFolder Folder) Folder()
    {
        var graph = new FakeGraph();
        var options = FakeGraph.Options();
        return (graph, new OneDriveFolder(options, new GraphTokens(options, graph.Clients(), graph.Store(), TimeProvider.System), graph.Clients()));
    }

    private static (string Name, byte[] Bytes) Document() => ($"{Guid.NewGuid():N}.bin", RandomNumberGenerator.GetBytes(300));

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
