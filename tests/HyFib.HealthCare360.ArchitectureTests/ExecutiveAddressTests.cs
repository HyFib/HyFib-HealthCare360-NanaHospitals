using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;

namespace HyFib.HealthCare360.ArchitectureTests;

/// <summary>
/// ASVS V3.5.4: a tunnel publishes the executive dashboard's address to the internet, so it answers for the dashboard alone
/// (<see cref="ListenerPaths"/>): the dashboard's own endpoints, each of which needs its permission, and the five of the staff
/// sign-in it uses. Nothing else answers there, not even what the patient portal's address leaves open to anyone, and the
/// dashboard answers on no address the hospital's network reaches.
/// </summary>
public sealed class ExecutiveAddressTests
{
    private static readonly string[] SignIn =
        ["/api/v1/auth/login", "/api/v1/auth/logout", "/api/v1/auth/me", "/api/v1/auth/mfa", "/api/v1/auth/refresh"];

    [Fact]
    public void Every_endpoint_of_the_executive_dashboard_answers_on_its_address_alone()
    {
        var own = Endpoints().Where(e => e.NeedsDashboard).Select(e => e.Route).Distinct().Order().ToList();

        own.ShouldNotBeEmpty("the executive dashboard's endpoints");
        own.Where(route => ListenerPaths.Decide(Listener.Executive, route) != ListenerRoute.Serve)
            .ShouldBeEmpty("These endpoints of the executive dashboard do not answer on its address: put them under /api/v1/executive");
        own.Where(route => ListenerPaths.Decide(Listener.Staff, route) != ListenerRoute.NotFound || ListenerPaths.Decide(Listener.Portal, route) != ListenerRoute.NotFound)
            .ShouldBeEmpty("These endpoints of the executive dashboard answer on another app's address too (ListenerPaths)");
    }

    [Fact]
    public void Nothing_answers_on_the_executive_dashboards_address_without_its_permission_but_the_sign_in()
    {
        var others = Endpoints()
            .Where(e => !e.NeedsDashboard && ListenerPaths.Decide(Listener.Executive, e.Route) == ListenerRoute.Serve)
            .Select(e => e.Route).Distinct().Order().ToList();

        others.ShouldBe(SignIn, ignoreOrder: false,
            "The executive dashboard's address is on the internet. Only its own endpoints, each with RequirePermission(PlatformPermissions.ExecutiveDashboard), " +
            "and the sign-in it uses may answer there");
    }

    /// <summary>Each endpoint, and whether it needs the dashboard's permission itself: as one of several, any of which will do, does not count.</summary>
    private static IEnumerable<(string Route, bool NeedsDashboard)> Endpoints() =>
        ((IEndpointRouteBuilder)EndpointAuthorizationTests.App.Value).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(endpoint => (
                "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/'),
                endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null
                && endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
                    .Any(a => a.Policy == PermissionPolicyProvider.Prefix + PlatformPermissions.ExecutiveDashboard)));
}
