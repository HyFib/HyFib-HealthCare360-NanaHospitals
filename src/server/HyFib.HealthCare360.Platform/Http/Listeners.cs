using System.Net;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace HyFib.HealthCare360.Platform.Http;

/// <summary>The server's addresses, each an origin of its own (ASVS V3.5.4).</summary>
public enum Listener
{
    /// <summary>The staff app, HC360 Desktop and the integrations (<see cref="PlatformOptions.HttpsPort"/>).</summary>
    Staff,

    /// <summary>The patient portal (<see cref="PlatformOptions.PortalHttpsPort"/>).</summary>
    Portal,

    /// <summary>The interactive API reference, on the server machine only (<see cref="PlatformOptions.ApiReferencePort"/>).</summary>
    ApiReference,

    /// <summary>
    /// The executive dashboard, on the server machine only, for a tunnel to publish to the internet while it is on
    /// (<see cref="ExecutiveDashboardOptions"/>).
    /// </summary>
    Executive,
}

/// <summary>What <see cref="ListenerPaths.Decide"/> does with a request.</summary>
public enum ListenerRoute
{
    Serve,
    NotFound,

    /// <summary>To the same page on the patient portal's address.</summary>
    ToPortal,

    /// <summary>To the portal's home page, on the same address.</summary>
    ToPortalHome,

    /// <summary>To the same page on the API reference's address.</summary>
    ToApiReference,

    /// <summary>To the API reference's home page, on the same address.</summary>
    ToApiReferenceHome,

    /// <summary>To the executive dashboard's home page, on the same address.</summary>
    ToExecutiveHome,
}

/// <summary>
/// What each of the server's addresses serves (ASVS V3.5.4). The patient portal runs third-party script, the payment
/// checkout, and the API reference is a third-party app. On the staff app's origin either could use a staff member's
/// session in the same browser, so each has an origin of its own, and each origin serves only its own app:
/// <list type="bullet">
/// <item>The portal's address serves the portal's pages and API, the endpoints it shares with the staff app, and the
/// calls services outside the hospital make on it; nothing else, so no staff sign-in or staff endpoint answers there.</item>
/// <item>The staff app's address sends portal pages to the portal's address, so links made before the portal moved keep
/// working, and does not serve the portal's own API.</item>
/// <item>The API reference's address, on the server machine only, serves the reference and the API it describes.</item>
/// <item>The executive dashboard's address, on the server machine only for a tunnel to publish to the internet, serves the
/// dashboard's pages and API and the sign-in it uses, and nothing else. The staff app's address does not serve them.</item>
/// </list>
/// Browsers send a host's cookies to every port of it, so the server keeps the sessions apart, not the browser: the
/// portal's address renews only portal sessions, the executive dashboard's only its own, whose tokens work there alone
/// (<see cref="Identity.AuthService"/>), and the API reference's address takes no cookies and sets none.
/// </summary>
public static class ListenerPaths
{
    /// <summary>
    /// Shared by the staff app and the portal: renewing and ending a session (on each address its own app's), the public
    /// endpoints of patient links, report and prescription checks from printed QR codes, the server's name and switches,
    /// video consultations and health probes.
    /// </summary>
    private static readonly string[] Shared =
    [
        "/api/v1/auth/refresh",
        "/api/v1/auth/logout",
        "/api/v1/public",
        "/api/v1/lab/reports/verify",
        "/api/v1/radiology/reports/verify",
        "/api/v1/cardiology/reports/verify",
        "/api/v1/system/info",
        "/hubs/telehealth",
        "/health",
    ];

