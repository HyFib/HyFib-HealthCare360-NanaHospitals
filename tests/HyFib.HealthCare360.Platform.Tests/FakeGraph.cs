using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// A Microsoft Entra ID and Microsoft Graph of the tests' own: one tenant, one app registration whose certificate it
/// checks each sign-in against, and one drive whose files are held in memory, with Graph's answers: an item with its
/// QuickXorHash, a redirect to a download address that needs no token, Graph's errors, and the drive's delta, a page at
/// a time. Paths are the drive's, from its root: <c>HC360/files/2026/12/….bin</c>.
/// </summary>
internal sealed class FakeGraph : HttpMessageHandler
{
    public const string Tenant = "nanahospitals.onmicrosoft.com";
    public const string ClientId = "6f0c4b8e-2d1a-4c3e-9b7f-1a2b3c4d5e6f";
    public const string DriveId = "b!testdrive";
    public const int PageSize = 2;

    private readonly List<(string Path, bool Deleted)> _changes = [];
    private readonly HashSet<string> _validTokens = [];

    public FakeGraph()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=HC360 document copy (test)", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        Certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
    }

    /// <summary>The certificate registered on the app registration, with its private key, as the server holds it.</summary>
    public X509Certificate2 Certificate { get; }

    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>Each request: its method, its address, and whether it carried a token.</summary>
    public List<(HttpMethod Method, Uri Uri, bool HadToken)> Requests { get; } = [];

    public int TokensIssued { get; private set; }

    /// <summary>The internet is down: nothing answers.</summary>
    public bool Offline { get; set; }

    /// <summary>An answer of the test's own, given instead of Graph's when it returns one.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?>? Interfere { get; set; }

    /// <summary>Where Graph's redirect for a download points: https unless a test says otherwise.</summary>
    public string DownloadScheme { get; set; } = "https";

    /// <summary>Graph no longer takes the tokens it gave: the next request with one is refused (401).</summary>
    public void RevokeTokens() => _validTokens.Clear();

    /// <summary>A file put on the drive by someone else, as through Graph.</summary>
    public void Put(string path, byte[] content)
    {
        Files[path] = content;
        _changes.Add((path, false));
    }

    /// <summary>Options with the copy on, to this tenant, app and drive.</summary>
    public static IOptions<PlatformOptions> Options(string folder = "HC360") => Microsoft.Extensions.Options.Options.Create(new PlatformOptions
    {
        DocumentCopy = new DocumentCopyOptions
        {
            TenantId = Tenant,
            ClientId = ClientId,
            CertificateThumbprint = new string('A', 40),
            DriveId = DriveId,
            Folder = folder,
        },
    });

    /// <summary>The certificate as the server's store gives it.</summary>
    public IDocumentCopyCertificate Store() => new CertificateInStore(Certificate);

    /// <summary>How long Graph takes to answer a put: a slow line, or a busy Graph.</summary>
    public TimeSpan PutDelay { get; set; }

    /// <summary>Clients that send to this Graph, whatever their name.</summary>
    public IHttpClientFactory Clients() => new Factory(this);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        Requests.Add((request.Method, uri, request.Headers.Authorization is not null));
        if (Offline)
        {
            throw new HttpRequestException("No such host is known. (graph.microsoft.com:443)");
        }

        if (PutDelay > TimeSpan.Zero && request.Method == HttpMethod.Put && uri.Host == "graph.microsoft.com")
        {
            await Task.Delay(PutDelay, cancellationToken);
        }

        if (Interfere?.Invoke(request) is { } forced)
        {
            forced.RequestMessage = request;
            return forced;
        }

        var response = uri.Host switch
        {
            "login.microsoftonline.com" => await SignInAsync(request, cancellationToken),
            "download.fake" => Download(request),
            "graph.microsoft.com" => await GraphAsync(request, cancellationToken),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        response.RequestMessage = request;
        return response;
    }

    private async Task<HttpResponseMessage> SignInAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri!.AbsolutePath != $"/{Tenant}/oauth2/v2.0/token")
        {
            return Error(HttpStatusCode.BadRequest, "invalid_request", "AADSTS90002: Tenant not found.", entra: true);
        }

        var form = (await request.Content!.ReadAsStringAsync(ct)).Split('&')
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));
        if (form.GetValueOrDefault("grant_type") != "client_credentials" || form.GetValueOrDefault("client_id") != ClientId
            || form.GetValueOrDefault("scope") != "https://graph.microsoft.com/.default"
            || form.GetValueOrDefault("client_assertion_type") != "urn:ietf:params:oauth:client-assertion-type:jwt-bearer"
            || !AssertionHolds(form.GetValueOrDefault("client_assertion"), request.RequestUri!.ToString()))
        {
            return Error(HttpStatusCode.Unauthorized, "invalid_client",
                "AADSTS700027: The certificate with identifier used to sign the client assertion is not registered on application.\r\nTrace ID: 1", entra: true);
        }

        var token = $"token-{++TokensIssued}";
        _validTokens.Add(token);
        return Json(HttpStatusCode.OK, new JsonObject { ["token_type"] = "Bearer", ["expires_in"] = 3599, ["access_token"] = token });
    }

    /// <summary>Signed with the registered certificate's key, for this tenant's token endpoint and this app.</summary>
    private bool AssertionHolds(string? assertion, string endpoint)
    {
        var parts = assertion?.Split('.');
        if (parts is not { Length: 3 })
        {
            return false;
        }

        var header = JsonNode.Parse(Base64Url.DecodeFromChars(parts[0]))!;
        var claims = JsonNode.Parse(Base64Url.DecodeFromChars(parts[1]))!;
        using var key = Certificate.GetRSAPublicKey()!;
        return header["alg"]?.GetValue<string>() == "PS256"
            && header["x5t#S256"]?.GetValue<string>() == Base64Url.EncodeToString(SHA256.HashData(Certificate.RawData))
            && claims["aud"]?.GetValue<string>() == endpoint
            && claims["iss"]?.GetValue<string>() == ClientId && claims["sub"]?.GetValue<string>() == ClientId
            && key.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
    }

    private HttpResponseMessage Download(HttpRequestMessage request)
    {
        if (request.Headers.Authorization is not null)
        {
            // Graph's download addresses are signed: a token sent there is one leaked to another host.
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath.TrimStart('/'));
        return Files.TryGetValue(path, out var bytes)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
            : new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private async Task<HttpResponseMessage> GraphAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: { } token } || !_validTokens.Contains(token))
        {
            return Error(HttpStatusCode.Unauthorized, "InvalidAuthenticationToken", "Access token has expired or is not yet valid.");
        }

        var raw = request.RequestUri!.AbsolutePath;
        var drive = $"/v1.0/drives/{Uri.EscapeDataString(DriveId)}/";
        if (!raw.StartsWith(drive, StringComparison.Ordinal))
        {
            return Error(HttpStatusCode.NotFound, "itemNotFound", "The resource could not be found.");
        }

        var rest = raw[drive.Length..];
        if (rest == "root/delta" && request.Method == HttpMethod.Get)
        {
            return Delta(request.RequestUri!);
        }

        if (!rest.StartsWith("root:/", StringComparison.Ordinal))
        {
            return Error(HttpStatusCode.BadRequest, "invalidRequest", "Invalid request.");
        }

        if (rest.EndsWith(":/children", StringComparison.Ordinal) && request.Method == HttpMethod.Get)
        {
            var folder = string.Join('/', rest["root:/".Length..^":/children".Length].Split('/').Select(Uri.UnescapeDataString));
            var children = Files.Keys.Where(k => k.StartsWith(folder + "/", StringComparison.Ordinal) && !k[(folder.Length + 1)..].Contains('/'))
                .Order(StringComparer.Ordinal).Select(k => (JsonNode)Item(k)).ToArray();
            return children.Length == 0 && !Files.Keys.Any(k => k.StartsWith(folder + "/", StringComparison.Ordinal))
                ? Error(HttpStatusCode.NotFound, "itemNotFound", "The resource could not be found.")
                : Json(HttpStatusCode.OK, new JsonObject { ["value"] = new JsonArray(children) });
        }

        var content = rest.EndsWith(":/content", StringComparison.Ordinal);
        var escaped = content ? rest["root:/".Length..^":/content".Length] : rest["root:/".Length..].TrimEnd(':');
        var path = string.Join('/', escaped.Split('/').Select(Uri.UnescapeDataString));
        if (content && request.Method == HttpMethod.Put)
        {
            Put(path, await request.Content!.ReadAsByteArrayAsync(ct));
            return Json(HttpStatusCode.Created, Item(path));
        }

        if (!Files.ContainsKey(path))
        {
            return Error(HttpStatusCode.NotFound, "itemNotFound", "The resource could not be found.");
        }

        if (content && request.Method == HttpMethod.Get)
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri($"{DownloadScheme}://download.fake/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}?tempauth=signed");
            return redirect;
        }

        if (request.Method == HttpMethod.Delete)
        {
            Files.Remove(path);
            _changes.Add((path, true));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        return Json(HttpStatusCode.OK, Item(path));
    }

    /// <summary>The changes since the link's token, a page of <see cref="PageSize"/> at a time, as Graph pages them.</summary>
    private HttpResponseMessage Delta(Uri uri)
    {
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var since = int.Parse(query["token"] ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        var skip = int.Parse(query["skip"] ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        var latest = _changes.Skip(since).Select(c => c.Path).Distinct().ToList();
        var page = new JsonArray();
        foreach (var path in latest.Skip(skip).Take(PageSize))
        {
            page.Add(Files.ContainsKey(path)
                ? Item(path)
                : new JsonObject { ["name"] = path.Split('/')[^1], ["deleted"] = new JsonObject { ["state"] = "deleted" }, ["parentReference"] = new JsonObject() });
        }

        var body = new JsonObject { ["value"] = page };
        var baseUrl = $"https://graph.microsoft.com/v1.0/drives/{Uri.EscapeDataString(DriveId)}/root/delta";
        if (skip + PageSize < latest.Count)
        {
            body["@odata.nextLink"] = $"{baseUrl}?token={since}&skip={skip + PageSize}";
        }
        else
        {
            body["@odata.deltaLink"] = $"{baseUrl}?token={_changes.Count}";
        }

        return Json(HttpStatusCode.OK, body);
    }

    private JsonObject Item(string path)
    {
        var slash = path.LastIndexOf('/');
        var folder = slash < 0 ? string.Empty : path[..slash];
        return new JsonObject
        {
            ["id"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..16],
            ["name"] = path[(slash + 1)..],
            ["size"] = Files[path].LongLength,
            ["file"] = new JsonObject { ["hashes"] = new JsonObject { ["quickXorHash"] = QuickXorHash.Of(Files[path]) } },
            ["parentReference"] = new JsonObject { ["driveId"] = DriveId, ["path"] = $"/drives/{DriveId}/root:" + (folder.Length > 0 ? "/" + folder : string.Empty) },
        };
    }

    public static HttpResponseMessage Error(HttpStatusCode status, string code, string message, bool entra = false) =>
        Json(status, entra
            ? new JsonObject { ["error"] = code, ["error_description"] = message }
            : new JsonObject { ["error"] = new JsonObject { ["code"] = code, ["message"] = message } });

    private static HttpResponseMessage Json(HttpStatusCode status, JsonNode body) =>
        new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

    private sealed class CertificateInStore(X509Certificate2 certificate) : IDocumentCopyCertificate
    {
        public X509Certificate2 Get() => certificate;
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
