using HyFib.HealthCare360.ArchitectureTests;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Telehealth;
using HyFib.HealthCare360.Modules.VirtualCare.Hubs;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Guests join a video consultation with the link sent to them, without signing in, so the hub takes connections from
/// anyone and each of its methods checks its caller itself (TEL-03): the link, the seat a join gave the connection, or a
/// signed-in caller's own permissions. Whichever runtime runs it, a connection with no sign-in reaches every method and is
/// answered by those checks, in the words the apps act on (the portal asks a patient whose sign-in has lapsed to sign in
/// again), never by SignalR's own refusal. On .NET 11, SignalR refused a guest every async method, joining among them,
/// until each method stated that anyone may call it (<c>[AllowAnonymousHubCall]</c>). CI runs this on .NET 11 too.
/// </summary>
public sealed class TelehealthHubAuthorizationTests(HospitalServer server)
{
    private const string NotJoined = "Join the consultation first.";

    [Fact]
    public async Task A_connection_with_no_sign_in_reaches_every_method_and_is_answered_by_the_hub()
    {
        var sessionId = Guid.NewGuid();
        // What each method answers a connection that has not signed in and has joined nothing: null when it goes ahead.
        (string Method, object?[] Arguments, string? Refusal)[] calls =
        [
            ("JoinAsClinician", [sessionId], "You are not allowed to run video consultations."),
            ("JoinAsPatient", [sessionId], "Please sign in to the patient portal first."),
            ("JoinAsGuest", [sessionId, "not-the-link", null, "Lakshmi"], "This consultation link is not valid. Please use the latest link sent to you."),
            ("Admit", [sessionId, null], NotJoined),
            ("Decline", [sessionId, Guid.NewGuid(), false], NotJoined),
            ("Refresh", [sessionId], NotJoined),
            ("SendOffer", [sessionId, "v=0"], NotJoined),
            ("SendAnswer", [sessionId, "v=0"], NotJoined),
            ("SendIceCandidate", [sessionId, "candidate:1 1 udp 2122260223 192.0.2.1 54400 typ host"], NotJoined),
            ("SendChat", [sessionId, "Hello"], NotJoined),
            ("ChangeMediaMode", [sessionId, true], NotJoined),
            ("ReportQuality", [sessionId, new ConnectionQualitySample(120, 0.5m, 800, AudioOnly: false)], NotJoined),
            ("Leave", [sessionId], null),
        ];
        calls.Select(call => call.Method).ShouldBe(HubMethods.Of(typeof(TelehealthHub)).Select(HubMethods.NameOf), ignoreOrder: true);

        // From an address of its own, as the refused guest join counts against the address.
        await using var hub = await LongPollingHub.ConnectAsync(server.AnonymousOnPortal(ownAddress: true), TelehealthHub.Path);
        List<string> answeredOtherwise = [];
        foreach (var (method, arguments, refusal) in calls)
        {
            var answer = await hub.InvokeAsync(method, arguments);
            var expected = refusal is null ? null : $"An unexpected error occurred invoking '{method}' on the server. HubException: {refusal}";
            if (answer != expected)
            {
                answeredOtherwise.Add($"{method}: {answer ?? "went ahead"}");
            }
        }

        answeredOtherwise.ShouldBeEmpty();
    }
}
