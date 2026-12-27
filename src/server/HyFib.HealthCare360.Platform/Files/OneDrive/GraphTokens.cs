using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>This server's certificate for the app registration, through which HC360 signs in to Microsoft Graph.</summary>
public interface IDocumentCopyCertificate
{
    /// <summary>The certificate, with its private key; throws, saying what to do, when this server has none it may use.</summary>
    X509Certificate2 Get();
}

/// <summary>
/// The certificate <see cref="DocumentCopyOptions.CertificateThumbprint"/> names in the Local Computer's Personal store,
/// as the cluster key certificate is found (<c>ClusterKeyCertificate</c>).
/// </summary>
internal sealed class StoreDocumentCopyCertificate(IOptions<PlatformOptions> options) : IDocumentCopyCertificate
{
    private readonly Lock _lock = new();
    private X509Certificate2? _certificate;

    public X509Certificate2 Get()
    {
        var thumbprint = new string((options.Value.DocumentCopy.CertificateThumbprint ?? string.Empty).Where(Uri.IsHexDigit).ToArray());
        lock (_lock)
        {
            if (_certificate is { } loaded && string.Equals(loaded.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase))
            {
                return loaded;
            }

            using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            var certificate = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false).FirstOrDefault()
                ?? throw new InvalidOperationException(
                    $"{DocumentCopyOptions.Section}:CertificateThumbprint names certificate {thumbprint}, which is not in the Local Computer's Personal store of this machine. Run Enable-HC360DocumentCopy.ps1 again.");
            using (var key = certificate.GetRSAPrivateKey())
            {
                if (key is null)
                {
                    throw new InvalidOperationException(
                        $"The document copy certificate {thumbprint} has no RSA private key HC360's account may use. Run Enable-HC360DocumentCopy.ps1 again, which lets it.");
                }
            }

            _certificate = certificate;
            return certificate;
        }
    }
}

/// <summary>
/// What the document copy signs in to Microsoft Graph with: the app registration's own certificate
/// (<see cref="GraphTokens"/>), or the sign-in an administrator gave it to a personal account
/// (<see cref="PersonalOneDriveTokens"/>).
/// </summary>
internal interface IGraphTokens
{
    /// <summary>A token for Microsoft Graph; a new one, rather than the one kept, after Graph refused that one.</summary>
    Task<string> GetAsync(bool refresh, CancellationToken ct);
}

