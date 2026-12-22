using System.Net;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// ASVS V3.5.4: the staff app, the patient portal, the API reference and the executive dashboard each have an address of
/// their own, and each address serves only its own app (<see cref="ListenerPaths"/>).
/// </summary>
public sealed class ListenerPathsTests
{
    [Theory]
    [InlineData("/portal/")]
    [InlineData("/portal/bills/0199b0c4-4b1c-7c3e-9d2f-2a1b3c4d5e6f")]
    [InlineData("/portal/assets/index-1a2b.js")]
    [InlineData("/api/v1/portal/profiles")]
    [InlineData("/api/v1/auth/otp/request")]
    [InlineData("/api/v1/auth/refresh")]
    [InlineData("/api/v1/auth/logout")]
    [InlineData("/api/v1/public/unsubscribe/abc")]
    [InlineData("/api/v1/public/rate-list/0199b0c4-4b1c-7c3e-9d2f-2a1b3c4d5e6f")]
    [InlineData("/api/v1/radiology/reports/verify/ABC123")]
    [InlineData("/api/v1/system/info")]
    [InlineData("/hubs/telehealth/negotiate")]
    [InlineData("/health/live")]
    public void The_portals_address_serves_the_portal_and_what_it_shares_with_the_staff_app(string path) =>
        ListenerPaths.Decide(Listener.Portal, path).ShouldBe(ListenerRoute.Serve);

    // The portal's address is the one a hospital opens to the internet (DEPLOYMENT.md), so what services outside it call
    // answers there: the ABDM gateway, providers pushing records, consent managers and the webhooks.
    [Theory]
    [InlineData("/api/v3/hip/token/on-generate-token")]
    [InlineData("/api/v3/link/on_carecontext")]
    [InlineData("/api/v3/hip/patient/care-context/discover")]
    [InlineData("/api/v3/consent/request/hip/notify")]
    [InlineData("/api/v3/hip/health-information/request")]
    [InlineData("/api/v3/hiu/consent/request/on-init")]
    [InlineData("/api/v3/hiu/health-information/transfer")]
    [InlineData("/api/v1/consent-managers/cm-one/events")]
    [InlineData("/api/v1/billing/webhooks/payment-gateway")]
    [InlineData("/api/v1/integrations/webhooks/whatsapp/")]
    [InlineData("/api/v1/rpm/ingest")]
    public void What_services_outside_the_hospital_call_answers_on_the_portals_address_and_the_staff_apps(string path)
    {
        ListenerPaths.Decide(Listener.Portal, path).ShouldBe(ListenerRoute.Serve);
        ListenerPaths.Decide(Listener.Staff, path).ShouldBe(ListenerRoute.Serve);
    }

    // An app's SMART authorization hands the staff member to the staff app's sign-in, and the FHIR API reads as a staff
    // account: neither may answer where the portal's third-party script runs. Nor may the staff screens behind ABDM and
    // consent managers.
    [Theory]
    [InlineData("/oauth2/authorize")]
    [InlineData("/oauth2/token")]
    [InlineData("/oauth2/introspect")]
    [InlineData("/fhir/r4/.well-known/smart-configuration")]
    [InlineData("/fhir/r4/Patient")]
    [InlineData("/smart/authorize")]
    [InlineData("/api/v1/smart/authorize")]
    [InlineData("/api/v1/abdm/links")]
    [InlineData("/api/v1/privacy/consent-managers")]
    [InlineData("/api/v3x/hip/token/on-generate-token")]
    public void The_fhir_api_smart_sign_in_and_the_staff_screens_of_abdm_and_consent_managers_answer_on_the_staff_apps_address_only(string path)
    {
        ListenerPaths.Decide(Listener.Portal, path).ShouldBe(ListenerRoute.NotFound);
        ListenerPaths.Decide(Listener.Staff, path).ShouldBe(ListenerRoute.Serve);
    }

