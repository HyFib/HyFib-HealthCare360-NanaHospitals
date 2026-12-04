using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// Code review 2026-12-02, DL-1 and DL-7, on the standby: its <c>documents mirror</c> keeps the drive's folders with the
/// delta's link, so a later run places the files Graph lists by their folders' IDs; a state kept before that (a link past
/// every document, which the mirror could not place and so passed over) is not read, and the run fetches them; files the
/// delta lists in a folder not known are failures, and the next run looks at the drive whole; and a link Graph no longer
/// takes (410 Gone) does not stop the mirror for good.
/// </summary>
public sealed class DocumentMirrorDeltaTests : IDisposable
{
    private const string Standby = "HC360-STANDBY";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-mirror-delta-" + Guid.NewGuid().ToString("N"));
    private readonly FakeGraph _graph = new();
    private readonly DataDirectories _directories;
    private readonly OneDriveFolder _folder;
    private readonly DocumentMirror _mirror;

    public DocumentMirrorDeltaTests()
    {
        _directories = new DataDirectories(new PlatformOptions { DataDirectory = _root });
        _directories.EnsureCreated();
        var options = FakeGraph.Options();
        _folder = new OneDriveFolder(options, new GraphTokens(options, _graph.Clients(), _graph.Store(), TimeProvider.System), _graph.Clients());
        _mirror = new DocumentMirror(_folder, _directories, TimeProvider.System, NullLogger<DocumentMirror>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task A_state_kept_before_the_folders_were_kept_is_not_read_and_the_documents_passed_over_are_fetched()
    {
        var (first, second) = (Document(), Document());
        _graph.Put($"HC360/files/2026/12/{first.Name}", first.Bytes);
        _graph.Put($"HC360/files/2026/12/{second.Name}", second.Bytes);

        // What the mirror kept before: a link past both documents, which it could not place by path and so passed over.
        var past = (await _folder.ChangesAsync(null, Ct)).Next.Link;
        Directory.CreateDirectory(Path.GetDirectoryName(_mirror.StateFile)!);
        await File.WriteAllTextAsync(_mirror.StateFile, JsonSerializer.Serialize(new { deltaLink = past, at = DateTimeOffset.UtcNow }), Ct);

        (await _mirror.RunAsync(Standby, Ct)).ShouldBe(new DocumentMirrorRun(2, 0, 0, null), "the folder is looked at whole: both are fetched");
        (await File.ReadAllBytesAsync(Local(first.Name), Ct)).ShouldBe(first.Bytes);
        (await File.ReadAllBytesAsync(Local(second.Name), Ct)).ShouldBe(second.Bytes);
        (await _mirror.RunAsync(Standby, Ct)).ShouldBe(new DocumentMirrorRun(0, 0, 0, null), "then it looks from where it left off");
    }

    [Fact]
    public async Task Files_listed_in_a_folder_not_known_are_failures_and_the_next_run_looks_at_the_drive_whole()
    {
        var (first, second) = (Document(), Document());
        _graph.Put($"HC360/files/2026/12/{first.Name}", first.Bytes);
        (await _mirror.RunAsync(Standby, Ct)).ShouldBe(new DocumentMirrorRun(1, 0, 0, null));

        // The folder 2026/12 dropped from what the mirror keeps, and Graph listing the new document without its folders.
        var state = JsonNode.Parse(await File.ReadAllTextAsync(_mirror.StateFile, Ct))!;
        state["delta"]!["folders"]!.AsObject().Remove(FakeGraph.IdOf("HC360/files/2026/12")).ShouldBeTrue();
        await File.WriteAllTextAsync(_mirror.StateFile, state.ToJsonString(), Ct);
        _graph.ExcludeParents = true;
        _graph.Put($"HC360/files/2026/12/{second.Name}", second.Bytes);

        var missed = await _mirror.RunAsync(Standby, Ct);
        (missed.Fetched, missed.Failed).ShouldBe((0, 1), "it may be a document: not passed over, and not reported as all well");
        missed.Error.ShouldNotBeNull().ShouldContain("in a folder it did not give");
        var status = JsonSerializer.Deserialize<DocumentMirrorStatus>(_graph.Files[$"HC360/{DocumentMirror.StatusPath(Standby)}"], new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        status.Failed.ShouldBe(1, "the primary's System health hears of it");

        (await _mirror.RunAsync(Standby, Ct)).ShouldBe(new DocumentMirrorRun(1, 1, 0, null), "the drive looked at whole: the new document is fetched, the first kept");
        (await File.ReadAllBytesAsync(Local(second.Name), Ct)).ShouldBe(second.Bytes);
    }

    [Fact]
    public async Task A_link_graph_no_longer_takes_does_not_stop_the_mirror_for_good()
    {
        var (first, second) = (Document(), Document());
        _graph.Put($"HC360/files/2026/12/{first.Name}", first.Bytes);
        await _mirror.RunAsync(Standby, Ct);
        _graph.Put($"HC360/files/2026/12/{second.Name}", second.Bytes);

        _graph.ExpireDeltaLinks();

        (await _mirror.RunAsync(Standby, Ct)).ShouldBe(new DocumentMirrorRun(1, 1, 0, null), "410 Gone: the folder is looked at whole, and the new one fetched");
        (await File.ReadAllBytesAsync(Local(second.Name), Ct)).ShouldBe(second.Bytes);
    }

    private string Local(string name) => Path.Combine(_directories.Files, "2026", "12", name);

    private static (string Name, byte[] Bytes) Document() => ($"{Guid.NewGuid():N}.bin", RandomNumberGenerator.GetBytes(300));
}
