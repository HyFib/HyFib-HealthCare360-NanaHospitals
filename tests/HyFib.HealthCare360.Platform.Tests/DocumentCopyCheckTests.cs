using System.Net;
using HyFib.HealthCare360.Platform.Files.OneDrive;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// DED-20, gap review D2: before the copy is turned on, the server's <c>documents check</c> shows on the hospital's own
/// tenant that the OneDrive folder takes HC360's copies (a file put, read back whole by its QuickXorHash, and deleted),
/// and each failure says what to put right: the certificate not uploaded, the folder not granted, the drive wrong, the
/// internet out of reach.
/// </summary>
public sealed class DocumentCopyCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_folder_that_takes_hc360s_copies_passes_and_keeps_nothing_of_the_check()
    {
        var graph = new FakeGraph();
        var (code, output, error) = await CheckAsync(graph);

        (code, error).ShouldBe((0, string.Empty));
        output.ShouldContain("OneDrive holds it as it was sent (its size and QuickXorHash)");
        output.ShouldContain("It reads back whole");
        output.ShouldEndWith($"The OneDrive folder takes HC360's copies.{Environment.NewLine}");
        graph.Files.ShouldBeEmpty("the check's file is deleted");
        graph.Requests.ShouldContain(r => r.Method == HttpMethod.Put && r.Uri.AbsolutePath.Contains("/HC360/check/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Each_failure_says_what_to_put_right()
    {
        var registered = new FakeGraph();
        var (code, _, error) = await CheckAsync(registered, certificate: new FakeGraph().Store());
        code.ShouldBe(2);
        error.ShouldContain("AADSTS700027");
        error.ShouldContain("Upload this server's certificate (the .cer file Enable-HC360DocumentCopy.ps1 wrote) to the app registration");

        var refused = new FakeGraph { Interfere = r => r.RequestUri!.Host == "graph.microsoft.com" ? FakeGraph.Error(HttpStatusCode.Forbidden, "accessDenied", "Access denied") : null };
        (await CheckAsync(refused)).Error.ShouldContain("give it Sites.Selected, with admin consent, and write access to the OneDrive's site");

        var offline = new FakeGraph { Offline = true };
        (await CheckAsync(offline)).Error.ShouldContain("let it through the firewall, or the hospital's proxy, to login.microsoftonline.com, graph.microsoft.com");

        var wrongDrive = new FakeGraph { Interfere = r => r.RequestUri!.Host == "graph.microsoft.com" ? FakeGraph.Error(HttpStatusCode.NotFound, "itemNotFound", "Not found") : null };
        (await CheckAsync(wrongDrive)).Error.ShouldContain($"There is no drive {FakeGraph.DriveId}");
    }

    [Fact]
    public async Task Values_that_cannot_work_are_named_without_signing_in()
    {
        var graph = new FakeGraph();
        var copy = FakeGraph.Options().Value.DocumentCopy;
        copy.ClientId = "not-a-guid";

        var (code, _, error) = await CheckAsync(graph, copy);

        code.ShouldBe(1);
        error.ShouldContain("HealthCare360:DocumentCopy:ClientId is 'not-a-guid'");
        graph.Requests.ShouldBeEmpty();
    }

    private static async Task<(int Code, string Output, string Error)> CheckAsync(
        FakeGraph graph, DocumentCopyOptions? copy = null, IDocumentCopyCertificate? certificate = null)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await DocumentCopyCheckCommand.RunAsync(copy ?? FakeGraph.Options().Value.DocumentCopy, graph.Clients(), certificate ?? graph.Store(), output, error, Ct);
        return (code, output.ToString(), error.ToString());
    }
}