    [Theory]
    [InlineData("/index.html")]
    [InlineData("/assets/index-1a2b.js")]
    [InlineData("/billing/bills")]
    [InlineData("/api/v1/auth/login")]
    [InlineData("/api/v1/auth/mfa")]
    [InlineData("/api/v1/auth/me")]
    [InlineData("/api/v1/admin/users")]
    [InlineData("/api/v1/settings/public")]
    [InlineData("/api/v1/radiology/reports/0199b0c4-4b1c-7c3e-9d2f-2a1b3c4d5e6f/verify")]
    [InlineData("/api/v1/portalx")]
    [InlineData("/portalx")]
    [InlineData("/hubs/events")]
    [InlineData("/docs")]
    [InlineData("/openapi/v1.json")]
    [InlineData("/iclock/cdata")]
    [InlineData("/fhir/r4/metadata")]
    public void Nothing_of_the_staff_apps_answers_on_the_portals_address(string path) =>
        ListenerPaths.Decide(Listener.Portal, path).ShouldBe(ListenerRoute.NotFound);

    [Fact]
    public void The_portals_address_opens_on_the_portal() =>
        ListenerPaths.Decide(Listener.Portal, "/").ShouldBe(ListenerRoute.ToPortalHome);

    [Theory]
    [InlineData("/portal")]
    [InlineData("/portal/")]
    [InlineData("/portal/feedback/abc")]
    [InlineData("/portal/assets/index-1a2b.js")]
    public void Portal_pages_asked_for_on_the_staff_apps_address_go_to_the_portals(string path) =>
        ListenerPaths.Decide(Listener.Staff, path).ShouldBe(ListenerRoute.ToPortal);

    [Theory]
    [InlineData("/api/v1/portal/profiles")]
    [InlineData("/api/v1/auth/otp/request")]
    [InlineData("/api/v1/auth/otp/verify")]
    public void The_staff_apps_address_does_not_serve_the_portals_own_api(string path) =>
        ListenerPaths.Decide(Listener.Staff, path).ShouldBe(ListenerRoute.NotFound);

    [Theory]
    [InlineData("/")]
    [InlineData("/billing/bills")]
    [InlineData("/assets/index-1a2b.js")]
    [InlineData("/api/v1/auth/login")]
    [InlineData("/api/v1/auth/refresh")]
    [InlineData("/api/v1/public/doctors/")]
    [InlineData("/api/v1/radiology/reports/0199b0c4-4b1c-7c3e-9d2f-2a1b3c4d5e6f/verify")]
    [InlineData("/hubs/events")]
    [InlineData("/hubs/telehealth")]
    [InlineData("/iclock/cdata")]
    [InlineData("/fhir/r4/metadata")]
    public void The_staff_apps_address_serves_everything_else(string path) =>
        ListenerPaths.Decide(Listener.Staff, path).ShouldBe(ListenerRoute.Serve);

    [Theory]
    [InlineData("/docs")]
    [InlineData("/openapi/v1.json")]
    public void The_api_reference_asked_for_on_the_staff_apps_address_goes_to_its_own(string path) =>
        ListenerPaths.Decide(Listener.Staff, path).ShouldBe(ListenerRoute.ToApiReference);

    [Theory]
    [InlineData("/docs", ListenerRoute.Serve)]
    [InlineData("/docs/scalar.js", ListenerRoute.Serve)]
    [InlineData("/openapi/v1.json", ListenerRoute.Serve)]
    [InlineData("/api/v1/patients", ListenerRoute.Serve)]
    [InlineData("/", ListenerRoute.ToApiReferenceHome)]
    [InlineData("/portal/", ListenerRoute.NotFound)]
    [InlineData("/index.html", ListenerRoute.NotFound)]
    [InlineData("/hubs/events", ListenerRoute.NotFound)]
    public void The_api_references_address_serves_the_reference_and_the_api_it_describes(string path, ListenerRoute route) =>
        ListenerPaths.Decide(Listener.ApiReference, path).ShouldBe(route);

