using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace HyFib.HealthCare360.Platform.Http;

/// <summary>
/// Checks the token Cloudflare Access puts on each request it lets through to the executive dashboard
/// (<see cref="AssertionHeader"/>), while <see cref="ExecutiveDashboardOptions.RequiresCloudflareAccess"/>: signed with one
/// of the team's Access keys (RS256), issued by the team domain, for the application's audience tag, and in date. A request
/// without such a token did not pass Access, and the listener gate refuses it.
/// </summary>
/// <remarks>
/// The keys are read from the team domain's <c>/cdn-cgi/access/certs</c> and kept for an hour. A token signed with a key not
/// among them has them read again, at most every 30 seconds, as Cloudflare adds keys before it signs with them. Until the
/// keys have been read once, every request is refused. A key set that cannot be read again later is kept: it still checks
/// signatures, and with the server cut off from Cloudflare no request comes through the tunnel anyway.
/// </remarks>
public sealed class CloudflareAccess
{
    public const string HttpClientName = "cloudflare-access";

    /// <summary>The request header Cloudflare Access puts its token in.</summary>
    public const string AssertionHeader = "Cf-Access-Jwt-Assertion";

    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The largest key set read; Cloudflare's is a few kilobytes.</summary>
    public const int MaxKeySetBytes = 256 * 1024;

    internal static readonly TimeSpan KeysFor = TimeSpan.FromHours(1);
    internal static readonly TimeSpan ReadAgainAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RefusalLoggedEvery = TimeSpan.FromMinutes(1);

    private readonly IHttpClientFactory _clients;
    private readonly IOptions<PlatformOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<CloudflareAccess> _logger;
    private readonly JsonWebTokenHandler _handler = new();
    private readonly SemaphoreSlim _reading = new(1, 1);
    private volatile KeySet? _keys;
    private volatile FailedRead? _failed;

    /// <summary>When the keys were last read, or tried; only while holding <see cref="_reading"/>.</summary>
    private DateTimeOffset? _lastAttempt;

    private long _lastRefusalLoggedTicks;

    public CloudflareAccess(IHttpClientFactory clients, IOptions<PlatformOptions> options, TimeProvider time, ILogger<CloudflareAccess> logger)
    {
        _clients = clients;
        _options = options;
        _time = time;
        _logger = logger;
    }

    /// <summary>Since when reading the keys has failed; null once it works, and until it is first tried (<see cref="ExecutiveDashboardWarnings"/>).</summary>
    public DateTimeOffset? KeysUnreadSince => _failed?.Since;

    /// <summary>Whether there are keys to check with, read now or before.</summary>
    public bool HoldsKeys => _keys is not null;

    /// <summary>Whether <paramref name="request"/> carries a token Cloudflare Access signed for the dashboard's application.</summary>
    public async Task<bool> AdmitsAsync(HttpRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var settings = _options.Value.ExecutiveDashboard;
        var host = settings.CloudflareAccessHost;
        var audience = settings.CloudflareAccessAudience?.Trim();
        var assertion = request.Headers[AssertionHeader].ToString();
        if (host is null || string.IsNullOrEmpty(audience))
        {
            return Refused("the Access settings are incomplete", request);
        }

        if (assertion.Length == 0)
        {
            return Refused("it carried no Access token", request);
        }

        var keys = await KeysAsync(host, stale: null, ct);
        if (keys is null)
        {
            return Refused("the Access keys could not be read", request);
        }

        var result = await ValidateAsync(assertion, host, audience, keys);
        if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException or SecurityTokenInvalidSignatureException
            && _time.GetUtcNow() - keys.ReadAt >= ReadAgainAfter)
        {
            // Signed with a key Cloudflare has added since: read the keys again once.
            var fresh = await KeysAsync(host, stale: keys, ct);
            if (fresh is not null && !ReferenceEquals(fresh, keys))
            {
                result = await ValidateAsync(assertion, host, audience, fresh);
            }
        }

