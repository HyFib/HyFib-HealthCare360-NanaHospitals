using System.Security.Cryptography;
using System.Text.Json;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// DED-20, gap review D2 ("keep the standby's documents folder filled from that second copy continuously"): the standby
/// fetches from the OneDrive folder each document it lacks or holds otherwise, checks it by its QuickXorHash before it
/// writes it, takes nothing but what HC360 stores, looks again from the same point after a run that missed one, and
/// tells the primary through the folder how it went; the primary's System health says when a standby that streams the
/// database does not fill its documents folder, has not for 15 minutes, or could not fetch some.
/// </summary>
public sealed class DocumentMirrorTests : IDisposable
{
    private const string Standby = "HC360-STANDBY";
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-mirror-" + Guid.NewGuid().ToString("N"));
    private readonly FakeGraph _graph = new();
    private readonly DataDirectories _directories;
    private readonly DocumentMirror _mirror;

    public DocumentMirrorTests()
    {
        _directories = new DataDirectories(new PlatformOptions { DataDirectory = _root });
        _directories.EnsureCreated();
        var options = FakeGraph.Options();
        var folder = new OneDriveFolder(options, new GraphTokens(options, _graph.Clients(), _graph.Store(), TimeProvider.System), _graph.Clients());
        _mirror = new DocumentMirror(folder, _directories, new Clock(Start), NullLogger<DocumentMirror>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task Each_document_in_the_folder_is_fetched_checked_and_written_and_nothing_else_is()
    {
        var (first, second) = (Document(), Document());
        _graph.Put($"HC360/files/2026/11/{first.Name}", first.Bytes);
        _graph.Put($"HC360/files/2026/12/{second.Name}", second.Bytes);
        _graph.Put("HC360/files/notes.txt", [1, 2, 3]);
        _graph.Put("HC360/files/2026/12/NOT-A-DOCUMENT.bin", [4]);
        _graph.Put("HC360/status/HC360-PRIMARY.json", [5]);
        _graph.Put("Personal/photo.jpg", [6]);

        var run = await _mirror.RunAsync(Standby, Ct);

        run.ShouldBe(new DocumentMirrorRun(2, 0, 0, null));
        (await File.ReadAllBytesAsync(Local("2026/11", first.Name), Ct)).ShouldBe(first.Bytes);
        (await File.ReadAllBytesAsync(Local("2026/12", second.Name), Ct)).ShouldBe(second.Bytes);
        Directory.GetFiles(_directories.Files, "*", SearchOption.AllDirectories).Length.ShouldBe(2, "only documents as HC360 stores them, yyyy/MM/<id>.bin");

        var status = JsonSerializer.Deserialize<DocumentMirrorStatus>(_graph.Files["HC360/status/HC360-STANDBY.json"], new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        status.ShouldBe(new DocumentMirrorStatus(Standby, Start, 2, 0, null), "the primary reads how it went");
    }

    [Fact]
    public async Task The_next_run_fetches_what_changed_since_and_keeps_what_is_here_already()
    {
        var (first, second) = (Document(), Document());
        _graph.Put($"HC360/files/2026/12/{first.Name}", first.Bytes);
        await _mirror.RunAsync(Standby, Ct);

        (await _mirror.RunAsync(Standby, Ct)).ShouldBe(new DocumentMirrorRun(0, 0, 0, null), "nothing changed: nothing is read");

        _graph.Put($"HC360/files/2026/12/{second.Name}", second.Bytes);
        var reEncrypted = RandomNumberGenerator.GetBytes(300);
        _graph.Put($"HC360/files/2026/12/{first.Name}", reEncrypted);
        (await _mirror.RunAsync(Standby, Ct)).ShouldBe(new DocumentMirrorRun(2, 0, 0, null), "the new one, and the one re-encrypted by a key rotation");
        (await File.ReadAllBytesAsync(Local("2026/12", first.Name), Ct)).ShouldBe(reEncrypted);
    }

    [Fact]
    public async Task A_document_here_already_as_onedrive_holds_it_is_kept()
    {
        var document = Document();
        _graph.Put($"HC360/files/2026/12/{document.Name}", document.Bytes);
        Directory.CreateDirectory(Path.GetDirectoryName(Local("2026/12", document.Name))!);
        await File.WriteAllBytesAsync(Local("2026/12", document.Name), document.Bytes, Ct);

        (await _mirror.RunAsync(Standby, Ct)).ShouldBe(new DocumentMirrorRun(0, 1, 0, null));
        _graph.Requests.ShouldNotContain(r => r.Uri.Host == "download.fake", "nothing is fetched that is here already");
    }

    [Fact]
    public async Task A_document_that_comes_otherwise_than_onedrive_lists_it_is_not_written_and_fetched_again_next_time()
    {
        var document = Document();
        _graph.Put($"HC360/files/2026/12/{document.Name}", document.Bytes);
        _graph.Interfere = request => request.RequestUri!.Host == "download.fake"
            ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(RandomNumberGenerator.GetBytes(64)) }
            : null;

        var torn = await _mirror.RunAsync(Standby, Ct);

        (torn.Fetched, torn.Failed).ShouldBe((0, 1));
        torn.Error.ShouldNotBeNull().ShouldContain("came from OneDrive otherwise than OneDrive lists it");
        File.Exists(Local("2026/12", document.Name)).ShouldBeFalse("a damaged download is never written");

        _graph.Interfere = null;
        (await _mirror.RunAsync(Standby, Ct)).ShouldBe(new DocumentMirrorRun(1, 0, 0, null), "the next run looks again from where the missed one started");
        (await File.ReadAllBytesAsync(Local("2026/12", document.Name), Ct)).ShouldBe(document.Bytes);
    }

    [Fact]
    public async Task With_onedrive_out_of_reach_the_run_says_so_and_changes_nothing()
    {
        _graph.Put($"HC360/files/2026/12/{Document().Name}", [1]);
        _graph.Offline = true;

        var run = await _mirror.RunAsync(Standby, Ct);

        (run.Fetched, run.Failed).ShouldBe((0, 1));
        run.Error.ShouldNotBeNull().ShouldContain("could not be reached");
        Directory.GetFiles(_directories.Files, "*", SearchOption.AllDirectories).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_primary_reads_what_every_other_server_says_of_its_documents_folder()
    {
        await _mirror.RunAsync(Standby, Ct);
        _graph.Put("HC360/status/HC360-PRIMARY.json", JsonSerializer.SerializeToUtf8Bytes(new DocumentMirrorStatus("HC360-PRIMARY", Start, 0, 0, null)));
        _graph.Put("HC360/status/readme.txt", [1]);

        var statuses = await _mirror.StatusesAsync("HC360-PRIMARY", Ct);

        statuses.ShouldHaveSingleItem().ShouldBe(new DocumentMirrorStatus(Standby, Start, 0, 0, null), "its own and anything else are left out");
    }

    [Fact]
    public async Task The_documents_mirror_command_says_what_it_did_and_exits_otherwise_when_a_document_did_not_come()
    {
        _graph.Put($"HC360/files/2026/12/{Document().Name}", [1, 2]);
        await using var services = new ServiceCollection().AddSingleton(FakeGraph.Options()).AddSingleton(_mirror).BuildServiceProvider();
        var (output, error) = (new StringWriter(), new StringWriter());

        (await DocumentMirrorCommand.RunAsync(services, output, error, Ct)).ShouldBe(0);
        output.ToString().ShouldContain("Documents from OneDrive: 1 fetched, 0 here already, 0 not fetched.");

        _graph.Offline = true;
        (await DocumentMirrorCommand.RunAsync(services, output, error, Ct)).ShouldBe(2, "the scheduled task's history shows it");
        error.ToString().ShouldContain("could not be reached");

        await using var off = new ServiceCollection().AddSingleton(Options.Create(new PlatformOptions())).BuildServiceProvider();
        (await DocumentMirrorCommand.RunAsync(off, output, error, Ct)).ShouldBe(1);
        error.ToString().ShouldContain("run Enable-HC360DocumentCopy.ps1 -Standby");
    }

    [Fact]
    public void System_health_says_when_the_standby_does_not_fill_its_documents_folder_or_has_not_lately()
    {
        DocumentCopyWarnings.StandbyWarnings(null, standbyStreams: true, Start).ShouldBeEmpty("not read yet");
        DocumentCopyWarnings.StandbyWarnings([], standbyStreams: false, Start).ShouldBeEmpty("no standby");

        var unfilled = DocumentCopyWarnings.StandbyWarnings([], standbyStreams: true, Start).ShouldHaveSingleItem();
        (unfilled.Code, unfilled.Severity).ShouldBe((DocumentCopyWarnings.StandbyUnfilledCode, "warning"));
        unfilled.Message.ShouldContain("Run Enable-HC360DocumentCopy.ps1 -Standby on the standby.");

        var fresh = new DocumentMirrorStatus(Standby, Start, 3, 0, null);
        DocumentCopyWarnings.StandbyWarnings([fresh], standbyStreams: true, Start.AddMinutes(15)).ShouldBeEmpty();

        var behind = DocumentCopyWarnings.StandbyWarnings([fresh], standbyStreams: true, Start.AddMinutes(16)).ShouldHaveSingleItem();
        behind.Code.ShouldBe(DocumentCopyWarnings.StandbyBehindCode);
        behind.Message.ShouldContain("HC360 documents from OneDrive");
        behind.Message.ShouldContain("delete status/HC360-STANDBY.json in the OneDrive folder");

        var missed = DocumentCopyWarnings.StandbyWarnings([fresh with { Failed = 2, Error = "could not be reached" }], standbyStreams: true, Start)
            .ShouldHaveSingleItem();
        missed.Message.ShouldContain("could not fetch 2 document(s) from OneDrive (could not be reached)");
    }

    private string Local(string month, string name) => Path.Combine(_directories.Files, month.Replace('/', Path.DirectorySeparatorChar), name);

    private static (string Name, byte[] Bytes) Document() => ($"{Guid.NewGuid():N}.bin", RandomNumberGenerator.GetBytes(500));

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