    // A tunnel publishes this address to the internet: the dashboard's pages and API, and the sign-in it uses.
    [Theory]
    [InlineData("/executive")]
    [InlineData("/executive/")]
    [InlineData("/executive/assets/index-1a2b.js")]
    [InlineData("/executive/manifest.webmanifest")]
    [InlineData("/api/v1/executive/kpis")]
    [InlineData("/api/v1/executive/facilities")]
    [InlineData("/api/v1/auth/login")]
    [InlineData("/api/v1/auth/login/")]
    [InlineData("/api/v1/auth/mfa")]
    [InlineData("/api/v1/auth/refresh")]
    [InlineData("/api/v1/auth/logout")]
    [InlineData("/api/v1/auth/me")]
    public void The_executive_dashboards_address_serves_the_dashboard_and_its_sign_in(string path) =>
        ListenerPaths.Decide(Listener.Executive, path).ShouldBe(ListenerRoute.Serve);

    [Theory]
    [InlineData("/index.html")]
    [InlineData("/assets/index-1a2b.js")]
    [InlineData("/analytics/executive")]
    [InlineData("/executivex")]
    [InlineData("/api/v1/executivex")]
    [InlineData("/api/v1/analytics/kpis")]
    [InlineData("/api/v1/patients")]
    [InlineData("/api/v1/admin/users")]
    [InlineData("/api/v1/auth/mfa/setup")]
    [InlineData("/api/v1/auth/mfa/disable")]
    [InlineData("/api/v1/auth/password")]
    [InlineData("/api/v1/auth/unlock")]
    [InlineData("/api/v1/auth/otp/request")]
    [InlineData("/api/v1/system/info")]
    [InlineData("/api/v1/public/doctors")]
    [InlineData("/api/v1/portal/profiles")]
    [InlineData("/api/v1/billing/webhooks/payment-gateway")]
    [InlineData("/api/v3/hip/token/on-generate-token")]
    [InlineData("/portal/")]
    [InlineData("/hubs/events")]
    [InlineData("/hubs/telehealth")]
    [InlineData("/health/live")]
    [InlineData("/docs")]
    [InlineData("/openapi/v1.json")]
    [InlineData("/fhir/r4/metadata")]
    [InlineData("/iclock/cdata")]
    public void Nothing_else_answers_on_the_executive_dashboards_address(string path) =>
        ListenerPaths.Decide(Listener.Executive, path).ShouldBe(ListenerRoute.NotFound);

    [Fact]
    public void The_executive_dashboards_address_opens_on_the_dashboard() =>
        ListenerPaths.Decide(Listener.Executive, "/").ShouldBe(ListenerRoute.ToExecutiveHome);

    [Theory]
    [InlineData(Listener.Staff)]
    [InlineData(Listener.Portal)]
    public void The_executive_dashboard_answers_on_no_address_the_hospitals_network_reaches(Listener listener)
    {
        ListenerPaths.Decide(listener, "/executive/").ShouldBe(ListenerRoute.NotFound);
        ListenerPaths.Decide(listener, "/api/v1/executive/kpis").ShouldBe(ListenerRoute.NotFound);
    }

    [Fact]
    public void An_address_is_told_by_the_port_it_listens_on_not_by_what_the_client_says()
    {
        var options = new PlatformOptions();

        Listeners.ForPort(7360, options).ShouldBe(Listener.Staff);
        Listeners.ForPort(7361, options).ShouldBe(Listener.Portal);
        Listeners.ForPort(7362, options).ShouldBe(Listener.ApiReference);
        Listeners.ForPort(8080, options).ShouldBe(Listener.Staff);
        Listeners.ForPort(7363, options).ShouldBe(Listener.Staff, "nothing listens there while the executive dashboard is off");
        Listeners.ForPort(7363, Executive()).ShouldBe(Listener.Executive);
    }

