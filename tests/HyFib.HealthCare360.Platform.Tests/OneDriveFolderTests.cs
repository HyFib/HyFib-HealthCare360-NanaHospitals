using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Files.OneDrive;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// DED-20, gap review D2: HC360 reaches the hospital's OneDrive folder through Microsoft Graph, signed in as the app
/// registration with this server's certificate and no secret. It puts a document and gets back the QuickXorHash it is
/// checked by, reads one by Graph's download address without HC360's token, deletes one, lists what changed in the
/// folder alone, and says of each failure whether it passes by itself or needs IT. Against <see cref="FakeGraph"/>.
/// </summary>
public sealed class OneDriveFolderTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_sign_in_is_a_client_assertion_signed_with_this_servers_certificate()
    {
        var graph = new FakeGraph();
        var endpoint = GraphTokens.TokenEndpoint(FakeGraph.Options().Value.DocumentCopy);
        endpoint.ShouldBe($"https://login.microsoftonline.com/{FakeGraph.Tenant}/oauth2/v2.0/token");
        var id = Guid.NewGuid();

        var parts = GraphTokens.Assertion(graph.Certificate, FakeGraph.ClientId, endpoint, Start, id).Split('.');

        parts.Length.ShouldBe(3);
        var header = JsonNode.Parse(Base64Url.DecodeFromChars(parts[0]))!;
        header["alg"]!.GetValue<string>().ShouldBe("PS256");
        header["typ"]!.GetValue<string>().ShouldBe("JWT");
        header["x5t#S256"]!.GetValue<string>().ShouldBe(Base64Url.EncodeToString(SHA256.HashData(graph.Certificate.RawData)));
        var claims = JsonNode.Parse(Base64Url.DecodeFromChars(parts[1]))!;
        claims["aud"]!.GetValue<string>().ShouldBe(endpoint);
        (claims["iss"]!.GetValue<string>(), claims["sub"]!.GetValue<string>()).ShouldBe((FakeGraph.ClientId, FakeGraph.ClientId));
        claims["jti"]!.GetValue<string>().ShouldBe(id.ToString());
        (claims["nbf"]!.GetValue<long>(), claims["iat"]!.GetValue<long>()).ShouldBe((Start.ToUnixTimeSeconds(), Start.ToUnixTimeSeconds()));
        claims["exp"]!.GetValue<long>().ShouldBe(Start.ToUnixTimeSeconds() + 600, "ten minutes: Microsoft asks for 5 to 10");
        using var key = graph.Certificate.GetRSAPublicKey()!;
        key.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pss)
            .ShouldBeTrue("RSA-PSS with SHA-256, by the certificate's key");
    }

    [Fact]
    public async Task A_token_is_kept_until_shortly_before_it_expires_and_fetched_again_when_graph_refuses_it()
    {
        var clock = new Clock(Start);
        var (graph, folder) = Folder(clock: clock);

        await folder.PutAsync("files/2026/12/a.bin", "one"u8.ToArray(), Ct);
        await folder.PutAsync("files/2026/12/b.bin", "two"u8.ToArray(), Ct);
        graph.TokensIssued.ShouldBe(1, "the token is kept");

        graph.RevokeTokens();
        await folder.PutAsync("files/2026/12/c.bin", "three"u8.ToArray(), Ct);
        graph.TokensIssued.ShouldBe(2, "refused (401), a new one, and the put goes through");
        graph.Files.Keys.ShouldContain("HC360/files/2026/12/c.bin");

        clock.Now = Start.AddMinutes(56);
        await folder.GetAsync("files/2026/12/c.bin", Ct);
        graph.TokensIssued.ShouldBe(3, "an hour's token is fetched again five minutes before it expires");
    }

    [Fact]
    public async Task A_document_put_in_the_folder_comes_back_with_the_quickxorhash_graph_holds()
    {
        var (graph, folder) = Folder(folderName: "HC360 Copies/Nana Theni");
        var bytes = RandomNumberGenerator.GetBytes(1000);

        var put = await folder.PutAsync("files/2026/12/0193a0000000700080000000000000d2.bin", bytes, Ct);

        put.ShouldBe(new OneDriveFile("files/2026/12/0193a0000000700080000000000000d2.bin", 1000, QuickXorHash.Of(bytes)));
        graph.Files["HC360 Copies/Nana Theni/files/2026/12/0193a0000000700080000000000000d2.bin"].ShouldBe(bytes, "a folder's spaces are escaped");
        (await folder.GetAsync("files/2026/12/0193a0000000700080000000000000d2.bin", Ct)).ShouldBe(put);
        (await folder.GetAsync("files/2026/12/missing.bin", Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task A_read_follows_graphs_download_address_without_hc360s_token()
    {
        var (graph, folder) = Folder();
        graph.Put("HC360/files/2026/12/a.bin", "scan"u8.ToArray());

        (await folder.ReadAsync("files/2026/12/a.bin", Ct)).ShouldBe("scan"u8.ToArray());
        graph.Requests.Single(r => r.Uri.Host == "download.fake").HadToken.ShouldBeFalse("a signed address needs none, and a token sent there goes to another host");
        (await folder.ReadAsync("files/2026/12/missing.bin", Ct)).ShouldBeNull();

        graph.DownloadScheme = "http";
        (await Should.ThrowAsync<OneDriveException>(() => folder.ReadAsync("files/2026/12/a.bin", Ct))).Message.ShouldContain("not https");
    }

    [Fact]
    public async Task Delete_says_whether_the_file_was_there()
    {
        var (graph, folder) = Folder();
        graph.Put("HC360/files/2026/12/a.bin", [1]);

        (await folder.DeleteAsync("files/2026/12/a.bin", Ct)).ShouldBeTrue();
        (await folder.DeleteAsync("files/2026/12/a.bin", Ct)).ShouldBeFalse();
        graph.Files.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_changes_are_the_folders_files_page_by_page_then_those_since_the_last_look()
    {
        var (graph, folder) = Folder();
        graph.Put("HC360/files/2026/11/a.bin", [1]);
        graph.Put("HC360/files/2026/12/b.bin", [2, 2]);
        graph.Put("Other/notes.txt", [9]);
        graph.Put("HC360/files/2026/12/c.bin", [3, 3, 3]);

        var first = await folder.ChangesAsync(null, Ct);

        // The root, HC360, files, 2026, 11, 12, Other and the four files: eleven items, two a page.
        first.Files.Select(f => (f.Path, f.Size)).ShouldBe([("files/2026/11/a.bin", 1L), ("files/2026/12/b.bin", 2L), ("files/2026/12/c.bin", 3L)], "the folder's alone, over six pages");
        first.Files.ShouldAllBe(f => f.QuickXorHash != null);
        first.Unplaced.ShouldBe(0);
        graph.Requests.Count(r => r.Uri.AbsolutePath.EndsWith("/root/delta", StringComparison.Ordinal)).ShouldBe(6);

        graph.Put("HC360/files/2026/12/d.bin", [4]);
        await folder.DeleteAsync("files/2026/12/b.bin", Ct);
        var next = await folder.ChangesAsync(first.Next, Ct);
        next.Files.Select(f => f.Path).ShouldBe(["files/2026/12/d.bin"], "a deleted file is no file to fetch");

        (await Should.ThrowAsync<OneDriveException>(() => folder.ChangesAsync(next.Next with { Link = "https://attacker.example/v1.0/delta?token=1" }, Ct)))
            .Message.ShouldContain("not followed", customMessage: "a link elsewhere would take HC360's token there");
    }

    [Fact]
    public async Task Each_failure_says_whether_it_passes_by_itself_or_needs_it()
    {
        var (graph, folder) = Folder();
        async Task<OneDriveException> Put() => await Should.ThrowAsync<OneDriveException>(() => folder.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct));

        graph.Offline = true;
        var offline = await Put();
        (offline.Failure, offline.Passes).ShouldBe((OneDriveFailure.Unreachable, true));
        offline.Message.ShouldContain("could not be reached");
        graph.Offline = false;

        foreach (var (status, code, failure) in new[]
        {
            (HttpStatusCode.ServiceUnavailable, "serviceNotAvailable", OneDriveFailure.Unreachable),
            (HttpStatusCode.TooManyRequests, "activityLimitReached", OneDriveFailure.Unreachable),
            (HttpStatusCode.Forbidden, "accessDenied", OneDriveFailure.Refused),
            (HttpStatusCode.InsufficientStorage, "quotaLimitReached", OneDriveFailure.Full),
            (HttpStatusCode.NotFound, "itemNotFound", OneDriveFailure.NotFound),
        })
        {
            graph.Interfere = request => request.RequestUri!.Host == "graph.microsoft.com" ? FakeGraph.Error(status, code, "Said by Graph.") : null;
            var refused = await Put();
            refused.Failure.ShouldBe(failure, $"{(int)status} {code}");
            refused.Message.ShouldContain($"{(int)status}, {code}: Said by Graph.");
            refused.Passes.ShouldBe(failure == OneDriveFailure.Unreachable);
        }

        graph.Interfere = null;
        var (_, wrongTenant) = Folder(tenant: "another.onmicrosoft.com");
        var signIn = await Should.ThrowAsync<OneDriveException>(() => wrongTenant.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct));
        signIn.Failure.ShouldBe(OneDriveFailure.Credentials);
        signIn.Message.ShouldContain("AADSTS90002: Tenant not found.");
        signIn.Message.ShouldNotContain("Trace ID");

        var (_, noCertificate) = Folder(certificate: new MissingCertificate());
        var missing = await Should.ThrowAsync<OneDriveException>(() => noCertificate.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct));
        (missing.Failure, missing.Message).ShouldBe((OneDriveFailure.Credentials, MissingCertificate.Says));
    }

    [Fact]
    public async Task A_certificate_other_than_the_registered_one_is_refused_as_needing_it()
    {
        var registered = new FakeGraph();
        var other = new FakeGraph();
        var folder = new OneDriveFolder(FakeGraph.Options(), new GraphTokens(FakeGraph.Options(), registered.Clients(), other.Store(), new Clock(Start)), registered.Clients());

        var refused = await Should.ThrowAsync<OneDriveException>(() => folder.PutAsync("files/2026/12/a.bin", new byte[] { 1 }, Ct));

        refused.Failure.ShouldBe(OneDriveFailure.Credentials);
        refused.Message.ShouldContain("invalid_client: AADSTS700027");
    }

    [Theory]
    [InlineData(null, null, null, null, "HC360", 15, 0)]
    [InlineData("tenant.onmicrosoft.com", FakeGraph.ClientId, "AB CD EF 01 23 45 67 89 AB CD EF 01 23 45 67 89 AB CD EF 01", "b!drive", "HC360/Nana", 15, 0)]
    [InlineData("tenant.onmicrosoft.com", "not-a-guid", "ABCDEF0123456789ABCDEF0123456789ABCDEF01", "b!drive", "HC360", 15, 1)]
    [InlineData("", FakeGraph.ClientId, "ABCDEF", "", "../files", 0, 5)]
    [InlineData("tenant/evil", FakeGraph.ClientId, "ABCDEF0123456789ABCDEF0123456789ABCDEF01", "b!drive?x", "HC360//x", 121, 4)]
    public void Settings_that_cannot_work_are_named_before_hc360_starts(
        string? tenant, string? client, string? thumbprint, string? drive, string folder, int seconds, int problems)
    {
        var options = new DocumentCopyOptions
        {
            TenantId = tenant,
            ClientId = client,
            CertificateThumbprint = thumbprint,
            DriveId = drive,
            Folder = folder,
            UploadSeconds = seconds,
        };

        options.Problems().Count.ShouldBe(problems, string.Join(" | ", options.Problems()));
        options.Problems().ShouldAllBe(p => p.StartsWith("HealthCare360:DocumentCopy:", StringComparison.Ordinal));
    }

    private static (FakeGraph Graph, OneDriveFolder Folder) Folder(
        string folderName = "HC360", string tenant = FakeGraph.Tenant, Clock? clock = null, IDocumentCopyCertificate? certificate = null)
    {
        var graph = new FakeGraph();
        var options = FakeGraph.Options(folderName);
        options.Value.DocumentCopy.TenantId = tenant;
        var tokens = new GraphTokens(options, graph.Clients(), certificate ?? graph.Store(), clock ?? new Clock(Start));
        return (graph, new OneDriveFolder(options, tokens, graph.Clients()));
    }

    private sealed class MissingCertificate : IDocumentCopyCertificate
    {
        public const string Says = "HealthCare360:DocumentCopy:CertificateThumbprint names certificate AAAA, which is not in the Local Computer's Personal store of this machine.";

        public X509Certificate2 Get() => throw new InvalidOperationException(Says);
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
