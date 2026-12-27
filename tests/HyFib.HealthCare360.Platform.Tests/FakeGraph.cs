using System.Buffers.Text;
using System.Collections.Concurrent;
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
/// a time. Paths are the drive's, from its root: <c>HC360/files/2026/12/….bin</c>; a file's folders are made as it is put.
/// </summary>
/// <remarks>
/// The delta is as Microsoft Learn's "driveItem: delta" describes it, not as a test would like it: an item's
/// <c>parentReference</c> has the ID of its folder and no <c>path</c> ("won't include a value for path ... always track
/// items by id"); the first look lists the root, every folder and every file; a later one lists each item changed since,
/// with the folders above it ("the parent hierarchy of the changed items", Best practices for discovering files and
/// detecting changes at scale); a deleted item comes with its ID and no name (OneDrive for work or school omits it); only
/// the properties <c>$select</c> names are given, and the links carry it on; and a link Graph no longer takes is answered
/// 410 Gone (<see cref="ExpireDeltaLinks"/>).
/// <para>
/// It is a personal account's OneDrive too: Microsoft's endpoint for personal accounts gives a code, waits until the test
/// says it was used (<see cref="CodeUsedBy"/>), and exchanges refresh tokens; a token of that sign-in reaches the app folder
/// (<see cref="AppFolder"/>) and nothing else, and the app registration's own tokens do not reach it.
/// </para>
/// </remarks>
internal sealed class FakeGraph : HttpMessageHandler
{
    public const string Tenant = "nanahospitals.onmicrosoft.com";
    public const string ClientId = "6f0c4b8e-2d1a-4c3e-9b7f-1a2b3c4d5e6f";
    public const string DriveId = "b!testdrive";
    public const string RootId = "01ROOTOFTHETESTDRIVE0000000000000";
    public const int PageSize = 2;

    /// <summary>Where a personal account's OneDrive keeps the app registration's own folder.</summary>
    public const string AppFolder = "Apps/HC360 document copy";

    public const string UserCode = "ABCD-EFGH";

    private readonly Lock _lock = new();
    private readonly List<(string Path, bool Deleted)> _changes = [];
    private readonly HashSet<string> _folders = new(StringComparer.Ordinal);
    private readonly HashSet<string> _validTokens = [];
    private readonly List<(HttpMethod Method, Uri Uri, bool HadToken)> _requests = [];
    private int _generation;

