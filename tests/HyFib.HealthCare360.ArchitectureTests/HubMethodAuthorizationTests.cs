using System.Reflection;
using System.Security.Claims;
using HyFib.HealthCare360.Modules.VirtualCare.Hubs;
using HyFib.HealthCare360.Platform.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.ArchitectureTests;

/// <summary>
/// Every method of a hub that takes connections from anyone says who may call it, as every endpoint does
/// (<see cref="EndpointAuthorizationTests"/>): <see cref="AllowAnonymousHubCallAttribute"/> for a method that checks its
/// caller itself, or <see cref="AuthorizeAttribute"/>. A method that says neither is checked differently on each runtime:
/// never up to .NET 10; from .NET 11 against the server's fallback policy (sign-in) when it is async, and never when it is
/// not. The methods open to anyone are a reviewed list, like the anonymous endpoints. On a hub whose connection needs
/// sign-in, every call already comes from a signed-in user.
/// </summary>
public sealed class HubMethodAuthorizationTests
{
    /// <summary>Hub methods a connection with no sign-in may call. Each checks its caller itself.</summary>
    private static readonly string[] OpenToAnyone =
    [
        // Video consultations (TEL-02/03/05): guests join with the link sent to them, without signing in. Joining checks the
        // link, or the signed-in caller's own permission, and refuses in words the apps act on (the portal asks a patient
        // whose sign-in has lapsed to sign in again). Every other call checks the seat that a join gave the connection, and
        // leaving gives up only that seat (TelehealthHubAuthorizationTests).
        "TelehealthHub.Admit",
        "TelehealthHub.ChangeMediaMode",
        "TelehealthHub.Decline",
        "TelehealthHub.JoinAsClinician",
        "TelehealthHub.JoinAsGuest",
        "TelehealthHub.JoinAsPatient",
        "TelehealthHub.Leave",
        "TelehealthHub.Refresh",
        "TelehealthHub.ReportQuality",
        "TelehealthHub.SendAnswer",
        "TelehealthHub.SendChat",
        "TelehealthHub.SendIceCandidate",
        "TelehealthHub.SendOffer",
    ];

    /// <summary>The server's hubs, and whether their connection is open to anyone (the hub's own attributes).</summary>
    private static readonly Lazy<IReadOnlyList<(Type Hub, bool OpenToAnyone)>> Hubs = new(() =>
    [
        .. ((IEndpointRouteBuilder)EndpointAuthorizationTests.App.Value).DataSources
            .SelectMany(source => source.Endpoints)
            .Where(endpoint => endpoint.Metadata.GetMetadata<HubMetadata>() is not null)
            .GroupBy(endpoint => endpoint.Metadata.GetMetadata<HubMetadata>()!.HubType)
            .Select(hub => (hub.Key, hub.Any(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null))),
    ]);

    [Fact]
    public void The_hubs_are_found_with_who_may_connect()
    {
        Hubs.Value.ShouldContain((typeof(TelehealthHub), true));
        Hubs.Value.ShouldContain((typeof(EventsHub), false));
    }

    [Fact]
    public void Every_method_of_a_hub_open_to_anyone_says_who_may_call_it() =>
        Hubs.Value.Where(hub => hub.OpenToAnyone)
            .SelectMany(hub => HubMethods.Of(hub.Hub)
                .Where(method => !method.GetCustomAttributes<AuthorizeAttribute>(inherit: true).Any())
                .Select(method => Key(hub.Hub, method)))
            .ShouldBeEmpty("Say who may call each: [AllowAnonymousHubCall] if the method checks its caller itself, else [Authorize].");

    [Fact]
    public void Only_the_reviewed_hub_methods_are_open_to_anyone() =>
        Hubs.Value
            .SelectMany(hub => HubMethods.Of(hub.Hub)
                .Where(method => method.IsDefined(typeof(AllowAnonymousHubCallAttribute), inherit: true))
                .Select(method => Key(hub.Hub, method)))
            .ShouldBe(OpenToAnyone, ignoreOrder: true);

    [Fact]
    public void No_hub_method_says_AllowAnonymous_which_SignalR_reads_on_no_method() =>
        Hubs.Value
            .SelectMany(hub => HubMethods.Of(hub.Hub)
                .Where(method => method.GetCustomAttributes(inherit: true).OfType<IAllowAnonymous>().Any())
                .Select(method => Key(hub.Hub, method)))
            .ShouldBeEmpty("SignalR never reads [AllowAnonymous] on a hub method: say [AllowAnonymousHubCall].");

    [Fact]
    public async Task The_policy_of_a_hub_call_open_to_anyone_lets_through_hub_calls_and_no_request()
    {
        using var scope = EndpointAuthorizationTests.App.Value.Services.CreateScope();
        var services = scope.ServiceProvider;
        var policy = (await services.GetRequiredService<IAuthorizationPolicyProvider>().GetPolicyAsync(AllowAnonymousHubCallAttribute.PolicyName)).ShouldNotBeNull();
        var authorization = services.GetRequiredService<IAuthorizationService>();
        var nobody = new ClaimsPrincipal(new ClaimsIdentity());
        var leave = typeof(TelehealthHub).GetMethod(nameof(TelehealthHub.Leave))!;

        (await authorization.AuthorizeAsync(nobody, new HubInvocationContext(new NobodysConnection(), services, new EmptyHub(), leave, [Guid.NewGuid()]), policy))
            .Succeeded.ShouldBeTrue();
        (await authorization.AuthorizeAsync(nobody, new DefaultHttpContext { RequestServices = services }, policy)).Succeeded.ShouldBeFalse();
        (await authorization.AuthorizeAsync(nobody, null, policy)).Succeeded.ShouldBeFalse();
    }

    private static string Key(Type hub, MethodInfo method) => $"{hub.Name}.{HubMethods.NameOf(method)}";

    private sealed class EmptyHub : Hub;

    private sealed class NobodysConnection : HubCallerContext
    {
        public override string ConnectionId => "nobody";

        public override string? UserIdentifier => null;

        public override ClaimsPrincipal? User => null;

        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();

        public override IFeatureCollection Features { get; } = new FeatureCollection();

        public override CancellationToken ConnectionAborted => CancellationToken.None;

        public override void Abort()
        {
        }
    }
}
