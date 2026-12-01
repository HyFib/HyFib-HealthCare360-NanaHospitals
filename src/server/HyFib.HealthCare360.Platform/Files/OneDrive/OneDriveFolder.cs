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

    /// <summary>It passes by itself: try again later.</summary>
    public bool Passes => Failure is OneDriveFailure.Unreachable;
}

/// <summary>A file in the folder, as Microsoft Graph gives it: its path in the folder, its size and its QuickXorHash.</summary>
public sealed record OneDriveFile(string Path, long Size, string? QuickXorHash);

/// <summary>The files added or changed in the folder since the last look, and the link to look from next time.</summary>
public sealed record OneDriveChanges(IReadOnlyList<OneDriveFile> Files, string DeltaLink);

/// <summary>
/// The document copy's folder in OneDrive for work or school (<see cref="DocumentCopyOptions"/>), through Microsoft
/// Graph: put a file, read one, delete one, and list what changed. Paths are within the folder, separated by <c>/</c>.
/// Nothing is retried here: the document copy decides what to try again and when.
/// </summary>
internal sealed class OneDriveFolder(IOptions<PlatformOptions> options, GraphTokens tokens, IHttpClientFactory httpClients)
{
    public const string HttpClientName = "hc360-onedrive";

    /// <summary>How long one request may take: a 25 MB document over a slow line.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(5);

    public bool Enabled => options.Value.DocumentCopy.Enabled;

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
            return await download.Content.ReadAsByteArrayAsync(ct);
        }

        await ThrowUnlessOkAsync(response, path, ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>The files directly in the folder at <paramref name="path"/>, page by page; none when it is not there.</summary>
    public async Task<IReadOnlyList<OneDriveFile>> ListAsync(string path, CancellationToken ct)
    {
        var copy = options.Value.DocumentCopy;
        var files = new List<OneDriveFile>();
        var next = ItemUrl(path, ":/children?$select=name,size,file");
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
                return files;
            }

            await ThrowUnlessOkAsync(response, path, ct);
            var page = await ReadJsonAsync(response, ct);
            foreach (var item in page["value"] as JsonArray ?? [])
            {
                if (item?["file"] is not null)
                {
                    files.Add(File(item, $"{path.TrimEnd('/')}/{item["name"]!.GetValue<string>()}"));
                }
            }

            next = page["@odata.nextLink"]?.GetValue<string>();
        }

        return files;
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
    /// The files in the folder added or changed since <paramref name="deltaLink"/> (all of them, with none): Graph's delta
    /// of the drive, which it gives for the whole drive alone, page by page, kept to the folder here.
    /// </summary>
    public async Task<OneDriveChanges> ChangesAsync(string? deltaLink, CancellationToken ct)
    {
        var copy = options.Value.DocumentCopy;
        var next = deltaLink ?? $"{Graph(copy)}/drives/{Uri.EscapeDataString(copy.DriveId!)}/root/delta?$select=name,size,file,parentReference,deleted";
        var files = new List<OneDriveFile>();
        var prefix = "/" + copy.Folder.Trim('/') + "/";
        while (true)
        {
            var url = next;
            if (!IsGraphUrl(copy, url))
            {
                throw new OneDriveException(OneDriveFailure.Other, $"Microsoft Graph gave a next page outside {new Uri(Graph(copy)).Host}: it is not followed.");
            }

            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct);
            await ThrowUnlessOkAsync(response, "the folder's changes", ct);
            var page = await ReadJsonAsync(response, ct);
            foreach (var item in page["value"] as JsonArray ?? [])
            {
                if (item is null || item["deleted"] is not null || item["file"] is null)
                {
                    continue;
                }

                var parent = item["parentReference"]?["path"]?.GetValue<string>();
                var at = parent?.IndexOf("root:", StringComparison.Ordinal) ?? -1;
                if (at < 0)
                {
                    continue;
                }

                var folder = Uri.UnescapeDataString(parent![(at + "root:".Length)..]) + "/";
                if (folder.StartsWith(prefix, StringComparison.Ordinal))
                {
                    files.Add(File(item, folder[prefix.Length..] + item["name"]!.GetValue<string>()));
                }
            }

            if (page["@odata.nextLink"]?.GetValue<string>() is { } more)
            {
                next = more;
                continue;
            }

            return new OneDriveChanges(files, page["@odata.deltaLink"]?.GetValue<string>()
                ?? throw new OneDriveException(OneDriveFailure.Other, "Microsoft Graph ended the folder's changes without a link for the next look."));
        }
    }

    private static string Graph(DocumentCopyOptions copy) => copy.GraphHost.TrimEnd('/') + "/v1.0";

    private static bool IsGraphUrl(DocumentCopyOptions copy, string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.Host, new Uri(Graph(copy)).Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>Graph's address of <paramref name="path"/> in the folder, each name escaped, then <paramref name="rest"/>.</summary>
    private string ItemUrl(string path, string rest)
    {
        var copy = options.Value.DocumentCopy;
        var names = copy.Folder.Trim('/').Split('/').Concat(path.Split('/', StringSplitOptions.RemoveEmptyEntries));
        return $"{Graph(copy)}/drives/{Uri.EscapeDataString(copy.DriveId!)}/root:/{string.Join('/', names.Select(Uri.EscapeDataString))}{rest}";
    }

    /// <summary>Sends with a token; once more with a new one when Graph refuses the token kept.</summary>
    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var request = build();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.GetAsync(refresh: attempt > 0, ct));
            var response = await RawSendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                response.Dispose();
                continue;
            }

            return response;
        }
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

        var body = await response.Content.ReadAsStringAsync(ct);
        string? code = null;
        string? message = null;
        try
        {
            var error = JsonNode.Parse(body)?["error"];
            code = error?["code"]?.GetValue<string>();
            message = error?["message"]?.GetValue<string>();
        }
        catch (JsonException)
        {
            // Not Graph's error format: the status says enough.
        }

        var status = (int)response.StatusCode;
        var failure = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => OneDriveFailure.Credentials,
            HttpStatusCode.Forbidden => OneDriveFailure.Refused,
            HttpStatusCode.NotFound => OneDriveFailure.NotFound,
            HttpStatusCode.InsufficientStorage => OneDriveFailure.Full,
            HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout => OneDriveFailure.Unreachable,
            _ when code is "quotaLimitReached" => OneDriveFailure.Full,
            _ when status >= 500 => OneDriveFailure.Unreachable,
            _ => OneDriveFailure.Other,
        };
        var said = string.Join(": ", new[] { code, message }.Where(s => !string.IsNullOrWhiteSpace(s)));
        throw new OneDriveException(failure, $"Microsoft Graph refused {what} ({status}{(said.Length > 0 ? ", " + said : string.Empty)}).");
    }

    private static async Task<JsonNode> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))
                ?? throw new OneDriveException(OneDriveFailure.Other, "Microsoft Graph answered with nothing.");
        }
        catch (JsonException e)
        {
            throw new OneDriveException(OneDriveFailure.Other, "Microsoft Graph answered with something that is not JSON.", e);
        }
    }

    private static OneDriveFile File(JsonNode item, string path) =>
        new(path, item["size"]?.GetValue<long>() ?? 0, item["file"]?["hashes"]?["quickXorHash"]?.GetValue<string>());
}
