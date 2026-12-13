using System.Reflection;
using Microsoft.AspNetCore.SignalR;

namespace HyFib.HealthCare360.ArchitectureTests;

/// <summary>
/// The methods a client may call on a hub, found as SignalR finds them (its <c>HubReflectionHelper</c>, the same in .NET 10
/// and .NET 11): the hub's public instance methods, but not <see cref="IDisposable.Dispose"/>, property accessors, or what
/// <see cref="object"/> and <see cref="Hub"/> declare (<see cref="Hub.OnConnectedAsync"/> and
/// <see cref="Hub.OnDisconnectedAsync"/>, overridden or not).
/// </summary>
internal static class HubMethods
{
    public static IEnumerable<MethodInfo> Of(Type hub) =>
        hub.GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Except(hub.GetInterfaceMap(typeof(IDisposable)).TargetMethods)
            .Where(method => !method.IsSpecialName
                             && method.GetBaseDefinition().DeclaringType is { } declared
                             && declared != typeof(object)
                             && (declared.IsGenericType ? declared.GetGenericTypeDefinition() : declared) != typeof(Hub));

    /// <summary>The name a client calls <paramref name="method"/> by.</summary>
    public static string NameOf(MethodInfo method) => method.GetCustomAttribute<HubMethodNameAttribute>()?.Name ?? method.Name;
}
