using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace HyFib.HealthCare360.Platform.Realtime;

/// <summary>
/// A hub method that a connection with no sign-in may call, because the method checks its caller itself (a video
/// consultation guest's link, the seat a join gave the connection, a signed-in caller's own permissions). On a hub that
/// takes connections from anyone (<see cref="AllowAnonymousAttribute"/> on the hub), every method states who may call it:
/// this, or <see cref="AuthorizeAttribute"/> (checked by <c>HubMethodAuthorizationTests</c>).
/// </summary>
/// <remarks>
/// <para><see cref="AllowAnonymousAttribute"/> cannot say this. SignalR reads it on no hub method: on the hub it opens
/// only the connection, as <c>MapHub</c> gives the hub's attributes to its endpoints.</para>
/// <para>Up to .NET 10, SignalR checked a hub method only when the method had an <see cref="AuthorizeAttribute"/>. From
/// .NET 11 (11.0.0 and 11.0.1) it gives every attribute of the method to <c>AuthorizationPolicy.CombineAsync</c>, which
/// ignores <c>[AllowAnonymous]</c> and, when no attribute names a policy, applies the fallback policy: here, sign-in. An
/// async method always has an attribute, the compiler's <c>[AsyncStateMachine]</c>, so a guest was refused every async
/// method and could still call the others. This attribute names a policy, so the fallback applies on no runtime.</para>
/// <para>The policy (<see cref="CallPolicy"/>) lets through the call of a hub method, whoever makes it, and nothing else.
/// It refuses an HTTP request, so it cannot open an endpoint.</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class AllowAnonymousHubCallAttribute : AuthorizeAttribute
{
    /// <summary>The policy this attribute states.</summary>
    public const string PolicyName = "hub-call:anonymous";

    public AllowAnonymousHubCallAttribute()
        : base(PolicyName)
    {
    }

    /// <summary>Lets through the call of any hub method, whoever makes it; refuses anything else.</summary>
    internal static AuthorizationPolicy CallPolicy { get; } = new AuthorizationPolicyBuilder()
        .RequireAssertion(context => context.Resource is HubInvocationContext)
        .Build();
}
