using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HyFib.HealthCare360.Desktop.Bridge;

/// <summary>
/// How a sign-in proves it comes from this enrolled workstation, without the device secret ever reaching page script
/// (review DK-7). The staff app sends the device's id in its sign-in request (<c>POST /api/v1/auth/login</c>), as
/// <c>device.info</c> gives it; HC360 Desktop adds the secret to that request on its way to the server, which checks it
/// as before. A script in the page, or a page that is not the staff app, never sees the secret: it could sign in only
/// from this workstation, while it runs here, as the staff app itself does.
/// </summary>
internal static class DeviceSignIn
{
    /// <summary>The staff app's sign-in, relative to the server.</summary>
    public const string Path = "/api/v1/auth/login";

    /// <summary>
    /// Whether <paramref name="request"/> is the staff app's sign-in at <paramref name="server"/>: a POST to
    /// <see cref="Path"/> there, with no query.
    /// </summary>
    public static bool IsSignIn(string method, Uri request, Uri server) =>
        string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase)
        && Uri.Compare(request, server, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0
        && string.Equals(request.AbsolutePath, Path, StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrEmpty(request.Query);

    /// <summary>
    /// The sign-in request <paramref name="body"/> with this workstation's <paramref name="secret"/> as its
    /// <c>deviceSecret</c>, when it names this workstation's <paramref name="deviceId"/>; null when it is to go as it is:
    /// it names no device or another one, this workstation is not enrolled, or it is not a JSON object.
    /// </summary>
    public static byte[]? WithSecret(ReadOnlySpan<byte> body, Guid? deviceId, string? secret)
    {
        if (deviceId is not { } id || string.IsNullOrEmpty(secret))
        {
            return null;
        }

        try
        {
            if (JsonNode.Parse(body) is not JsonObject request
                || request["deviceId"] is not JsonValue named
                || !named.TryGetValue<string>(out var text)
                || !Guid.TryParse(text, out var asked)
                || asked != id)
            {
                return null;
            }

            request["deviceSecret"] = secret;
            return JsonSerializer.SerializeToUtf8Bytes(request);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            // Not JSON, a key twice, nested too deep: the request goes as it is, and the server answers it.
            return null;
        }
    }

    /// <summary>
    /// The sign-in request's new body (<paramref name="content"/> with the secret, by <see cref="WithSecret"/>), or null to
    /// leave it untouched. Without an enrolment the body is not even read. Once read, it is always given back, changed or
    /// not, as a stream WebView2 reads from the start.
    /// </summary>
    public static Stream? Rewrite(Stream? content, Guid? deviceId, string? secret)
    {
        if (content is null || deviceId is null || string.IsNullOrEmpty(secret))
        {
            return null;
        }

        using var read = new MemoryStream();
        content.CopyTo(read);
        var original = read.ToArray();
        return new MemoryStream(WithSecret(original, deviceId, secret) ?? original);
    }
}
