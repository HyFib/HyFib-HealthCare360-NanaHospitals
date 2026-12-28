using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>Why the OneDrive folder could not be used: whether it passes by itself, or needs IT.</summary>
public enum OneDriveFailure
{
    /// <summary>The internet, Microsoft Entra ID or Microsoft Graph cannot be reached, or are busy: it passes.</summary>
    Unreachable,

    /// <summary>HC360 cannot sign in: the certificate, the app registration or the tenant is not right.</summary>
    Credentials,

    /// <summary>Signed in, but refused: the app registration has not been given the folder.</summary>
    Refused,

    /// <summary>The drive or the item is not there.</summary>
    NotFound,

    /// <summary>The OneDrive is full.</summary>
    Full,

    /// <summary>Anything else Microsoft Graph refused.</summary>
    Other,
}

/// <summary>Something the OneDrive folder could not do, and why (<see cref="Failure"/>).</summary>
public sealed class OneDriveException(OneDriveFailure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public OneDriveFailure Failure { get; } = failure;

    /// <summary>Microsoft Graph asked HC360 to slow down (429, or 503 with a time to wait): OneDrive answers, so no outage.</summary>
    public bool Throttled { get; init; }

    /// <summary>It passes by itself: try again later.</summary>
    public bool Passes => Failure is OneDriveFailure.Unreachable;
}

/// <summary>A file in the folder, as Microsoft Graph gives it: its path in the folder, its size and its QuickXorHash.</summary>
public sealed record OneDriveFile(string Path, long Size, string? QuickXorHash);

/// <summary>A folder of the drive as Graph's delta last gave it: its name, and the ID of the folder it is in.</summary>
public sealed record OneDriveFolderEntry(string Name, string ParentId);

/// <summary>
/// Where Graph's delta of the drive was left (<see cref="OneDriveFolder.ChangesAsync"/>): the link to look from next time,
/// the ID of the drive's root, and the drive's folders as at that link, by ID. The delta gives no item's path, only the ID
/// of the folder it is in, and a folder renamed or moved comes without what is in it, so a file is placed through these.
/// </summary>
public sealed record OneDriveDelta(string Link, string RootId, IReadOnlyDictionary<string, OneDriveFolderEntry> Folders);

/// <summary>
/// The files added or changed in the folder since the last look, where to look from next time, and how many changed files
/// of the drive could not be placed, as a folder above them is not among those known: any of them may be the folder's.
/// </summary>
public sealed record OneDriveChanges(IReadOnlyList<OneDriveFile> Files, OneDriveDelta Next, int Unplaced);

/// <summary>
/// The document copy's folder in OneDrive (<see cref="DocumentCopyOptions"/>), through Microsoft Graph: put a file, read
/// one, delete one, and list what changed. Paths are within the folder, separated by <c>/</c>. In OneDrive for work or
/// school the folder is at the top of the drive named; in a personal account's it is in HC360's own app folder
/// (<c>Apps/&lt;the app registration's name&gt;</c>), the one place HC360's permission there reaches.
/// Nothing is retried here: the document copy decides what to try again and when.
/// </summary>
internal sealed class OneDriveFolder(IOptions<PlatformOptions> options, IGraphTokens tokens, IHttpClientFactory httpClients)
{
    public const string HttpClientName = "hc360-onedrive";

    /// <summary>How long one request may take: a 25 MB document over a slow line.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(5);

    /// <summary>What the delta gives of each item: enough to place it by its folder's ID, and to tell a file from a folder.</summary>
    private const string DeltaSelect = "id,name,size,file,folder,package,parentReference,deleted";

    /// <summary>
    /// How long a request asked to wait (429 Too Many Requests, 503 with <c>Retry-After</c>) is waited for before it is sent
    /// again, at most, and how many times: Graph asks it, and pages of the delta already read are not read again.
    /// </summary>
    internal static readonly TimeSpan LongestThrottleWait = TimeSpan.FromSeconds(10);

    private const int ThrottledTries = 3;

    /// <summary>
    /// In place of Graph's link and root ID, for a personal account's folder: its changes are read by listing it whole
    /// (<see cref="ListWholeAsync"/>), as Microsoft documents no delta for an app folder's permission.
    /// </summary>
    internal const string ListedWhole = "listed-whole";