    [Fact]
    public void Each_address_needs_a_port_of_its_own()
    {
        Listeners.PortProblem(new PlatformOptions(), apiReferenceOn: true).ShouldBeNull();
        Listeners.PortProblem(new PlatformOptions { PortalHttpsPort = 7360 }, apiReferenceOn: false)
            .ShouldBe("HealthCare360:HttpsPort and HealthCare360:PortalHttpsPort are both 7360: each needs a port of its own.");
        Listeners.PortProblem(new PlatformOptions { HttpRedirectPort = 7361 }, apiReferenceOn: false).ShouldNotBeNull();
        Listeners.PortProblem(new PlatformOptions { PortalHttpsPort = 0 }, apiReferenceOn: false)
            .ShouldBe("HealthCare360:PortalHttpsPort must be a port between 1 and 65535, not 0.");

        // The reference's port is only listened on while the reference is on.
        Listeners.PortProblem(new PlatformOptions { ApiReferencePort = 7361 }, apiReferenceOn: false).ShouldBeNull();
        Listeners.PortProblem(new PlatformOptions { ApiReferencePort = 7361 }, apiReferenceOn: true).ShouldNotBeNull();

        // Nor is the executive dashboard's while it is off.
        Listeners.PortProblem(Executive(enabled: false, port: 7361), apiReferenceOn: false).ShouldBeNull();
        Listeners.PortProblem(Executive(), apiReferenceOn: true).ShouldBeNull();
        Listeners.PortProblem(Executive(port: 7361), apiReferenceOn: false)
            .ShouldBe("HealthCare360:PortalHttpsPort and HealthCare360:ExecutiveDashboard:Port are both 7361: each needs a port of its own.");
        Listeners.PortProblem(Executive(port: 0), apiReferenceOn: false)
            .ShouldBe("HealthCare360:ExecutiveDashboard:Port must be a port between 1 and 65535, not 0.");
    }

    [Theory]
    [InlineData(7360, "the staff app")]
    [InlineData(7361, "the patient portal")]
    [InlineData(7362, "the API reference")]
    [InlineData(5100, null)]
    [InlineData(0, null)]
    public void Names_the_part_of_the_server_that_listens_on_a_port(int port, string? use) =>
        Listeners.ServerPortUse(port, new PlatformOptions(), apiReferenceOn: true).ShouldBe(use);

    [Fact]
    public void Names_only_the_ports_the_server_listens_on_with_its_settings()
    {
        Listeners.ServerPortUse(8443, new PlatformOptions { PortalHttpsPort = 8443 }, apiReferenceOn: false).ShouldBe("the patient portal");
        Listeners.ServerPortUse(7361, new PlatformOptions { PortalHttpsPort = 8443 }, apiReferenceOn: false).ShouldBeNull();

        // The API reference's port while the reference is on, and the redirect from plain HTTP's when IT gives it one.
        Listeners.ServerPortUse(7362, new PlatformOptions(), apiReferenceOn: false).ShouldBeNull();
        Listeners.ServerPortUse(80, new PlatformOptions(), apiReferenceOn: false).ShouldBeNull();
        Listeners.ServerPortUse(80, new PlatformOptions { HttpRedirectPort = 80 }, apiReferenceOn: false).ShouldBe("the redirect from plain HTTP");

        Listeners.ServerPortUse(7363, new PlatformOptions(), apiReferenceOn: false).ShouldBeNull();
        Listeners.ServerPortUse(7363, Executive(), apiReferenceOn: false).ShouldBe("the executive dashboard");
    }

    [Fact]
    public async Task A_portal_page_asked_for_on_the_staff_apps_address_is_sent_to_the_same_page_on_the_portals()
    {
        var context = Request(7360, "[::1]:7360", "/portal/feedback/abc", "?kiosk=true");

        (await RunAsync(context)).ShouldBeFalse();

        context.Response.StatusCode.ShouldBe(StatusCodes.Status302Found);
        context.Response.Headers.Location.ToString().ShouldBe("https://[::1]:7361/portal/feedback/abc?kiosk=true");
    }