    public FakeGraph()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=HC360 document copy (test)", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        Certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
    }

    /// <summary>The certificate registered on the app registration, with its private key, as the server holds it.</summary>
    public X509Certificate2 Certificate { get; }

    /// <summary>The drive's files by path. The server's background jobs reach it as the tests do, so it takes both at once.</summary>
    public ConcurrentDictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>Each request so far: its method, its address, and whether it carried a token.</summary>
    public IReadOnlyList<(HttpMethod Method, Uri Uri, bool HadToken)> Requests
    {
        get
        {
            lock (_lock)
            {
                return [.. _requests];
            }
        }
    }

    public int TokensIssued { get; private set; }

    /// <summary>
    /// Whose personal account used the code at Microsoft's page: null while nobody has. The subject Microsoft names it by is
    /// made of it, the same each time.
    /// </summary>
    public string? CodeUsedBy { get; set; }

    /// <summary>The error Microsoft answers the wait for the code with, in place of <c>authorization_pending</c>.</summary>
    public string? CodeError { get; set; }

    /// <summary>The permissions Microsoft says the account gave.</summary>
    public string GrantedScope { get; set; } = "openid profile email Files.ReadWrite.AppFolder";

    /// <summary>The personal account's storage in bytes, and what is left of it; null when Microsoft does not let HC360 see it.</summary>
    public (long Total, long Remaining)? Storage { get; set; } = (5L << 30, 4L << 30);

    /// <summary>The refresh tokens Microsoft takes: each it gave, the earlier ones too, until a test takes them away.</summary>
    public HashSet<string> RefreshTokens { get; } = new(StringComparer.Ordinal);

    /// <summary>Options with the copy on, to a personal account's OneDrive.</summary>
    public static IOptions<PlatformOptions> PersonalOptions() => Microsoft.Extensions.Options.Options.Create(new PlatformOptions
    {
        DocumentCopy = new DocumentCopyOptions { Account = DocumentCopyAccount.Personal, ClientId = ClientId },
    });

    /// <summary>The internet is down: nothing answers.</summary>
    public bool Offline { get; set; }

    /// <summary>An answer of the test's own, given instead of Graph's when it returns one.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage?>? Interfere { get; set; }

    /// <summary>Where Graph's redirect for a download points: https unless a test says otherwise.</summary>
    public string DownloadScheme { get; set; } = "https";

    /// <summary>A later look lists the items changed without the folders above them, as Graph does when asked to (deltaExcludeParent).</summary>
    public bool ExcludeParents { get; set; }

    /// <summary>The delta lists each item before the folders it is in: Graph promises no order.</summary>
    public bool ChildrenFirst { get; set; }

    /// <summary>Folders that are packages (OneNote notebooks): the delta gives them a <c>package</c> facet, not <c>folder</c>.</summary>
    public HashSet<string> Packages { get; } = new(StringComparer.Ordinal);

    /// <summary>Folders the app registration may not read: the delta leaves them out, and not what is in them.</summary>
    public HashSet<string> Hidden { get; } = new(StringComparer.Ordinal);

    /// <summary>How many of Graph's next answers are 429 Too Many Requests, each asking to wait <see cref="ThrottleFor"/>.</summary>
    public int Throttle { get; set; }

    public TimeSpan ThrottleFor { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Graph no longer takes the tokens it gave: the next request with one is refused (401).</summary>
    public void RevokeTokens()
    {
        lock (_lock)
        {
            _validTokens.Clear();
        }
    }

    /// <summary>
    /// Graph no longer takes the delta links it gave (kept too long, or its own state changed): each is answered 410 Gone,
    /// with a link that looks at the drive from the start.
    /// </summary>
    public void ExpireDeltaLinks()
    {
        lock (_lock)
        {
            _generation++;
        }
    }

    /// <summary>A file put on the drive by someone else, as through Graph: its folders are made as need be.</summary>
    public void Put(string path, byte[] content)
    {
        lock (_lock)
        {
            MakeFolders(path);
            Files[path] = content;
            _changes.Add((path, false));
        }
    }

    /// <summary>The ID Graph gives the item at <paramref name="path"/> (the root's for an empty path), the same for as long as it is there.</summary>
    public static string IdOf(string path) =>
        path.Length == 0 ? RootId : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..32];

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
        lock (_lock)
        {
            _requests.Add((request.Method, uri, request.Headers.Authorization is not null));
        }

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

        if (uri.Host == "graph.microsoft.com" && Throttle > 0)
        {
            Throttle--;
            var throttled = Error(HttpStatusCode.TooManyRequests, "activityLimitReached", "The request has been throttled.");
            throttled.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(ThrottleFor);
            throttled.RequestMessage = request;
            return throttled;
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

    /// <summary>Microsoft's endpoint for personal accounts: a code to sign in with, and tokens for it or for a refresh token.</summary>
    private HttpResponseMessage PersonalSignIn(string path, Dictionary<string, string> form)
    {
        lock (_lock)
        {
            if (form.GetValueOrDefault("client_id") != ClientId)
            {
                return Error(HttpStatusCode.BadRequest, "unauthorized_client", "AADSTS700016: Application was not found in the directory.\r\nTrace ID: 1", entra: true);
            }

            if (path == "/consumers/oauth2/v2.0/devicecode")
            {
                return Json(HttpStatusCode.OK, new JsonObject
                {
                    ["device_code"] = "device-code",
                    ["user_code"] = UserCode,
                    ["verification_uri"] = "https://www.microsoft.com/link",
                    ["expires_in"] = 900,
                    ["interval"] = 0,
                });
            }

            var personal = new JsonObject { ["token_type"] = "Bearer", ["expires_in"] = 3599, ["scope"] = GrantedScope };
            switch (form.GetValueOrDefault("grant_type"))
            {
                case "urn:ietf:params:oauth:grant-type:device_code" when form.GetValueOrDefault("device_code") == "device-code":
                    if (CodeError is not null || CodeUsedBy is null)
                    {
                        return Error(HttpStatusCode.BadRequest, CodeError ?? "authorization_pending", "AADSTS70016: The end user has not used the code.", entra: true);
                    }

                    var claims = new JsonObject { ["sub"] = "subject-of-" + CodeUsedBy, ["email"] = CodeUsedBy };
                    personal["id_token"] = $"{Base64Url.EncodeToString("{}"u8)}.{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(claims.ToJsonString()))}.signature";
                    break;
                case "refresh_token" when RefreshTokens.Contains(form.GetValueOrDefault("refresh_token") ?? string.Empty):
                    break;
                default:
                    return Error(HttpStatusCode.BadRequest, "invalid_grant", "AADSTS70000: The user could not be authenticated or the grant is expired.\r\nTrace ID: 1", entra: true);
            }

            var token = $"personal-{++TokensIssued}";
            _validTokens.Add(token);
            RefreshTokens.Add($"refresh-{TokensIssued}");
            personal["access_token"] = token;
            personal["refresh_token"] = $"refresh-{TokensIssued}";
            return Json(HttpStatusCode.OK, personal);
        }
    }

    private static async Task<Dictionary<string, string>> FormAsync(HttpRequestMessage request, CancellationToken ct) =>
        (await request.Content!.ReadAsStringAsync(ct)).Split('&')
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));

    private async Task<HttpResponseMessage> SignInAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri!.AbsolutePath.StartsWith("/consumers/", StringComparison.Ordinal))
        {
            return PersonalSignIn(request.RequestUri.AbsolutePath, await FormAsync(request, ct));
        }

        if (request.RequestUri!.AbsolutePath != $"/{Tenant}/oauth2/v2.0/token")
        {
            return Error(HttpStatusCode.BadRequest, "invalid_request", "AADSTS90002: Tenant not found.", entra: true);
        }

        var form = await FormAsync(request, ct);
        if (form.GetValueOrDefault("grant_type") != "client_credentials" || form.GetValueOrDefault("client_id") != ClientId
            || form.GetValueOrDefault("scope") != "https://graph.microsoft.com/.default"
            || form.GetValueOrDefault("client_assertion_type") != "urn:ietf:params:oauth:client-assertion-type:jwt-bearer"
            || !AssertionHolds(form.GetValueOrDefault("client_assertion"), request.RequestUri!.ToString()))
        {
            return Error(HttpStatusCode.Unauthorized, "invalid_client",
                "AADSTS700027: The certificate with identifier used to sign the client assertion is not registered on application.\r\nTrace ID: 1", entra: true);
        }

        lock (_lock)
        {
            var token = $"token-{++TokensIssued}";
            _validTokens.Add(token);
            return Json(HttpStatusCode.OK, new JsonObject { ["token_type"] = "Bearer", ["expires_in"] = 3599, ["access_token"] = token });
        }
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
        bool tokenHolds;
        var personal = false;
        lock (_lock)
        {
            tokenHolds = request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } token } && _validTokens.Contains(token);
            personal = request.Headers.Authorization?.Parameter?.StartsWith("personal-", StringComparison.Ordinal) == true;
        }

        if (!tokenHolds)
        {
            return Error(HttpStatusCode.Unauthorized, "InvalidAuthenticationToken", "Access token has expired or is not yet valid.");
        }

        var raw = request.RequestUri!.AbsolutePath;
        var drive = $"/v1.0/drives/{Uri.EscapeDataString(DriveId)}/";
        const string AppRoot = "/v1.0/me/drive/special/approot:/";
        if (personal && raw == "/v1.0/me/drive" && request.Method == HttpMethod.Get && Storage is { } storage)
        {
            return Json(HttpStatusCode.OK, new JsonObject
            {
                ["quota"] = new JsonObject { ["total"] = storage.Total, ["remaining"] = storage.Remaining, ["state"] = "normal" },
            });
        }

        if (personal != raw.StartsWith(AppRoot, StringComparison.Ordinal))
        {
            // A personal sign-in reaches its app folder alone; the app registration itself is nobody's "me".
            return Error(HttpStatusCode.Forbidden, "accessDenied", "Access denied");
        }

        if (personal)
        {
            raw = $"{drive}root:/{string.Join('/', AppFolder.Split('/').Select(Uri.EscapeDataString))}/{raw[AppRoot.Length..]}";
        }

        if (!raw.StartsWith(drive, StringComparison.Ordinal))
        {
            return Error(HttpStatusCode.NotFound, "itemNotFound", "The resource could not be found.");
        }

        var rest = raw[drive.Length..];
        var select = Selected(request.RequestUri!);
        if (rest == "root/delta" && request.Method == HttpMethod.Get)
        {
            lock (_lock)
            {
                return Delta(request.RequestUri!, select);
            }
        }

        if (rest == "root" && request.Method == HttpMethod.Get)
        {
            lock (_lock)
            {
                return Json(HttpStatusCode.OK, Only(RootItem(), select));
            }
        }

        if (!rest.StartsWith("root:/", StringComparison.Ordinal))
        {
            return Error(HttpStatusCode.BadRequest, "invalidRequest", "Invalid request.");
        }

        if (rest.EndsWith(":/children", StringComparison.Ordinal) && request.Method == HttpMethod.Get)
        {
            var folder = string.Join('/', rest["root:/".Length..^":/children".Length].Split('/').Select(Uri.UnescapeDataString));
            lock (_lock)
            {
                bool Inside(string k) => k.StartsWith(folder + "/", StringComparison.Ordinal) && !k[(folder.Length + 1)..].Contains('/');
                var children = _folders.Where(Inside).Order(StringComparer.Ordinal).Select(k => (JsonNode)Only(FolderItem(k), select))
                    .Concat(Files.Keys.Where(Inside).Order(StringComparer.Ordinal).Select(k => (JsonNode)Only(FileItem(k, inDelta: false), select))).ToArray();
                return !_folders.Contains(folder)
                    ? Error(HttpStatusCode.NotFound, "itemNotFound", "The resource could not be found.")
                    : Json(HttpStatusCode.OK, new JsonObject { ["value"] = new JsonArray(children) });
            }
        }

        var content = rest.EndsWith(":/content", StringComparison.Ordinal);
        var escaped = content ? rest["root:/".Length..^":/content".Length] : rest["root:/".Length..].TrimEnd(':');
        var path = string.Join('/', escaped.Split('/').Select(Uri.UnescapeDataString));
        if (content && request.Method == HttpMethod.Put)
        {
            Put(path, await request.Content!.ReadAsByteArrayAsync(ct));
            lock (_lock)
            {
                return Json(HttpStatusCode.Created, FileItem(path, inDelta: false));
            }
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
            lock (_lock)
            {
                Files.TryRemove(path, out _);
                _changes.Add((path, true));
            }

            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        lock (_lock)
        {
            return Json(HttpStatusCode.OK, Only(FileItem(path, inDelta: false), select));
        }
    }

    /// <summary>
    /// The drive's delta from the link's token (the whole drive without one), a page of <see cref="PageSize"/> items at a
    /// time; 410 Gone for a link of before <see cref="ExpireDeltaLinks"/>.
    /// </summary>
    private HttpResponseMessage Delta(Uri uri, string[]? select)
    {
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var baseUrl = $"https://graph.microsoft.com/v1.0/drives/{Uri.EscapeDataString(DriveId)}/root/delta";
        var keep = select is null ? string.Empty : "$select=" + string.Join(',', select) + "&";
        int? since = null;
        if (query["token"] is { } token)
        {
            var parts = token.Split('-');
            if (int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture) != _generation)
            {
                var gone = Json(HttpStatusCode.Gone, new JsonObject
                {
                    ["error"] = new JsonObject
                    {
                        ["code"] = "resyncRequired",
                        ["message"] = "Resync required. Replace any local items with the server's version (including deletes) if you're sure that the service was " +
                                      "up to date with your local changes when you last sync'd. Upload any local changes that the server doesn't know about.",
                        ["innerError"] = new JsonObject { ["code"] = "resyncChangesApplyDifferences" },
                    },
                });
                gone.Headers.Location = new Uri($"{baseUrl}?{keep}".TrimEnd('?', '&'));
                return gone;
            }

            since = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
        }

        var skip = int.Parse(query["skip"] ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        var items = since is { } from ? ChangedSince(from) : Everything();
        if (ChildrenFirst)
        {
            items.Reverse();
        }

        var body = new JsonObject { ["value"] = new JsonArray([.. items.Skip(skip).Take(PageSize).Select(i => (JsonNode)Only(i, select))]) };
        var tokenPart = query["token"] is { } given ? $"token={given}&" : string.Empty;
        if (skip + PageSize < items.Count)
        {
            body["@odata.nextLink"] = $"{baseUrl}?{keep}{tokenPart}skip={skip + PageSize}";
        }
        else
        {
            body["@odata.deltaLink"] = $"{baseUrl}?{keep}token={_generation}-{_changes.Count}";
        }

        return Json(HttpStatusCode.OK, body);
    }

    /// <summary>The first look: the root, every folder and every file.</summary>
    private List<JsonObject> Everything() =>
    [
        RootItem(),
        .. _folders.Where(f => !Hidden.Contains(f)).Order(StringComparer.Ordinal).Select(FolderItem),
        .. Files.Keys.Order(StringComparer.Ordinal).Select(path => FileItem(path, inDelta: true)),
    ];

    /// <summary>Each item changed since <paramref name="since"/>, in its latest state, after the folders above it unless <see cref="ExcludeParents"/>.</summary>
    private List<JsonObject> ChangedSince(int since)
    {
        var items = new List<JsonObject>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in _changes.Skip(since).Select(c => c.Path).Distinct(StringComparer.Ordinal).ToList())
        {
            if (!ExcludeParents)
            {
                foreach (var folder in FoldersAbove(path))
                {
                    if (listed.Add(folder))
                    {
                        items.Add(folder.Length == 0 ? RootItem() : FolderItem(folder));
                    }
                }
            }

            if (listed.Add(path))
            {
                items.Add(_folders.Contains(path) ? FolderItem(path) : Files.ContainsKey(path) ? FileItem(path, inDelta: true) : DeletedItem(path));
            }
        }

        return items;
    }

    /// <summary>The folders above <paramref name="path"/>, the root (empty) first.</summary>
    private static IEnumerable<string> FoldersAbove(string path)
    {
        yield return string.Empty;
        for (var slash = path.IndexOf('/', StringComparison.Ordinal); slash > 0; slash = path.IndexOf('/', slash + 1))
        {
            yield return path[..slash];
        }
    }

    private void MakeFolders(string path)
    {
        var slash = path.LastIndexOf('/');
        if (slash <= 0 || _folders.Contains(path[..slash]))
        {
            return;
        }

        MakeFolders(path[..slash]);
        _folders.Add(path[..slash]);
        _changes.Add((path[..slash], false));
    }

    private static JsonObject RootItem() => new()
    {
        ["id"] = RootId,
        ["name"] = "root",
        ["folder"] = new JsonObject { ["childCount"] = 1 },
        ["root"] = new JsonObject(),
        ["parentReference"] = new JsonObject { ["driveType"] = "business", ["driveId"] = DriveId },
    };

    private JsonObject FolderItem(string path)
    {
        var (folder, name) = Split(path);
        var item = new JsonObject
        {
            ["id"] = IdOf(path),
            ["name"] = name,
            ["parentReference"] = new JsonObject { ["driveType"] = "business", ["driveId"] = DriveId, ["id"] = IdOf(folder) },
        };
        item[Packages.Contains(path) ? "package" : "folder"] = Packages.Contains(path) ? new JsonObject { ["type"] = "oneNote" } : new JsonObject { ["childCount"] = 1 };
        return item;
    }

    /// <summary>A file as Graph gives it: in the delta, its folder by ID alone; elsewhere by its path too.</summary>
    private JsonObject FileItem(string path, bool inDelta)
    {
        var (folder, name) = Split(path);
        var parent = new JsonObject { ["driveType"] = "business", ["driveId"] = DriveId, ["id"] = IdOf(folder) };
        if (!inDelta)
        {
            parent["path"] = $"/drives/{DriveId}/root:" + (folder.Length > 0 ? "/" + string.Join('/', folder.Split('/').Select(Uri.EscapeDataString)) : string.Empty);
        }

        var bytes = Files[path];
        return new JsonObject
        {
            ["id"] = IdOf(path),
            ["name"] = name,
            ["size"] = bytes.LongLength,
            ["file"] = new JsonObject { ["hashes"] = new JsonObject { ["quickXorHash"] = QuickXorHash.Of(bytes) } },
            ["parentReference"] = parent,
        };
    }

    /// <summary>A deleted item as OneDrive for work or school gives it in the delta: its ID, its folder's, and no name.</summary>
    private static JsonObject DeletedItem(string path) => new()
    {
        ["id"] = IdOf(path),
        ["deleted"] = new JsonObject { ["state"] = "deleted" },
        ["parentReference"] = new JsonObject { ["driveType"] = "business", ["driveId"] = DriveId, ["id"] = IdOf(Split(path).Folder) },
    };

    private static (string Folder, string Name) Split(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? (string.Empty, path) : (path[..slash], path[(slash + 1)..]);
    }

    /// <summary>The properties <c>$select</c> names, or null when it names none (all are given).</summary>
    private static string[]? Selected(Uri uri) =>
        System.Web.HttpUtility.ParseQueryString(uri.Query)["$select"]?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The item with only the properties <paramref name="select"/> names, as Graph gives it.</summary>
    private static JsonObject Only(JsonObject item, string[]? select) =>
        select is null
            ? item
            : new JsonObject(item.Where(p => select.Contains(p.Key, StringComparer.OrdinalIgnoreCase)).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())));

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
