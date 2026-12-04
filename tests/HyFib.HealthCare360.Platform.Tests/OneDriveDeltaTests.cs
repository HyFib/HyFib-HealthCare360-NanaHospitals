using System.Net;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using Microsoft.Extensions.Logging.Abstractions;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// Code review 2026-12-02, DL-1, DL-7 and DL-8. Microsoft Graph's delta of a drive names no item's path: "The
/// parentReference property on items won't include a value for path ... When using delta you should always track items
/// by id" (Microsoft Learn, driveItem: delta). The folder's files are placed through the drive's folders, kept by ID from
/// one look to the next, so the standby fills its documents folder from OneDrive rather than finding nothing and saying
/// all is well; a link Graph no longer takes (410 Gone) looks at the drive whole again; and an answer that breaks off
/// is OneDrive out of reach, never an error that fails the save waiting for its copy. Against <see cref="FakeGraph"/>,
/// whose delta is the one Microsoft describes.
/// </summary>
public sealed class OneDriveDeltaTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_delta_names_no_paths_and_the_folders_files_are_placed_through_their_folders_ids()
    {
        var (graph, folder) = Folder();
        graph.Put("HC360/files/2026/12/a.bin", [1]);
        graph.Put("Other/files/2026/12/b.bin", [2]);

        // As Graph gives it: every item with its folder's ID, none with a path.
        using var http = graph.Clients().CreateClient("raw");
        var signIn = new GraphTokens(FakeGraph.Options(), graph.Clients(), graph.Store(), TimeProvider.System);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://graph.microsoft.com/v1.0/drives/{Uri.EscapeDataString(FakeGraph.DriveId)}/root/delta");
        request.Headers.Authorization = new("Bearer", await signIn.GetAsync(refresh: false, Ct));
        using var raw = await http.SendAsync(request, Ct);
        var items = (JsonNode.Parse(await raw.Content.ReadAsStringAsync(Ct))!["value"] as JsonArray)!;
        items.ShouldNotBeEmpty();
        items.ShouldAllBe(item => item!["parentReference"]!["path"] == null, "Graph's delta gives no item's path");

        var changes = await folder.ChangesAsync(null, Ct);

        changes.Files.Select(f => f.Path).ShouldBe(["files/2026/12/a.bin"], "the folder's file, placed by its folders' IDs; not another folder's of the same name below");
        changes.Unplaced.ShouldBe(0);
        changes.Next.RootId.ShouldBe(FakeGraph.RootId);
        changes.Next.Folders[FakeGraph.IdOf("HC360/files/2026/12")].ShouldBe(new OneDriveFolderEntry("12", FakeGraph.IdOf("HC360/files/2026")));
    }

    [Fact]
    public async Task Items_listed_before_their_folders_are_placed_once_every_page_is_read()
    {
        var (graph, folder) = Folder();
        graph.ChildrenFirst = true;
        graph.Put("HC360/files/2026/11/a.bin", [1]);
        graph.Put("HC360/files/2026/12/b.bin", [2, 2]);

        var changes = await folder.ChangesAsync(null, Ct);

        changes.Files.Select(f => f.Path).ShouldBe(["files/2026/11/a.bin", "files/2026/12/b.bin"], "Graph promises no order: the files come first, their folders pages later");
    }

    [Fact]
    public async Task A_later_look_places_files_through_the_folders_kept_though_graph_gives_them_without_their_folders()
    {
        var (graph, folder) = Folder();
        graph.Put("HC360/files/2026/12/a.bin", [1]);
        var first = await folder.ChangesAsync(null, Ct);

        graph.ExcludeParents = true;
        graph.Put("HC360/files/2026/12/b.bin", [2]);
        graph.Put("HC360/files/2027/01/c.bin", [3]);
        var next = await folder.ChangesAsync(first.Next, Ct);

        next.Files.Select(f => f.Path).ShouldBe(["files/2026/12/b.bin", "files/2027/01/c.bin"],
            "one in a folder kept from the first look; one in folders made since, which are changes of their own");
        next.Unplaced.ShouldBe(0);
    }

    [Fact]
    public async Task A_file_in_a_folder_not_known_is_counted_not_passed_over()
    {
        var (graph, folder) = Folder();
        graph.Put("HC360/files/2026/12/a.bin", [1]);
        var first = await folder.ChangesAsync(null, Ct);
        var forgotten = first.Next with
        {
            Folders = first.Next.Folders.Where(f => f.Key != FakeGraph.IdOf("HC360/files/2026/12")).ToDictionary(f => f.Key, f => f.Value),
        };

        graph.ExcludeParents = true;
        graph.Put("HC360/files/2026/12/b.bin", [2]);
        var next = await folder.ChangesAsync(forgotten, Ct);

        next.Files.ShouldBeEmpty();
        next.Unplaced.ShouldBe(1, "it may be a document: the caller is told, and looks at the drive whole");
    }

    [Fact]
    public async Task A_link_graph_no_longer_takes_is_answered_by_looking_at_the_drive_whole()
    {
        var (graph, folder) = Folder();
        graph.Put("HC360/files/2026/12/a.bin", [1]);
        var first = await folder.ChangesAsync(null, Ct);
        graph.Put("HC360/files/2026/12/b.bin", [2]);

        graph.ExpireDeltaLinks();
        var again = await folder.ChangesAsync(first.Next, Ct);

        again.Files.Select(f => f.Path).ShouldBe(["files/2026/12/a.bin", "files/2026/12/b.bin"], "410 Gone: every file, as from the start");
        graph.Put("HC360/files/2026/12/c.bin", [3]);
        (await folder.ChangesAsync(again.Next, Ct)).Files.Select(f => f.Path).ShouldBe(["files/2026/12/c.bin"], "and the new link is Graph's own again");
    }

    [Fact]
    public async Task An_answer_that_breaks_off_is_onedrive_out_of_reach_and_never_fails_the_save()
    {
        var (graph, folder) = Folder();
        graph.Interfere = request => request.Method == HttpMethod.Put ? new HttpResponseMessage(HttpStatusCode.Created) { Content = new BrokenContent() } : null;

        var put = await Should.ThrowAsync<OneDriveException>(() => folder.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct));
        (put.Failure, put.Passes).ShouldBe((OneDriveFailure.Unreachable, true));
        put.Message.ShouldContain("broke off its answer");

        var copier = new DocumentCopier(folder, new DocumentCopySignal(), new DocumentCopyHealth(TimeProvider.System), FakeGraph.Options(), NullLogger<DocumentCopier>.Instance);
        var copy = await copier.CopyAsync("2026/12/0193a0000000700080000000000000d2.bin", new byte[] { 1, 2, 3 }, TimeSpan.FromSeconds(15), Ct);
        (copy.Copied, copy.Failure).ShouldBe((false, OneDriveFailure.Unreachable), "the save goes on: the document is copied in the background");

        graph.Interfere = request => request.RequestUri!.Host == "download.fake" ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new BrokenContent() } : null;
        graph.Put("HC360/files/2026/12/b.bin", [2]);
        (await Should.ThrowAsync<OneDriveException>(() => folder.ReadAsync("files/2026/12/b.bin", Ct))).Failure.ShouldBe(OneDriveFailure.Unreachable);
    }

    [Fact]
    public async Task A_sign_in_answered_with_something_other_than_entra_ids_is_onedrive_out_of_reach()
    {
        var (graph, folder) = Folder();
        graph.Interfere = request => request.RequestUri!.Host == "login.microsoftonline.com"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Sign in to the hospital's proxy</html>") }
            : null;

        var refused = await Should.ThrowAsync<OneDriveException>(() => folder.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct));

        refused.Failure.ShouldBe(OneDriveFailure.Unreachable);
        refused.Message.ShouldContain("not JSON");
    }

    [Fact]
    public async Task The_check_finds_its_file_among_the_folders_changes_or_fails_saying_the_standby_could_not()
    {
        var listed = new FakeGraph();
        var (code, output, _) = await CheckAsync(listed);
        code.ShouldBe(0);
        output.ShouldContain("Finding it among the folder's changes, as the standby will");
        output.ShouldContain("The standby would find it. Deleting it");

        // A delta that lists nothing, as one that could not be placed by path did: the check says so, and leaves nothing behind.
        var unlisted = new FakeGraph();
        unlisted.Interfere = request => request.RequestUri!.AbsolutePath.EndsWith("/root/delta", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(new JsonObject
                {
                    ["value"] = new JsonArray(),
                    ["@odata.deltaLink"] = $"https://graph.microsoft.com/v1.0/drives/{Uri.EscapeDataString(FakeGraph.DriveId)}/root/delta?token=0-0",
                }.ToJsonString()),
            }
            : null;
        var (failed, _, error) = await CheckAsync(unlisted);
        failed.ShouldBe(2);
        error.ShouldContain("so the standby could not find the documents");
        unlisted.Files.ShouldBeEmpty("the check's file is deleted all the same");
    }

    private static async Task<(int Code, string Output, string Error)> CheckAsync(FakeGraph graph)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await DocumentCopyCheckCommand.RunAsync(FakeGraph.Options().Value.DocumentCopy, graph.Clients(), graph.Store(), output, error, TimeSpan.Zero, Ct);
        return (code, output.ToString(), error.ToString());
    }

    private static (FakeGraph Graph, OneDriveFolder Folder) Folder()
    {
        var graph = new FakeGraph();
        var options = FakeGraph.Options();
        return (graph, new OneDriveFolder(options, new GraphTokens(options, graph.Clients(), graph.Store(), TimeProvider.System), graph.Clients()));
    }

    /// <summary>A body whose connection breaks off after the status came: reading it fails.</summary>
    private sealed class BrokenContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new IOException("Unable to read data from the transport connection: An existing connection was forcibly closed by the remote host.");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
