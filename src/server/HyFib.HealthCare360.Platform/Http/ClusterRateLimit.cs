using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Http;

/// <summary>
/// A per-address limit that must hold for the hospital, not for each server: the requests per client address in a fixed
/// window that <paramref name="Of"/> picks from the settings (<see cref="RateLimitOptions"/>).
/// </summary>
/// <param name="PerUser">
/// Counts a signed-in user's requests against the user instead, so that colleagues whose screens one computer serves
/// (vCloudPoint or Remote Desktop terminals, which all have its address) do not share one budget.
/// </param>
public sealed record AddressRateLimit(string Policy, Func<RateLimitOptions, FixedWindowLimit> Of, bool PerUser = false)
{
    /// <summary>What the request counts against: its signed-in user with <see cref="PerUser"/>, else the client's address.</summary>
    internal string Subject(HttpContext http) =>
        PerUser && http.User.FindFirst(HcClaims.UserId)?.Value is { Length: > 0 } user ? "user:" + user : RateLimitPolicies.ClientKey(http);
}

/// <summary>
/// The per-address limits on sign-in and one-time codes (SEC-06), which ASP.NET Core's rate limiter keeps in each
/// server's memory. Behind a reverse proxy that spreads requests over several API nodes (SCAL-01), each node would allow
/// the whole budget, so a node of several (<see cref="DataDirectories.IsShared"/>) also counts every such request in
/// <see cref="IClusterStore"/>, where the budget is the hospital's: one more statement on the database per sign-in. A
/// single Server Node counts in memory only, as before. The per-account lockout and the per-number limit on one-time
/// codes are in the database already, whichever node answers.
/// </summary>
public static class ClusterRateLimits
{
    /// <summary>
    /// A portal code given: by default 10 a minute per address. Staff sign-ins have the same limit, but only failed ones
    /// count (<see cref="SignInAttempts"/>); with several servers every one does, against this count.
    /// </summary>
    public static readonly AddressRateLimit SignIn = new("auth", limits => limits.SignIn);

    /// <summary>
    /// What a signed-in user proves again with their password, PIN, code or passkey (unlocking the screen, a new password,
    /// ending sessions): as many a minute as <see cref="SignIn"/>, per user. Each try is a guess at that user's own secret,
    /// so guessing gains nothing by it, and one person's tries never lock a colleague's screen at the same computer.
    /// </summary>
    public static readonly AddressRateLimit Reauthenticate = new("reauth", limits => limits.SignIn, PerUser: true);

    /// <summary>
    /// A token refresh: by default 120 a minute per address. No one guesses a refresh token (256 random bits), so this only
    /// bounds the work, and leaves room for every terminal of a shared computer.
    /// </summary>
    public static readonly AddressRateLimit Refresh = new("refresh", limits => limits.Refresh);

    /// <summary>Every limit above and below, each a policy of ASP.NET Core's rate limiter.</summary>
    internal static IReadOnlyList<AddressRateLimit> All => [SignIn, Reauthenticate, Refresh, OneTimeCode];

    /// <summary>Asking for a one-time code: by default 5 in 15 minutes per address.</summary>
    public static readonly AddressRateLimit OneTimeCode = new("otp", limits => limits.OneTimeCode);

    /// <summary>
    /// Limits the endpoint per address with ASP.NET Core's rate limiter (<paramref name="limit"/>'s policy) and, on a node
    /// of several, across every node.
    /// </summary>
    public static TBuilder RequireAddressRateLimit<TBuilder>(this TBuilder builder, AddressRateLimit limit)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(limit);
        builder.RequireRateLimiting(limit.Policy);
        builder.AddEndpointFilter(new ClusterRateLimitFilter(limit));
        return builder;
    }

    /// <summary>
    /// The key a request counts under: the policy and an HMAC of the client's address (as the reverse proxy forwarded it,
    /// <see cref="ReverseProxy"/>), or of the user, under a key derived from the hospital's data key, so the store holds neither. A
    /// plain hash would not do: every IPv4 address can be hashed in minutes, which would give the addresses back to
    /// anyone who reads the table or a backup of it.
    /// </summary>
    internal static string Key(AddressRateLimit limit, HttpContext http)
    {
        var subject = limit.Subject(http);
        var key = http.RequestServices.GetRequiredService<IFieldProtector>().DeriveKey(KeyPurpose);
        return $"rate:{limit.Policy}:" + Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(subject)), 0, 16);
    }

    private const string KeyPurpose = "cluster-rate-limit";
}

/// <summary>Refuses a request over the hospital-wide budget with 429 and <c>Retry-After</c>, as the in-memory limiter does.</summary>
internal sealed class ClusterRateLimitFilter(AddressRateLimit limit) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (!http.RequestServices.GetRequiredService<DataDirectories>().IsShared)
        {
            return await next(context);
        }

        var store = http.RequestServices.GetRequiredService<IClusterStore>();
        var configured = limit.Of(http.RequestServices.GetRequiredService<IOptions<PlatformOptions>>().Value.RateLimits);
        var count = await store.IncrementAsync(ClusterRateLimits.Key(limit, http), configured.Window, http.RequestAborted);
        if (count.Count <= configured.PermitLimit)
        {
            return await next(context);
        }

        // As the in-memory limiter's refusals do: on an endpoint that asks for a proof of work, the address is asked for more.
        await AntiAutomationEndpoints.OnRateLimitedAsync(http);
        var wait = count.WindowEndsAt - http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }
}