/// <summary>
/// Microsoft Graph access tokens for the app registration, by the client credentials grant with a certificate: a
/// client assertion, a JWT this server signs with the certificate's private key (PS256), as Microsoft Entra ID's
/// "certificate credentials" describe it. No secret is kept anywhere: the key never leaves the machine. A token is kept
/// until five minutes before it expires, and fetched again at once when Graph refuses it.
/// </summary>
internal sealed class GraphTokens(
    IOptions<PlatformOptions> options,
    IHttpClientFactory httpClients,
    IDocumentCopyCertificate certificate,
    TimeProvider time) : IGraphTokens
{
    private const string AssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private (string Token, DateTimeOffset Until)? _token;

    /// <summary>A token for Microsoft Graph; a new one, rather than the one kept, after Graph refused that one.</summary>
    public async Task<string> GetAsync(bool refresh, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!refresh && _token is { } kept && time.GetUtcNow() < kept.Until)
            {
                return kept.Token;
            }

            var fetched = await FetchAsync(ct);
            _token = fetched;
            return fetched.Token;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<(string Token, DateTimeOffset Until)> FetchAsync(CancellationToken ct)
    {
        var copy = options.Value.DocumentCopy;
        var endpoint = TokenEndpoint(copy);
        X509Certificate2 signer;
        try
        {
            signer = certificate.Get();
        }
        catch (Exception e) when (e is InvalidOperationException or CryptographicException)
        {
            throw new OneDriveException(OneDriveFailure.Credentials, e.Message, e);
        }

        var now = time.GetUtcNow();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = copy.ClientId!,
            ["scope"] = copy.GraphHost.TrimEnd('/') + "/.default",
            ["client_assertion_type"] = AssertionType,
            ["client_assertion"] = Assertion(signer, copy.ClientId!, endpoint, now, Guid.NewGuid()),
            ["grant_type"] = "client_credentials",
        });

        var (status, body) = await PostAsync(httpClients, endpoint, form, ct);
        if (!IsSuccess(status))
        {
            throw new OneDriveException(FailureOf(status), $"Microsoft Entra ID refused HC360's sign-in ({(int)status}): {TokenError(body)}");
        }

        var (token, seconds) = ReadToken(body);
        if (string.IsNullOrEmpty(token))
        {
            throw new OneDriveException(OneDriveFailure.Credentials, "Microsoft Entra ID answered HC360's sign-in without an access token.");
        }

        return (token, KeptUntil(now, seconds));
    }

    /// <summary>A token is fetched again five minutes before it expires.</summary>
    internal static DateTimeOffset KeptUntil(DateTimeOffset now, int seconds) => now.AddSeconds(Math.Max(60, seconds - 300));

    internal static bool IsSuccess(HttpStatusCode status) => (int)status is >= 200 and < 300;

    /// <summary>Whether a sign-in Microsoft refused with <paramref name="status"/> passes by itself, or needs someone.</summary>
    internal static OneDriveFailure FailureOf(HttpStatusCode status) =>
        (int)status >= 500 || status == HttpStatusCode.TooManyRequests ? OneDriveFailure.Unreachable : OneDriveFailure.Credentials;

    /// <summary>Posts <paramref name="form"/> to Microsoft's sign-in service, and gives its answer, whatever it is.</summary>
    /// <exception cref="OneDriveException">It could not be reached, or broke off its answer: that passes by itself.</exception>
    internal static async Task<(HttpStatusCode Status, string Body)> PostAsync(IHttpClientFactory httpClients, string endpoint, HttpContent form, CancellationToken ct)
    {
        var http = httpClients.CreateClient(OneDriveFolder.HttpClientName);
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync(endpoint, form, ct);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new OneDriveException(OneDriveFailure.Unreachable, $"Microsoft Entra ID ({new Uri(endpoint).Host}) could not be reached: {e.Message}", e);
        }

        using (response)
        {
            try
            {
                return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
            }
            catch (Exception e) when (e is HttpRequestException or IOException || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                throw new OneDriveException(OneDriveFailure.Unreachable, $"Microsoft Entra ID ({new Uri(endpoint).Host}) broke off its answer: {e.Message}", e);
            }
        }
    }

    /// <summary>
    /// The access token and its lifetime in seconds (an hour when not given). An answer that is not Entra ID's (a proxy's
    /// page in its place) is OneDrive out of reach, which passes, not an error that fails the save waiting for its copy.
    /// </summary>
    internal static (string? Token, int Seconds) ReadToken(string body)
    {
        try
        {
            var json = JsonNode.Parse(body) as JsonObject;
            var token = json?["access_token"] is JsonValue access && access.TryGetValue<string>(out var text) ? text : null;
            var seconds = json?["expires_in"] switch
            {
                JsonValue expires when expires.TryGetValue<int>(out var number) => number,
                JsonValue expires when expires.TryGetValue<string>(out var written)
                    && int.TryParse(written, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) => number,
                _ => 3600,
            };
            return (token, seconds);
        }
        catch (JsonException e)
        {
            throw new OneDriveException(OneDriveFailure.Unreachable, "Microsoft Entra ID answered HC360's sign-in with something that is not JSON (a proxy in the way?).", e);
        }
    }

    /// <summary>The token endpoint of the tenant, which the client assertion is addressed to.</summary>
    internal static string TokenEndpoint(DocumentCopyOptions copy) =>
        $"{copy.LoginHost.TrimEnd('/')}/{Uri.EscapeDataString(copy.TenantId!.Trim())}/oauth2/v2.0/token";

    /// <summary>
    /// The client assertion: header <c>alg</c> PS256, <c>typ</c> JWT and <c>x5t#S256</c> (the certificate's SHA-256
    /// thumbprint, base64url); claims <c>aud</c> (the token endpoint), <c>iss</c> and <c>sub</c> (the client ID),
    /// <c>jti</c>, <c>nbf</c>, <c>iat</c> and <c>exp</c> ten minutes on; signed with RSA-PSS and SHA-256.
    /// </summary>
    internal static string Assertion(X509Certificate2 certificate, string clientId, string audience, DateTimeOffset now, Guid id)
    {
        var header = new JsonObject
        {
            ["alg"] = "PS256",
            ["typ"] = "JWT",
            ["x5t#S256"] = Base64Url.EncodeToString(SHA256.HashData(certificate.RawData)),
        };
        var issued = now.ToUnixTimeSeconds();
        var claims = new JsonObject
        {
            ["aud"] = audience,
            ["iss"] = clientId,
            ["sub"] = clientId,
            ["jti"] = id.ToString(),
            ["nbf"] = issued,
            ["iat"] = issued,
            ["exp"] = issued + 600,
        };
        var signed = $"{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(header.ToJsonString()))}.{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(claims.ToJsonString()))}";
        using var key = certificate.GetRSAPrivateKey()
            ?? throw new OneDriveException(OneDriveFailure.Credentials, $"The document copy certificate {certificate.Thumbprint} has no RSA private key.");
        var signature = key.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        return $"{signed}.{Base64Url.EncodeToString(signature)}";
    }

    /// <summary>What Microsoft Entra ID said: its error and the first line of its description (AADSTS…).</summary>
    internal static string TokenError(string body)
    {
        try
        {
            var json = JsonNode.Parse(body) as JsonObject;
            var error = json?["error"] is JsonValue code && code.TryGetValue<string>(out var said) ? said : null;
            var description = json?["error_description"] is JsonValue text && text.TryGetValue<string>(out var described)
                ? described.Split('\n', 2)[0].Trim()
                : null;
            if (error is not null)
            {
                return description is { Length: > 0 } ? $"{error}: {description}" : error;
            }
        }
        catch (JsonException)
        {
            // Not JSON: what it said is given as it is.
        }

        return body.Length > 300 ? body[..300] : body;
    }
}
