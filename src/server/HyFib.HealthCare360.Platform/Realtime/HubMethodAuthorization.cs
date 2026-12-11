using Microsoft.AspNetCore.Authorization;

namespace HyFib.HealthCare360.Platform.Realtime;

/// <summary>
/// A hub method that anyone connected to its hub may call, signed in or not, because the method itself decides whom it
/// serves: a guest's join token, or the seat its connection was given when it joined. It names <see cref="PolicyName"/>,
/// which every caller meets. On a hub that lets callers in without signing in, every other method says
/// <c>[Authorize]</c>; HubMethodAuthorizationTests (ArchitectureTests) checks that every method says one or the other,
/// and keeps the methods anyone may call to a reviewed list.
/// </summary>
/// <remarks>
/// Not <see cref="AllowAnonymousAttribute"/>, which SignalR does not read on a hub method in any version. Up to ASP.NET
/// Core 10 a hub method is checked only against <see cref="AuthorizeAttribute"/>s of its own, so one with none is open to
/// every caller. From ASP.NET Core 11 a method that has any attribute at all (the compiler puts one on every async method)
/// is checked against all of them, and when none of them names a policy, against the fallback policy, which here requires
/// a signed-in user; a method with no attribute at all is still not checked. An <see cref="AuthorizeAttribute"/> naming a
/// policy is the one form both read alike, so a method's callers do not change with the runtime, or with whether the
/// method happens to be async.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class AnyCallerAttribute() : AuthorizeAttribute(PolicyName)
{
    /// <summary>
    /// The policy every caller meets, signed in or not, registered with the server's authorization. Only hub methods name
    /// it: on an endpoint it would let anyone in without the endpoint saying <c>AllowAnonymous()</c>.
    /// </summary>
    public const string PolicyName = "any-caller";
}