    /// <summary>
    /// What services outside the hospital call it on: the payment gateway's, SMS and WhatsApp webhooks, the ABDM gateway's
    /// callbacks and the records other providers push (everything under <c>/api/v3</c>, which holds nothing else), consent
    /// managers' events, and the readings home monitoring devices upload from patients' homes. A hospital opens only the
    /// portal's address to the internet, so they answer there as well as on the staff app's. None takes a session: each call
    /// proves who sent it with a signature, the gateway's token or the device's own key.
    /// <para>
    /// Not the FHIR API or SMART on FHIR's OAuth endpoints (<c>/fhir</c>, <c>/oauth2</c>). An app's authorization hands the
    /// staff member to the staff app's sign-in and its Authorize an app screen, which must never answer here, and the FHIR
    /// API reads as a staff account, with a staff member's session or a token issued for one. A partner outside the hospital
    /// reaches them on the staff app's address over a VPN, never by opening that address to the internet.
    /// </para>
    /// </summary>
    private static readonly string[] Callbacks =
    [
        "/api/v1/billing/webhooks",
        "/api/v1/integrations/webhooks",
        "/api/v3",
        "/api/v1/consent-managers",
        "/api/v1/rpm/ingest",
    ];

    /// <summary>The portal's own: its pages, its API, and its sign-in with a one-time code.</summary>
    private static readonly string[] PortalOnly = ["/portal", "/api/v1/portal", "/api/v1/auth/otp"];

    /// <summary>The API reference and the OpenAPI description it shows.</summary>
    private static readonly string[] ApiReference = ["/docs", "/openapi"];

    /// <summary>The executive dashboard's own: its pages and its API.</summary>
    private static readonly string[] ExecutiveOnly = ["/executive", "/api/v1/executive"];

    /// <summary>
    /// The staff sign-in the executive dashboard uses, these endpoints exactly and nothing under them: the password, the
    /// authenticator code, renewing and ending the session, and the signed-in user. Not <c>/api/v1/auth/mfa/disable</c> and
    /// the other changes to an account: its address is on the internet, and an account is changed at the hospital.
    /// </summary>
    private static readonly string[] ExecutiveSignIn =
    [
        "/api/v1/auth/login",
        "/api/v1/auth/mfa",
        "/api/v1/auth/refresh",
        "/api/v1/auth/logout",
        "/api/v1/auth/me",
    ];

    public static ListenerRoute Decide(Listener listener, PathString path) => listener switch
    {
        Listener.Portal => IsRoot(path) ? ListenerRoute.ToPortalHome
            : Under(path, PortalOnly) || Under(path, Shared) || Under(path, Callbacks) ? ListenerRoute.Serve
            : ListenerRoute.NotFound,
        Listener.ApiReference => IsRoot(path) ? ListenerRoute.ToApiReferenceHome
            : Under(path, ApiReference) || path.StartsWithSegments("/api") ? ListenerRoute.Serve
            : ListenerRoute.NotFound,

        // Published to the internet by a tunnel: no public endpoint, health probe or callback either, whatever the portal's
        // address answers.
        Listener.Executive => IsRoot(path) ? ListenerRoute.ToExecutiveHome
            : Under(path, ExecutiveOnly) || IsOneOf(path, ExecutiveSignIn) ? ListenerRoute.Serve
            : ListenerRoute.NotFound,
        _ => path.StartsWithSegments("/portal") ? ListenerRoute.ToPortal
            : Under(path, PortalOnly) || Under(path, ExecutiveOnly) ? ListenerRoute.NotFound
            : Under(path, ApiReference) ? ListenerRoute.ToApiReference
            : ListenerRoute.Serve,
    };

    private static bool IsRoot(PathString path) => !path.HasValue || path == "/";

    // Whole segments only: /api/v1/radiology/reports/{id}/verify, a radiologist signing a report, is not a report check.
    private static bool Under(PathString path, string[] prefixes) => prefixes.Any(prefix => path.StartsWithSegments(prefix));

    // The path itself, with or without a closing slash (routing takes either), and nothing under it.
    private static bool IsOneOf(PathString path, string[] paths) =>
        paths.Any(p => path.Equals(new PathString(p)) || path.Equals(new PathString(p + "/")));
}

/// <summary>Which of the server's addresses a request came to, recorded by <see cref="ListenerGateMiddleware"/>.</summary>
public static class Listeners
{
    /// <summary>The address a request came to; the staff app's when nothing recorded one.</summary>
    public static Listener Of(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return http.Features.Get<ListenerFeature>()?.Listener ?? Listener.Staff;
    }