    [Fact]
    public async Task What_an_address_does_not_serve_is_not_found()
    {
        var context = Request(7361, "hc360-server:7361", "/api/v1/auth/login");

        (await RunAsync(context)).ShouldBeFalse();

        context.Response.StatusCode.ShouldBe(StatusCodes.Status404NotFound);
    }

    [Fact]
    public async Task The_abdm_gateways_callback_on_the_portals_address_goes_on_to_the_server()
    {
        var context = Request(7361, "hc360-server:7361", "/api/v3/hip/token/on-generate-token");

        (await RunAsync(context)).ShouldBeTrue();

        Listeners.Of(context).ShouldBe(Listener.Portal);
    }

    [Fact]
    public async Task The_address_is_recorded_for_the_rest_of_the_request()
    {
        var context = Request(7361, "hc360-server:7361", "/api/v1/portal/profiles");

        (await RunAsync(context)).ShouldBeTrue();

        Listeners.Of(context).ShouldBe(Listener.Portal);
        Listeners.Of(new DefaultHttpContext()).ShouldBe(Listener.Staff);
    }

    [Fact]
    public async Task The_api_references_address_takes_no_cookies()
    {
        var context = Request(7362, "localhost:7362", "/api/v1/auth/refresh");
        context.Request.Headers.Cookie = "hc360_rt=a-staff-session";

        (await RunAsync(context)).ShouldBeTrue();

        context.Request.Cookies.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("127.0.0.1", "Production", true, StatusCodes.Status302Found)]
    [InlineData("10.20.0.5", "Production", true, StatusCodes.Status404NotFound)]
    [InlineData("127.0.0.1", "Production", false, StatusCodes.Status404NotFound)]
    [InlineData("127.0.0.1", "Development", false, StatusCodes.Status302Found)]
    public async Task The_api_reference_on_the_staff_apps_address_is_sent_on_only_while_it_is_on_and_from_the_server_machine(
        string client, string environment, bool enabled, int status)
    {
        var context = Request(7360, "localhost:7360", "/docs");
        context.Connection.RemoteIpAddress = IPAddress.Parse(client);

        (await RunAsync(context, environment, enabled)).ShouldBeFalse();

        context.Response.StatusCode.ShouldBe(status);
        if (status == StatusCodes.Status302Found)
        {
            context.Response.Headers.Location.ToString().ShouldBe("https://localhost:7362/docs");
        }
    }

    [Fact]
    public async Task The_executive_dashboards_address_opens_the_dashboard_and_serves_nothing_else()
    {
        var home = Request(7363, "dashboard.example.org", "/");
        (await RunAsync(home, executive: new ExecutiveDashboardOptions { Enabled = true })).ShouldBeFalse();
        home.Response.StatusCode.ShouldBe(StatusCodes.Status302Found);
        home.Response.Headers.Location.ToString().ShouldBe("/executive/");

        var staff = Request(7363, "dashboard.example.org", "/api/v1/patients");
        (await RunAsync(staff, executive: new ExecutiveDashboardOptions { Enabled = true })).ShouldBeFalse();
        staff.Response.StatusCode.ShouldBe(StatusCodes.Status404NotFound);

        var figures = Request(7363, "dashboard.example.org", "/api/v1/executive/kpis");
        (await RunAsync(figures, executive: new ExecutiveDashboardOptions { Enabled = true })).ShouldBeTrue();
        Listeners.Of(figures).ShouldBe(Listener.Executive);
    }