        return result.IsValid || Refused($"its Access token was not valid ({result.Exception?.GetType().Name ?? "invalid"})", request);
    }

    private Task<TokenValidationResult> ValidateAsync(string assertion, string host, string audience, KeySet keys) =>
        _handler.ValidateTokenAsync(assertion, new TokenValidationParameters
        {
            ValidIssuers = [$"https://{host}", $"https://{host}/"],
            ValidAudience = audience,
            IssuerSigningKeys = keys.Keys,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1),
        });

    /// <summary>The keys to check with: those held, unless missing, old, for another team or <paramref name="stale"/>.</summary>
    private async Task<KeySet?> KeysAsync(string host, KeySet? stale, CancellationToken ct)
    {
        var held = _keys is { } current && current.Host == host ? current : null;
        if (held is not null && !ReferenceEquals(held, stale) && _time.GetUtcNow() - held.ReadAt < KeysFor)
        {
            return held;
        }

        await _reading.WaitAsync(ct);
        try
        {
            // Another request may have read them while this one waited.
            held = _keys is { } now && now.Host == host ? now : null;
            if (held is not null && !ReferenceEquals(held, stale) && _time.GetUtcNow() - held.ReadAt < KeysFor)
            {
                return held;
            }

            var attempt = _time.GetUtcNow();
            if (attempt - _lastAttempt < ReadAgainAfter)
            {
                return held;
            }

            _lastAttempt = attempt;
            try
            {
                // Read for every visitor, not only for the one whose request asks: a page closed while the keys are being read
                // must not leave the others refused until they are tried again. RequestTimeout bounds it.
                var read = new KeySet(host, await ReadKeysAsync(host), attempt);
                _keys = read;
                _failed = null;
                return read;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ArgumentException or InvalidOperationException
                                           or System.Text.Json.JsonException)
            {
                _failed ??= new FailedRead(attempt);
                if (held is null)
                {
                    _logger.LogWarning(ex, "Could not read the Cloudflare Access keys from {Host}: the executive dashboard refuses every request until they can be read.", host);
                }
                else
                {
                    _logger.LogWarning(ex, "Could not read the Cloudflare Access keys from {Host} again; keeping those read at {ReadAt}.", host, held.ReadAt);
                }

                return held;
            }
        }
        finally
        {
            _reading.Release();
        }
    }

    private async Task<IReadOnlyList<SecurityKey>> ReadKeysAsync(string host)
    {
        var client = _clients.CreateClient(HttpClientName);
        using var response = await client.GetAsync(new Uri($"https://{host}/cdn-cgi/access/certs"));
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{host} answered {(int)response.StatusCode} for the Access keys.", null, response.StatusCode);
        }

        var json = await response.Content.ReadAsStringAsync();
        var keys = new JsonWebKeySet(json).GetSigningKeys().ToList();
        return keys.Count > 0 ? keys : throw new InvalidOperationException($"{host} listed no signing key.");
    }

    private bool Refused(string reason, HttpRequest request)
    {
        // A request that did not pass Access is a setup problem (or someone trying another way in); once a minute is enough to see it.
        var now = _time.GetUtcNow().UtcTicks;
        var last = Interlocked.Read(ref _lastRefusalLoggedTicks);
        if ((last == 0 || now - last >= RefusalLoggedEvery.Ticks) && Interlocked.CompareExchange(ref _lastRefusalLoggedTicks, now, last) == last)
        {
            _logger.LogWarning(
                "Refused a request to the executive dashboard from {Address}: {Reason}. Only requests that came through Cloudflare Access are served there.",
                request.HttpContext.Connection.RemoteIpAddress, reason);
        }

        return false;
    }

    private sealed record KeySet(string Host, IReadOnlyList<SecurityKey> Keys, DateTimeOffset ReadAt);

    private sealed record FailedRead(DateTimeOffset Since);
}