    /// <summary>
    /// The address of a connection, by the port it arrived on: the port is the server's own, while the Host header is
    /// whatever the client sent.
    /// </summary>
    public static Listener ForPort(int localPort, PlatformOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // The executive dashboard's port only while it is on, and before the API reference's, which is checked whether or
        // not the reference listens (PortProblem keeps the two apart while both do).
        return localPort == options.PortalHttpsPort ? Listener.Portal
            : options.ExecutiveDashboard.Enabled && localPort == options.ExecutiveDashboard.Port ? Listener.Executive
            : localPort == options.ApiReferencePort ? Listener.ApiReference
            : Listener.Staff;
    }

    /// <summary>
    /// What of the server listens on TCP port <paramref name="port"/>, or null when nothing does. A lab analyser or the
    /// modality worklist may not listen there: binding the port first would stop the server starting, and otherwise the
    /// listener would fail. The patient portal's port was free for them before the portal had an address of its own.
    /// </summary>
    public static string? ServerPortUse(int port, PlatformOptions options, bool apiReferenceOn)
    {
        ArgumentNullException.ThrowIfNull(options);
        return port == options.HttpsPort ? "the staff app"
            : port == options.PortalHttpsPort ? "the patient portal"
            : apiReferenceOn && port == options.ApiReferencePort ? "the API reference"
            : options.ExecutiveDashboard.Enabled && port == options.ExecutiveDashboard.Port ? "the executive dashboard"
            : options.HttpRedirectPort > 0 && port == options.HttpRedirectPort ? "the redirect from plain HTTP"
            : null;
    }

    /// <summary>The API reference is served in development, and elsewhere only when IT turns it on.</summary>
    public static bool ApiReferenceOn(PlatformOptions options, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        return environment.IsDevelopment() || options.EnableApiReference;
    }

    /// <summary>Why the configured ports cannot be used together, or null when they can.</summary>
    public static string? PortProblem(PlatformOptions options, bool apiReferenceOn)
    {
        ArgumentNullException.ThrowIfNull(options);
        var ports = new List<(string Name, int Port)>
        {
            (nameof(PlatformOptions.HttpsPort), options.HttpsPort),
            (nameof(PlatformOptions.PortalHttpsPort), options.PortalHttpsPort),
        };
        if (apiReferenceOn)
        {
            ports.Add((nameof(PlatformOptions.ApiReferencePort), options.ApiReferencePort));
        }

        if (options.ExecutiveDashboard.Enabled)
        {
            ports.Add(($"{nameof(PlatformOptions.ExecutiveDashboard)}:{nameof(ExecutiveDashboardOptions.Port)}", options.ExecutiveDashboard.Port));
        }

        if (options.HttpRedirectPort > 0)
        {
            ports.Add((nameof(PlatformOptions.HttpRedirectPort), options.HttpRedirectPort));
        }

        if (ports.FirstOrDefault(p => p.Port is < 1 or > 65535) is { Name: not null } invalid)
        {
            return $"HealthCare360:{invalid.Name} must be a port between 1 and 65535, not {invalid.Port}.";
        }

        return ports.GroupBy(p => p.Port).FirstOrDefault(g => g.Count() > 1) is { } shared
            ? $"HealthCare360:{string.Join(" and HealthCare360:", shared.Select(p => p.Name))} are {(shared.Count() == 2 ? "both" : "all")} " +
              $"{shared.Key}: each needs a port of its own."
            : null;
    }
}

/// <summary>The address a request came to (<see cref="Listeners.Of"/>).</summary>
public sealed record ListenerFeature(Listener Listener);

/// <summary>
/// Records which address a request came to, and applies <see cref="ListenerPaths"/>: what the address does not serve is a
/// 404, and portal pages asked for on the staff app's address are sent to the portal's. Runs before static files, so the
/// app shells and their assets are kept apart too. On the executive dashboard's address it also takes the visitor's
/// address from the tunnel agent's header, and refuses what did not pass Cloudflare Access when the site uses it.
/// </summary>
public sealed class ListenerGateMiddleware(RequestDelegate next, IOptions<PlatformOptions> options, IHostEnvironment environment, CloudflareAccess access)
{
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = options.Value;
        var listener = Listeners.ForPort(context.Connection.LocalPort, settings);
        context.Features.Set(new ListenerFeature(listener));