    // The tunnel agent runs on the server, so without its header every visitor would share one sign-in budget and the audit
    // trail would show the server's own address.
    [Theory]
    [InlineData("CF-Connecting-IP", "CF-Connecting-IP", "203.0.113.7", "203.0.113.7")]
    [InlineData("CF-Connecting-IP", "CF-Connecting-IP", "2001:db8::7", "2001:db8::7")]
    [InlineData("X-Forwarded-For", "X-Forwarded-For", "198.51.100.9, 203.0.113.7", "203.0.113.7")]
    [InlineData("CF-Connecting-IP", "X-Forwarded-For", "203.0.113.7", "127.0.0.1")]
    [InlineData("CF-Connecting-IP", "CF-Connecting-IP", "unknown", "127.0.0.1")]
    [InlineData("", "CF-Connecting-IP", "203.0.113.7", "127.0.0.1")]
    public async Task A_request_to_the_executive_dashboard_is_from_the_visitor_the_tunnel_names(
        string setting, string header, string value, string expected)
    {
        var context = Request(7363, "dashboard.example.org", "/api/v1/auth/login");
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Headers[header] = value;

        (await RunAsync(context, executive: new ExecutiveDashboardOptions { Enabled = true, ClientAddressHeader = setting })).ShouldBeTrue();

        context.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse(expected));
    }

    // Anyone on the hospital's network can send the header to the other addresses, so there it says nothing.
    [Theory]
    [InlineData(7360, "/api/v1/auth/login")]
    [InlineData(7361, "/api/v1/auth/otp/request")]
    public async Task The_tunnels_header_names_nobody_on_the_other_addresses(int port, string path)
    {
        var context = Request(port, $"hc360-server:{port}", path);
        context.Connection.RemoteIpAddress = IPAddress.Parse("10.20.0.5");
        context.Request.Headers["CF-Connecting-IP"] = "203.0.113.7";

        (await RunAsync(context, executive: new ExecutiveDashboardOptions { Enabled = true })).ShouldBeTrue();

        context.Connection.RemoteIpAddress.ShouldBe(IPAddress.Parse("10.20.0.5"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/executive/")]
    [InlineData("/api/v1/auth/login")]
    public async Task With_cloudflare_access_in_front_a_request_that_did_not_pass_it_gets_nothing(string path)
    {
        const string audience = "4714c1358e65fe4b408ad6d432a5f878f08194bdb4752441fd56faefa9b2b6f2";
        var context = Request(7363, "dashboard.example.org", path);

        (await RunAsync(context, executive: new ExecutiveDashboardOptions
        {
            Enabled = true,
            CloudflareAccessTeamDomain = "nanahospitals.cloudflareaccess.com",
            CloudflareAccessAudience = audience,
        })).ShouldBeFalse();

        context.Response.StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
    }

    private static PlatformOptions Executive(bool enabled = true, int port = ExecutiveDashboardOptions.DefaultPort) =>
        new() { ExecutiveDashboard = new ExecutiveDashboardOptions { Enabled = enabled, Port = port } };

    private static DefaultHttpContext Request(int port, string host, string path, string query = "")
    {
        var context = new DefaultHttpContext();
        context.Connection.LocalPort = port;
        context.Request.Host = new HostString(host);
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(query);
        return context;
    }

    /// <summary>Runs the gate; true when it passed the request on.</summary>
    private static async Task<bool> RunAsync(
        HttpContext context, string environment = "Development", bool enableApiReference = false, ExecutiveDashboardOptions? executive = null)
    {
        var options = Options.Create(new PlatformOptions { EnableApiReference = enableApiReference, ExecutiveDashboard = executive ?? new() });
        var reached = false;
        var gate = new ListenerGateMiddleware(
            _ =>
            {
                reached = true;
                return Task.CompletedTask;
            },
            options,
            new TestEnvironment(environment),
            new CloudflareAccess(Substitute.For<IHttpClientFactory>(), options, TimeProvider.System, NullLogger<CloudflareAccess>.Instance));

        await gate.InvokeAsync(context);
        return reached;
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "HC360";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
