using System.Reflection;
using System.Security.Claims;
using HyFib.HealthCare360.Platform.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.ArchitectureTests;

/// <summary>
/// Every method of a hub that lets callers connect without signing in says itself who may call it, with an
/// <see cref="AuthorizeAttribute"/> of its own: <c>[Authorize]</c>, or <see cref="AnyCallerAttribute"/> for a method that
/// finds its caller itself, which is on a reviewed list, as anonymous endpoints are (<see cref="EndpointAuthorizationTests"/>).
/// SignalR reads that form alike in ASP.NET Core 10 and 11, and nothing else on a hub method: on 10, a method without one is
/// open to every caller; on 11, it is held to the fallback policy (signed-in users only) if it has any attribute at all,
/// as every async method does, and left open if it has none; neither reads <c>[AllowAnonymous]</c> on a method. These tests
/// read the declarations, so they fail on the runtime CI uses (10) for a method that only another runtime would treat
/// differently.
/// </summary>
public sealed class HubMethodAuthorizationTests
{
    /// <summary>Hub methods anyone connected may call, signed in or not: each must find its caller itself.</summary>
    private static readonly string[] AnyCaller =
    [
        // A video consultation guest has the link's token and no account. Joining checks the token, or the re-join credential
        // the browser was given, and failed joins are limited per link and per address (GuestJoinLimiter). Every other call
        // needs the seat that join gave the connection, and those in the call need the seat admitted, checked in the database
        // at each call; with no seat, leaving does nothing.
        "TelehealthHub.JoinAsGuest",
        "TelehealthHub.Refresh",
        "TelehealthHub.SendOffer",
        "TelehealthHub.SendAnswer",
        "TelehealthHub.SendIceCandidate",
        "TelehealthHub.SendChat",
        "TelehealthHub.ChangeMediaMode",
        "TelehealthHub.ReportQuality",
        "TelehealthHub.Leave",
    ];

    private static readonly Lazy<IReadOnlyList<RouteEndpoint>> Endpoints = new(() =>
        [.. ((IEndpointRouteBuilder)EndpointAuthorizationTests.App.Value).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()]);

    /// <summary>The hubs the server maps, and whether their endpoints let a caller connect without signing in.</summary>
    private static readonly Lazy<IReadOnlyList<(Type Hub, bool Anonymous)>> Hubs = new(() =>
        [.. Endpoints.Value
            .Where(e => e.Metadata.GetMetadata<HubMetadata>() is not null)
            .GroupBy(e => e.Metadata.GetMetadata<HubMetadata>()!.HubType)
            .Select(hub => (hub.Key, hub.Any(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)))]);

    [Fact]
    public void Every_method_of_a_hub_that_lets_callers_in_without_signing_in_says_who_may_call_it()
    {
        var undeclared = HubMethods(anonymousHubsOnly: true)
            .Where(m => !m.Method.GetCustomAttributes<AuthorizeAttribute>(inherit: true).Any())
            .Select(m => m.Key).Order().ToList();

        undeclared.ShouldBeEmpty(
            "These hub methods state no authorization of their own, so who may call them depends on the runtime: anyone on " +
            "ASP.NET Core 10; on 11, signed-in users only if the method has any attribute (every async method does), else " +
            "anyone. Add [Authorize], or [AnyCaller] together with an entry in this test's reviewed list:\n" + string.Join('\n', undeclared));
    }

    [Fact]
    public void No_hub_method_relies_on_authorization_that_SignalR_reads_in_one_version_only_or_not_at_all()
    {
        // [AllowAnonymous] is read on no hub method; IAuthorizationRequirementData, and IAuthorizeData that is not an
        // AuthorizeAttribute, only from ASP.NET Core 11.
        var misleading = HubMethods(anonymousHubsOnly: false)
            .SelectMany(m => m.Method.GetCustomAttributes(inherit: true)
                .Where(a => a is IAllowAnonymous or IAuthorizationRequirementData || (a is IAuthorizeData && a is not AuthorizeAttribute))
                .Select(a => $"{m.Key}: [{a.GetType().Name}]"))
            .Order().ToList();

        misleading.ShouldBeEmpty(
            "SignalR does not read these on a hub method alike in every version. Use [Authorize] (with a policy), or " +
            "[AnyCaller] for a method anyone may call:\n" + string.Join('\n', misleading));
    }

    [Fact]
    public async Task Only_the_reviewed_hub_methods_are_open_to_callers_who_are_not_signed_in()
    {
        var services = EndpointAuthorizationTests.App.Value.Services;
        var policies = services.GetRequiredService<IAuthorizationPolicyProvider>();
        await using var scope = services.CreateAsyncScope();
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        var notSignedIn = new ClaimsPrincipal(new ClaimsIdentity());

        // Each method's own policy, as SignalR combines it, decided for a caller who has not signed in.
        var open = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, method) in HubMethods(anonymousHubsOnly: true))
        {
            var declared = method.GetCustomAttributes<AuthorizeAttribute>(inherit: true).ToList();
            if (declared.Count > 0
                && (await authorization.AuthorizeAsync(notSignedIn, resource: null, (await AuthorizationPolicy.CombineAsync(policies, declared))!)).Succeeded)
            {
                open.Add(key);
            }
        }

        var unreviewed = open.Except(AnyCaller, StringComparer.Ordinal).Order().ToList();
        var stale = AnyCaller.Except(open, StringComparer.Ordinal).Order().ToList();
        unreviewed.ShouldBeEmpty($"Not in the reviewed list {nameof(AnyCaller)}; add them only after checking each finds its caller itself:\n" + string.Join('\n', unreviewed));
        stale.ShouldBeEmpty($"In {nameof(AnyCaller)} but not open to callers who are not signed in; remove them from the list:\n" + string.Join('\n', stale));
    }

    [Fact]
    public void Only_hub_methods_name_the_any_caller_policy()
    {
        // On an endpoint it would let anyone in without AllowAnonymous(), which EndpointAuthorizationTests reviews.
        var endpoints = Endpoints.Value
            .Where(e => e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy == AnyCallerAttribute.PolicyName))
            .Select(e => e.DisplayName ?? e.RoutePattern.RawText).Order().ToList();

        endpoints.ShouldBeEmpty("These endpoints name the any-caller policy, which is for hub methods only:\n" + string.Join('\n', endpoints));
    }

    /// <summary>
    /// The methods SignalR lets a client call on each hub, found as SignalR finds them (its HubReflectionHelper, the same in
    /// ASP.NET Core 10 and 11): public instance methods, less property accessors, <c>Dispose</c>, and the methods of
    /// <see cref="object"/> and of <see cref="Hub"/> itself (<c>OnConnectedAsync</c> and the like, overridden or not).
    /// </summary>
    private static IEnumerable<(string Key, MethodInfo Method)> HubMethods(bool anonymousHubsOnly) =>
        Hubs.Value.Where(h => h.Anonymous || !anonymousHubsOnly).SelectMany(h =>
        {
            var dispose = h.Hub.GetInterfaceMap(typeof(IDisposable)).TargetMethods;
            return h.Hub.GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .Except(dispose)
                .Where(method => method.GetBaseDefinition().DeclaringType is { } declaring
                                 && declaring != typeof(object)
                                 && !method.IsSpecialName
                                 && (declaring.IsGenericType ? declaring.GetGenericTypeDefinition() : declaring) != typeof(Hub))
                .Select(method => ($"{h.Hub.Name}.{method.Name}", method));
        });
}