    /// <summary>Deeper than any OneDrive path (400 characters): a chain of folders longer than this goes round in a loop.</summary>
    private const int MaxDepth = 200;

    /// <summary>The drive and folder <see cref="At"/> gave; null for the document copy's own.</summary>
    private (string DriveId, string Folder)? _at;

    public bool Enabled => options.Value.DocumentCopy.Enabled;

    /// <summary>The folder is in a personal account's OneDrive, in HC360's app folder there.</summary>
    private bool Personal => _at is null && options.Value.DocumentCopy.IsPersonal;

    /// <summary>The drive asked about: the document copy's (<see cref="DocumentCopyOptions.DriveId"/>), or the one <see cref="At"/> gave.</summary>
    private string DriveId => _at?.DriveId ?? options.Value.DocumentCopy.DriveId!;

    /// <summary>The folder paths are within: the document copy's (<see cref="DocumentCopyOptions.Folder"/>), or the one <see cref="At"/> gave.</summary>
    private string Folder => _at?.Folder ?? options.Value.DocumentCopy.Folder;

    /// <summary>
    /// The same app registration's view of another folder, on <paramref name="driveId"/>: the backups' synced folder in
    /// OneDrive, which the backups' cloud check asks about (<see cref="Jobs.BackupCloudCheck"/>).
    /// </summary>
    public OneDriveFolder At(string driveId, string folder) => new(options, tokens, httpClients) { _at = (driveId, folder) };

