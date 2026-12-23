using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Networking;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Http;

/// <summary>
/// System health on the executive dashboard's address while it is on (<see cref="ExecutiveDashboardOptions"/>):
/// <list type="bullet">
/// <item><c>executive.no_access_check</c>: Cloudflare publishes it, and HC360 does not check that its visitors passed
/// Cloudflare Access, so its own sign-in is all that stands between it and the internet;</item>
/// <item><c>executive.access_keys_unread</c>: it does check, and cannot read the keys to check with.</item>
/// </list>
/// </summary>
internal sealed class ExecutiveDashboardWarnings(CloudflareAccess access, IOptions<PlatformOptions> options) : IHealthWarningSource
{
    public const string NoAccessCheckCode = "executive.no_access_check";
    public const string AccessKeysUnreadCode = "executive.access_keys_unread";

    public Task<IReadOnlyList<HealthWarning>> WarningsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Warnings(options.Value.ExecutiveDashboard, access.KeysUnreadSince, access.HoldsKeys));

    internal static IReadOnlyList<HealthWarning> Warnings(ExecutiveDashboardOptions dashboard, DateTimeOffset? keysUnreadSince, bool holdsKeys)
    {
        if (!dashboard.Enabled)
        {
            return [];
        }

        if (!dashboard.RequiresCloudflareAccess)
        {
            // Another agent's header (Tailscale Serve's X-Forwarded-For): the hospital's own devices reach it, not the internet.
            return string.Equals(dashboard.ClientAddressHeader?.Trim(), ExecutiveDashboardOptions.CloudflareClientAddressHeader, StringComparison.OrdinalIgnoreCase)
                ?
                [
                    new(NoAccessCheckCode, "warning",
                        "The executive dashboard is on, and HC360 does not check that its visitors passed Cloudflare Access: published without it, anyone on the internet reaches its sign-in. " +
                        "Put an Access application in front of it and run Enable-HC360ExecutiveDashboard.ps1 with its team domain and audience tag, or turn the dashboard off with -Remove."),
                ]
                : [];
        }

        return keysUnreadSince is { } since
            ?
            [
                new(AccessKeysUnreadCode, "warning",
                    $"The Cloudflare Access keys cannot be read from https://{dashboard.CloudflareAccessHost} since {since:yyyy-MM-dd HH:mm} UTC, so " +
                    (holdsKeys ? "nobody can open the executive dashboard once Cloudflare changes them. " : "nobody can open the executive dashboard. ") +
                    "Let this server reach that address over https (port 443), and check that the team domain is right."),
            ]
            : [];
    }
}