        if (listener == Listener.ApiReference)
        {
            // The reference runs third-party script: here it gets no session cookie, and can leave none behind.
            context.Request.Headers.Remove(HeaderNames.Cookie);
            context.Response.OnStarting(static state =>
            {
                ((HttpResponse)state).Headers.Remove(HeaderNames.SetCookie);
                return Task.CompletedTask;
            }, context.Response);
        }

        return listener == Listener.Executive ? ExecutiveAsync(context, settings) : Route(context, settings, listener);
    }

    /// <summary>
    /// The visitor's own address in the tunnel agent's header, its last address (a proxy adds its own at the end), or null
    /// when there is none: the request then keeps the address it came from, the server machine's own, as when IT opens the
    /// dashboard on the server to check it. Only a program on the server machine can reach this address, so the header is
    /// the agent's.
    /// </summary>
    internal static IPAddress? VisitorAddress(HttpRequest request, string? header)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }

        var last = request.Headers[header.Trim()].ToString()
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault();
        return last is not null && IPAddress.TryParse(last, out var address) ? address : null;
    }

    private async Task ExecutiveAsync(HttpContext context, PlatformOptions settings)
    {
        var executive = settings.ExecutiveDashboard;

        // Every request comes from the tunnel agent on this machine: the sign-in budgets, the audit trail and the sessions'
        // addresses go by the visitor's, which the agent names.
        if (VisitorAddress(context.Request, executive.ClientAddressHeader) is { } visitor)
        {
            context.Connection.RemoteIpAddress = visitor;
        }

        if (executive.RequiresCloudflareAccess && !await access.AdmitsAsync(context.Request, context.RequestAborted))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await Route(context, settings, Listener.Executive);
    }

    private Task Route(HttpContext context, PlatformOptions settings, Listener listener)
    {
        var request = context.Request;
        switch (ListenerPaths.Decide(listener, request.Path))
        {
            case ListenerRoute.Serve:
                return next(context);
            case ListenerRoute.ToPortal when request.Host.HasValue:
                return Redirect(context, UriHelper.BuildAbsolute("https", new HostString(request.Host.Host, settings.PortalHttpsPort), PathString.Empty, request.Path, request.QueryString));
            case ListenerRoute.ToPortalHome:
                return Redirect(context, "/portal/");
            case ListenerRoute.ToApiReference when request.Host.HasValue && Listeners.ApiReferenceOn(settings, environment)
                                                   && IPAddress.IsLoopback(context.Connection.RemoteIpAddress ?? IPAddress.None):
                return Redirect(context, UriHelper.BuildAbsolute("https", new HostString(request.Host.Host, settings.ApiReferencePort), PathString.Empty, request.Path, request.QueryString));
            case ListenerRoute.ToApiReferenceHome:
                return Redirect(context, "/docs");
            case ListenerRoute.ToExecutiveHome:
                return Redirect(context, "/executive/");
            default:
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
        }
    }

    // Temporary, so a browser does not remember it if IT later moves the portal to another port.
    private static Task Redirect(HttpContext context, string location)
    {
        context.Response.StatusCode = StatusCodes.Status302Found;
        context.Response.Headers.Location = location;
        return Task.CompletedTask;
    }
}

public static class ListenerGateExtensions
{
    /// <summary>
    /// Keeps the staff app, the patient portal, the API reference and the executive dashboard on addresses of their own
    /// (<see cref="ListenerPaths"/>). Call after <c>UseHospitalSecurityHeaders</c>, so its redirects and refusals carry them,
    /// and before static files, the rate limiter and authentication, which go by the visitor's address it sets.
    /// </summary>
    public static IApplicationBuilder UseListenerGate(this IApplicationBuilder app) => app.UseMiddleware<ListenerGateMiddleware>();
}