    /// <summary>Puts <paramref name="content"/> at <paramref name="path"/>, replacing a file there; what Graph then holds.</summary>
    public async Task<OneDriveFile> PutAsync(string path, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        using var response = await SendAsync(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Put, ItemUrl(path, ":/content"))
            {
                Content = new ReadOnlyMemoryContent(content),
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            return request;
        }, ct);
        await ThrowUnlessOkAsync(response, path, ct);
        return File(await ReadJsonAsync(response, ct), path);
    }

    /// <summary>What Graph holds at <paramref name="path"/>, or null when nothing is there.</summary>
    public async Task<OneDriveFile?> GetAsync(string path, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, ItemUrl(path, ":?$select=name,size,file,parentReference")), ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await ThrowUnlessOkAsync(response, path, ct);
        return File(await ReadJsonAsync(response, ct), path);
    }

    /// <summary>
    /// The bytes at <paramref name="path"/>, or null when nothing is there. Graph answers with a redirect to a download
    /// address that needs no sign-in: it is followed over https alone, without HC360's token.
    /// </summary>
    public async Task<byte[]?> ReadAsync(string path, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, ItemUrl(path, ":/content")), ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (response.StatusCode is HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect && response.Headers.Location is { } location)
        {
            var target = location.IsAbsoluteUri ? location : new Uri(response.RequestMessage!.RequestUri!, location);
            if (target.Scheme != Uri.UriSchemeHttps)
            {
                throw new OneDriveException(OneDriveFailure.Other, $"Microsoft Graph sent the download of {path} to {target.Scheme}, not https: it is not followed.");
            }

            using var download = await RawSendAsync(new HttpRequestMessage(HttpMethod.Get, target), ct);
            await ThrowUnlessOkAsync(download, path, ct);
            return await ReadBytesAsync(download, ct);
        }

        await ThrowUnlessOkAsync(response, path, ct);
        return await ReadBytesAsync(response, ct);
    }

    /// <summary>The files directly in the folder at <paramref name="path"/>, page by page; none when it is not there.</summary>
    public async Task<IReadOnlyList<OneDriveFile>> ListAsync(string path, CancellationToken ct) =>
        (await ChildrenAsync(path, "name,size,file", ct)).Files;

    /// <summary>
    /// Every file in the folder and in the folders inside it: how a personal account's folder is read, in place of Graph's
    /// delta. A shortcut to someone else's folder is not followed: HC360 puts none there.
    /// </summary>
    private async Task<OneDriveChanges> ListWholeAsync(CancellationToken ct)
    {
        var files = new List<OneDriveFile>();
        var toList = new Stack<string>([string.Empty]);
        while (toList.TryPop(out var at))
        {
            var (here, inside) = await ChildrenAsync(at, "name,size,file,folder,remoteItem", ct);
            files.AddRange(here);
            foreach (var folder in inside)
            {
                toList.Push(folder);
            }
        }

        files.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return new OneDriveChanges(files, new OneDriveDelta(ListedWhole, ListedWhole, new Dictionary<string, OneDriveFolderEntry>()), 0);
    }

    /// <summary>What is directly in the folder at <paramref name="path"/>, page by page: its files, and the paths of its folders.</summary>
    private async Task<(IReadOnlyList<OneDriveFile> Files, IReadOnlyList<string> Folders)> ChildrenAsync(string path, string select, CancellationToken ct)
    {
        var copy = options.Value.DocumentCopy;
        var files = new List<OneDriveFile>();
        var folders = new List<string>();
        var next = ItemUrl(path, $":/children?$select={select}");
        while (next is not null)
        {
            var url = next;
            if (!IsGraphUrl(copy, url))
            {
                throw new OneDriveException(OneDriveFailure.Other, $"Microsoft Graph gave a next page outside {new Uri(Graph(copy)).Host}: it is not followed.");
            }

            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return (files, folders);
            }

            await ThrowUnlessOkAsync(response, path, ct);
            var page = await ReadJsonAsync(response, ct);
            foreach (var item in page["value"] as JsonArray ?? [])
            {
                if (item is not JsonObject { } child || child["remoteItem"] is not null || Text(child["name"]) is not { Length: > 0 } name)
                {
                    continue;
                }

                var childPath = $"{path.TrimEnd('/')}/{name}".TrimStart('/');
                if (child["file"] is not null)
                {
                    files.Add(File(child, childPath));
                }
                else if (child["folder"] is not null)
                {
                    folders.Add(childPath);
                }
            }

            next = Text(page["@odata.nextLink"]);
        }

        return (files, folders);
    }

    /// <summary>Deletes the file at <paramref name="path"/>: true when it was there, false when it was not.</summary>
    public async Task<bool> DeleteAsync(string path, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, ItemUrl(path, ":")), ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        await ThrowUnlessOkAsync(response, path, ct);
        return true;
    }

    /// <summary>
    /// The storage of the personal account the folder is in. Microsoft lists more than HC360's own folder's permission for
    /// this question, and answers it with that permission all the same: HC360 asks for no more, and does without an answer.
    /// </summary>
    public async Task<OneDriveSpace> SpaceAsync(CancellationToken ct)
    {
        const string What = "the OneDrive's storage";
        using var response = await SendAsync(
            () => new HttpRequestMessage(HttpMethod.Get, $"{Graph(options.Value.DocumentCopy)}/me/drive?$select=quota"), ct);
        await ThrowUnlessOkAsync(response, What, ct);
        var quota = (await ReadJsonAsync(response, ct))["quota"] as JsonObject;
        return Number(quota?["total"]) is { } total and > 0 && Number(quota?["remaining"]) is { } remaining
            ? new OneDriveSpace(total, remaining)
            : throw new OneDriveException(OneDriveFailure.Other, $"Microsoft Graph did not give {What}.");
    }

    /// <summary>
    /// The files in the folder added or changed since <paramref name="from"/> (all of them, with none), and where to look
    /// from next time: Graph's delta of the drive, which it gives for the whole drive alone, page by page, kept to the
    /// folder here. Graph's delta gives an item's folder by its ID alone, never its path ("The parentReference property on
    /// items won't include a value for path ... When using delta you should always track items by id": Microsoft Learn,
    /// driveItem: delta), so the drive's folders are kept, by ID, with the link, and each file is placed through them once
    /// every page is read. When Graph no longer takes the link (410 Gone: kept too long, or Graph's own state changed), the
    /// drive is looked at whole again, as Graph asks. A personal account's folder is listed whole each time.
    /// </summary>
    public async Task<OneDriveChanges> ChangesAsync(OneDriveDelta? from, CancellationToken ct)
    {
        if (Personal)
        {
            return await ListWholeAsync(ct);
        }

        if (from?.Link == ListedWhole)
        {
            // Left by a personal account's folder, before the hospital's own OneDrive was set up in its place.
            from = null;
        }

        if (from is not null && await ReadChangesAsync(from, ct) is { } changes)
        {
            return changes;
        }

        return await ReadChangesAsync(null, ct)
            ?? throw new OneDriveException(OneDriveFailure.Other, "Microsoft Graph refused to list the drive's changes from the start (410 Gone).");
    }

    /// <summary>The changes since <paramref name="from"/>, or the whole drive; null when Graph no longer takes the link (410 Gone).</summary>
    private async Task<OneDriveChanges?> ReadChangesAsync(OneDriveDelta? from, CancellationToken ct)
    {
        var copy = options.Value.DocumentCopy;
        var rootId = from?.RootId ?? await RootIdAsync(ct);
        var folders = from is null
            ? new Dictionary<string, OneDriveFolderEntry>(StringComparer.Ordinal)
            : new Dictionary<string, OneDriveFolderEntry>(from.Folders, StringComparer.Ordinal);
        var files = new Dictionary<string, DeltaFile>(StringComparer.Ordinal);
        var unreadable = 0;
        var next = from?.Link ?? $"{Graph(copy)}/drives/{Uri.EscapeDataString(DriveId)}/root/delta?$select={DeltaSelect}";
        while (true)
        {
            var url = next;
            if (!IsGraphUrl(copy, url))
            {
                throw new OneDriveException(OneDriveFailure.Other, $"Microsoft Graph gave a next page outside {new Uri(Graph(copy)).Host}: it is not followed.");
            }

            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct);
            if (response.StatusCode == HttpStatusCode.Gone)
            {
                return null;
            }

            await ThrowUnlessOkAsync(response, "the folder's changes", ct);
            var page = await ReadJsonAsync(response, ct);
            foreach (var item in page["value"] as JsonArray ?? [])
            {
                // The latest state of each item counts: one may come more than once.
                if (!Take(item, rootId, folders, files))
                {
                    unreadable++;
                }
            }

            if (Text(page["@odata.nextLink"]) is { } more)
            {
                next = more;
                continue;
            }

            var link = Text(page["@odata.deltaLink"])
                ?? throw new OneDriveException(OneDriveFailure.Other, "Microsoft Graph ended the folder's changes without a link for the next look.");
            if (!IsGraphUrl(copy, link))
            {
                throw new OneDriveException(OneDriveFailure.Other, $"Microsoft Graph gave a link for the next look outside {new Uri(Graph(copy)).Host}: it is not kept.");
            }

            var inFolder = Folder.Trim('/').Split('/');
            var placed = new List<OneDriveFile>();
            // Read from a link, a file in a folder not known may be one moved in, or a folder kept wrongly: counted, so the
            // caller looks at the drive whole. Read whole, the drive gave every folder it lets HC360 see: a file whose folder
            // it did not give is behind a folder HC360 may not read, and no document of HC360's.
            var unplaced = from is null ? 0 : unreadable;
            foreach (var file in files.Values)
            {
                if (FoldersOf(file.ParentId, rootId, folders) is not { } names)
                {
                    unplaced += from is null ? 0 : 1;
                }
                else if (names.Count >= inFolder.Length && names.Take(inFolder.Length).SequenceEqual(inFolder, StringComparer.OrdinalIgnoreCase))
                {
                    // OneDrive's names are told apart regardless of case, as Graph found the folder when HC360 put files in it.
                    placed.Add(new OneDriveFile(string.Join('/', names.Skip(inFolder.Length).Append(file.Name)), file.Size, file.QuickXorHash));
                }
            }

            placed.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
            return new OneDriveChanges(placed, new OneDriveDelta(link, rootId, folders), unplaced);
        }
    }

    /// <summary>A file as the delta gives it: its name, the ID of its folder, its size and QuickXorHash.</summary>
    private sealed record DeltaFile(string Name, string ParentId, long Size, string? QuickXorHash);

    /// <summary>
    /// Takes one item of the delta into the folders and files known: a deleted one out, a folder or file in, in its latest
    /// state; anything else (a notebook, a shortcut to another drive) is no document of HC360's. False for an item that
    /// cannot be read: it may have been a document.
    /// </summary>
    private static bool Take(JsonNode? node, string rootId, Dictionary<string, OneDriveFolderEntry> folders, Dictionary<string, DeltaFile> files)
    {
        if (node is not JsonObject item || Text(item["id"]) is not { Length: > 0 } id)
        {
            return false;
        }

        if (item["deleted"] is not null)
        {
            // OneDrive for work or school gives a deleted item without its name: its ID is enough.
            folders.Remove(id);
            files.Remove(id);
            return true;
        }

        var parentId = Text((item["parentReference"] as JsonObject)?["id"]);
        if (id == rootId || item["root"] is not null || (item["folder"] is not null && parentId is null))
        {
            // The drive's root: every path starts below it.
            return true;
        }

        if (parentId is null || Text(item["name"]) is not { Length: > 0 } name)
        {
            return item["folder"] is null && item["package"] is null && item["file"] is null;
        }

        // A package (a OneNote notebook) holds items as a folder does.
        if (item["folder"] is not null || item["package"] is not null)
        {
            folders[id] = new OneDriveFolderEntry(name, parentId);
            files.Remove(id);
            return true;
        }

        if (item["file"] is JsonObject file)
        {
            files[id] = new DeltaFile(name, parentId, Number(item["size"]) ?? 0, Text((file["hashes"] as JsonObject)?["quickXorHash"]));
            folders.Remove(id);
        }

        return true;
    }

    /// <summary>
    /// The names of the folders from the drive's root down to the folder <paramref name="folderId"/>, that folder's last;
    /// null when one on the way is not among <paramref name="folders"/>.
    /// </summary>
    private static List<string>? FoldersOf(string folderId, string rootId, IReadOnlyDictionary<string, OneDriveFolderEntry> folders)
    {
        var names = new List<string>();
        for (var at = folderId; at != rootId;)
        {
            if (names.Count > MaxDepth || !folders.TryGetValue(at, out var folder))
            {
                return null;
            }

            names.Add(folder.Name);
            at = folder.ParentId;
        }

        names.Reverse();
        return names;
    }

    /// <summary>The ID of the drive's root, which the folders at the top name as theirs.</summary>
    private async Task<string> RootIdAsync(CancellationToken ct)
    {
        var copy = options.Value.DocumentCopy;
        using var response = await SendAsync(
            () => new HttpRequestMessage(HttpMethod.Get, $"{Graph(copy)}/drives/{Uri.EscapeDataString(DriveId)}/root?$select=id"), ct);
        await ThrowUnlessOkAsync(response, "the drive's root", ct);
        return Text((await ReadJsonAsync(response, ct))["id"]) is { Length: > 0 } id
            ? id
            : throw new OneDriveException(OneDriveFailure.Other, "Microsoft Graph gave the drive's root without its ID.");
    }

    private static string Graph(DocumentCopyOptions copy) => copy.GraphHost.TrimEnd('/') + "/v1.0";

    private static bool IsGraphUrl(DocumentCopyOptions copy, string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.Host, new Uri(Graph(copy)).Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>Graph's address of <paramref name="path"/> in the folder, each name escaped, then <paramref name="rest"/>.</summary>
    private string ItemUrl(string path, string rest)
    {
        var copy = options.Value.DocumentCopy;
        var names = Folder.Trim('/').Split('/').Concat(path.Split('/', StringSplitOptions.RemoveEmptyEntries));
        var top = Personal ? "me/drive/special/approot" : $"drives/{Uri.EscapeDataString(DriveId)}/root";
        return $"{Graph(copy)}/{top}:/{string.Join('/', names.Select(Uri.EscapeDataString))}{rest}";
    }

    /// <summary>
    /// Sends with a token; once more with a new one when Graph refuses the token kept; and again, after the time Graph asks
    /// (at most <see cref="LongestThrottleWait"/>, up to <see cref="ThrottledTries"/> times), when it asks HC360 to slow down.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        var refreshed = false;
        for (var throttled = 0; ;)
        {
            var request = build();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.GetAsync(refresh: refreshed, ct));
            var response = await RawSendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized && !refreshed)
            {
                response.Dispose();
                refreshed = true;
                continue;
            }

            if (ThrottledFor(response) is { } wait && wait <= LongestThrottleWait && ++throttled < ThrottledTries)
            {
                response.Dispose();
                try
                {
                    await Task.Delay(wait, ct);
                }
                catch (OperationCanceledException e)
                {
                    throw new OneDriveThrottledException(e, ct);
                }

                continue;
            }

            return response;
        }
    }

    /// <summary>How long Graph asks to wait before the request is sent again; null when it does not ask.</summary>
    private static TimeSpan? ThrottledFor(HttpResponseMessage response)
    {
        if (response.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable))
        {
            return null;
        }

        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta)
        {
            return delta;
        }

        if (retryAfter?.Date is { } date)
        {
            var left = date - DateTimeOffset.UtcNow;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        // A 503 without a time to wait is Graph down, not asking to slow down.
        return response.StatusCode == HttpStatusCode.TooManyRequests ? TimeSpan.FromSeconds(1) : null;
    }

    private async Task<HttpResponseMessage> RawSendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            var http = httpClients.CreateClient(HttpClientName);
            try
            {
                return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
            {
                throw new OneDriveException(OneDriveFailure.Unreachable, $"Microsoft Graph ({request.RequestUri?.Host}) could not be reached: {e.Message}", e);
            }
        }
    }

    private static async Task ThrowUnlessOkAsync(HttpResponseMessage response, string what, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string body;
        try
        {
            body = await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            // The refusal broke off before its reason: the status says enough.
            body = string.Empty;
        }

        string? code = null;
        string? message = null;
        string? inner = null;
        try
        {
            var error = JsonNode.Parse(body) is JsonObject answer ? answer["error"] as JsonObject : null;
            code = Text(error?["code"]);
            message = Text(error?["message"]);
            inner = Text((error?["innerError"] as JsonObject)?["code"]);
        }
        catch (JsonException)
        {
            // Not Graph's error format: the status says enough.
        }

        var status = (int)response.StatusCode;
        var failure = response.StatusCode switch
        {
            // Said with 507, and with 403 too: a full OneDrive is no refusal.
            _ when code is "quotaLimitReached" || inner is "quotaLimitReached" => OneDriveFailure.Full,
            HttpStatusCode.Unauthorized => OneDriveFailure.Credentials,
            HttpStatusCode.Forbidden => OneDriveFailure.Refused,
            HttpStatusCode.NotFound => OneDriveFailure.NotFound,
            HttpStatusCode.InsufficientStorage => OneDriveFailure.Full,
            HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout => OneDriveFailure.Unreachable,
            _ when status >= 500 => OneDriveFailure.Unreachable,
            _ => OneDriveFailure.Other,
        };
        var said = string.Join(": ", new[] { code, inner == code ? null : inner, message }.Where(s => !string.IsNullOrWhiteSpace(s)));
        throw new OneDriveException(failure, $"Microsoft Graph refused {what} ({status}{(said.Length > 0 ? ", " + said : string.Empty)}).")
        {
            Throttled = ThrottledFor(response) is not null,
        };
    }

    private static async Task<JsonObject> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await ReadBodyAsync(response, (content, token) => content.ReadAsStringAsync(token), ct);
        try
        {
            return JsonNode.Parse(text) as JsonObject
                ?? throw new OneDriveException(OneDriveFailure.Other, "Microsoft Graph answered with something other than a JSON object.");
        }
        catch (JsonException e)
        {
            throw new OneDriveException(OneDriveFailure.Other, "Microsoft Graph answered with something that is not JSON.", e);
        }
    }

    private static Task<byte[]> ReadBytesAsync(HttpResponseMessage response, CancellationToken ct) =>
        ReadBodyAsync(response, (content, token) => content.ReadAsByteArrayAsync(token), ct);

    /// <summary>
    /// Reads an answer's body, which comes after its status: a connection that breaks off meanwhile is OneDrive out of
    /// reach, as one that breaks off before the status is, never an error that fails the save that waits for the copy.
    /// </summary>
    private static async Task<T> ReadBodyAsync<T>(HttpResponseMessage response, Func<HttpContent, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        try
        {
            return await read(response.Content, ct);
        }
        catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new OneDriveException(OneDriveFailure.Unreachable,
                $"Microsoft Graph ({response.RequestMessage?.RequestUri?.Host}) broke off its answer: {e.Message}", e);
        }
    }

    private static OneDriveFile File(JsonObject item, string path) =>
        new(path, Number(item["size"]) ?? 0, Text(((item["file"] as JsonObject)?["hashes"] as JsonObject)?["quickXorHash"]));

    /// <summary>A text Graph gave; null when it gave none, or something else.</summary>
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>A whole number Graph gave; null when it gave none, or something else.</summary>
    private static long? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<long>(out var number) ? number : null;
}

/// <summary>A request given up while it waited, as Graph asked, to be sent again: the caller's time ran out, not OneDrive.</summary>
internal sealed class OneDriveThrottledException(OperationCanceledException inner, CancellationToken token)
    : OperationCanceledException("Microsoft Graph asked HC360 to slow down, and the time to wait ran out.", inner, token);
