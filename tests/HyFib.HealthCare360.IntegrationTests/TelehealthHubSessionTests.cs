using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Telehealth;
using HyFib.HealthCare360.Modules.VirtualCare.Hubs;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Realtime;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A video consultation's connection outlives the sign-in session it was opened in: a WebSocket stays open. So every call
/// to the telehealth hub checks that session (review ID-5): a doctor whose screen locks mid-call takes no new action, while
/// the call keeps running (its signalling still passes), and one who signed out can only leave. And a portal account follows
/// a consultation's real-time topic by the patients its number reaches now, not by the patient its token names (ID-6).
/// </summary>
public sealed class TelehealthHubSessionTests(HospitalServer server)
{
    private const string HubPath = "/hubs/telehealth";
    private const string Candidate = "candidate:842163049 1 udp 1677729535 10.0.0.1 54321 typ srflx raddr 0.0.0.0 rport 0 generation 0";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_doctors_call_keeps_running_while_the_screen_is_locked_and_after_sign_out_only_leaving_is_allowed()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var (doctor, _) = await server.SignInNewSessionAsync(HospitalServer.Users.Doctor);
        var (sessionId, _) = await ConsultationAsync(frontOffice, doctor);

        await using var hub = await SocketHub.ConnectAsync(server, doctor, HubPath);
        (await hub.InvokeAsync("JoinAsClinician", sessionId)).ShouldBeNull();

        // The screen locks mid-call: no new action, but the call it is in keeps running.
        await doctor.PostAsync("/api/v1/auth/lock");
        (await hub.InvokeAsync("Admit", sessionId, null)).ShouldNotBeNull().ShouldContain(TelehealthSessionGate.Locked);
        (await hub.InvokeAsync("SendChat", sessionId, "Can you hear me?")).ShouldNotBeNull().ShouldContain(TelehealthSessionGate.Locked);
        (await hub.InvokeAsync("Refresh", sessionId)).ShouldNotBeNull().ShouldContain(TelehealthSessionGate.Locked);
        (await hub.InvokeAsync("SendIceCandidate", sessionId, Candidate)).ShouldBeNull("the call's signalling still passes");

        // Signed out: the connection is still open, and may do nothing but leave.
        await doctor.PostAsync("/api/v1/auth/logout");
        (await hub.InvokeAsync("SendIceCandidate", sessionId, Candidate)).ShouldNotBeNull().ShouldContain(TelehealthSessionGate.Ended);
        (await hub.InvokeAsync("JoinAsClinician", sessionId)).ShouldNotBeNull().ShouldContain(TelehealthSessionGate.Ended);
        (await hub.InvokeAsync("Leave", sessionId)).ShouldBeNull();

        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<TelehealthParticipant>().AsNoTracking()
            .SingleAsync(p => p.SessionId == sessionId && p.Role == TelehealthRole.Clinician, Ct)).LeftAt.ShouldNotBeNull("the doctor left the call");
    }

    [Fact]
    public async Task A_portal_account_follows_a_consultation_by_the_patients_its_number_reaches_not_by_its_tokens_patient()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var (sessionId, patient) = await ConsultationAsync(frontOffice, doctor);
        var otherRegistration = AbdmExportTests.Registration(AbdmExportTests.NewAbha(), null);
        await TestPatients.RegisterAsync(frontOffice, otherRegistration);
        var own = UserIdOf(await server.SignInToPortalAsync(patient.Phone));
        var other = UserIdOf(await server.SignInToPortalAsync(otherRegistration.Phone!));
        var topic = $"tele:{sessionId:D}";

        await using var scope = server.Services.CreateAsyncScope();
        var topics = scope.ServiceProvider.GetRequiredService<RealtimeTopicAuthorizer>();

        // The account whose number reaches the patient follows it, whichever patient its token names.
        (await topics.AuthorizeAsync(Portal(own, patient: Guid.NewGuid()), topic, Ct)).ShouldBe(topic);

        // An account whose number does not reach the patient is refused, even with a token naming them.
        (await topics.AuthorizeAsync(Portal(other, patient: patient.Id), topic, Ct)).ShouldBeNull();
    }

    private sealed record Registered(Guid Id, string Phone);

    /// <summary>A video consultation booked for a new patient with the doctor, starting shortly.</summary>
    private static async Task<(Guid SessionId, Registered Patient)> ConsultationAsync(ApiClient frontOffice, ApiClient doctor)
    {
        var registration = AbdmExportTests.Registration(AbdmExportTests.NewAbha(), null);
        var patient = await TestPatients.RegisterAsync(frontOffice, registration);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var session = await frontOffice.PostAsync<TelehealthLinkIssued>("/api/v1/telehealth/sessions", new CreateTelehealthSessionRequest(
            AppointmentId: null, patient.Id, practitionerId, DateTimeOffset.UtcNow.AddMinutes(5), DurationMinutes: 15, SendLink: false));
        return (session.SessionId, new Registered(patient.Id, registration.Phone!));
    }

    /// <summary>The account a client's token was issued to (its <c>sub</c>).</summary>
    private static Guid UserIdOf(ApiClient client)
    {
        var token = client.Http.DefaultRequestHeaders.Authorization.ShouldNotBeNull().Parameter.ShouldNotBeNull();
        using var payload = JsonDocument.Parse(Base64UrlEncoder.Decode(token.Split('.')[1]));
        return Guid.Parse(payload.RootElement.GetProperty(HcClaims.UserId).GetString()!);
    }

    /// <summary>A portal account's token as the events hub reads it, naming <paramref name="patient"/>.</summary>
    private static ClaimsPrincipal Portal(Guid userId, Guid patient) => new(new ClaimsIdentity(
        [
            new Claim(HcClaims.UserId, userId.ToString()),
            new Claim(HcClaims.UserType, HcClaims.PatientType),
            new Claim(HcClaims.Patient, patient.ToString()),
        ],
        "test"));

    /// <summary>
    /// A SignalR connection over a WebSocket, as a browser makes it, with the signed-in client's headers (its token among
    /// them): the connection stays open whatever happens to the session after it opened, which is the point.
    /// </summary>
    private sealed class SocketHub : IAsyncDisposable
    {
        private const char RecordSeparator = '\u001e';
        private readonly WebSocket _socket;
        private readonly Queue<JsonElement> _messages = new();
        private string _partial = string.Empty;
        private int _invocations;

        private SocketHub(WebSocket socket) => _socket = socket;

        public static async Task<SocketHub> ConnectAsync(HospitalServer server, ApiClient client, string path)
        {
            using var negotiate = await client.Http.PostAsync($"{path}/negotiate?negotiateVersion=1", content: null, Ct);
            negotiate.StatusCode.ShouldBe(HttpStatusCode.OK, $"{path} should accept the connection.");
            var token = (await negotiate.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("connectionToken").GetString().ShouldNotBeNull();
            var testServer = (TestServer)server.Services.GetRequiredService<IServer>();
            var sockets = testServer.CreateWebSocketClient();
            var headers = client.Http.DefaultRequestHeaders.Select(h => (h.Key, Values: h.Value.ToArray())).ToList();
            sockets.ConfigureRequest = request =>
            {
                foreach (var (name, values) in headers)
                {
                    request.Headers[name] = values;
                }
            };

            var socket = await sockets.ConnectAsync(new Uri(testServer.BaseAddress, $"{path.TrimStart('/')}?id={Uri.EscapeDataString(token)}"), Ct);
            var hub = new SocketHub(socket);
            await hub.SendAsync("""{"protocol":"json","version":1}""");
            var handshake = await hub.NextAsync();
            handshake.TryGetProperty("error", out var error).ShouldBeFalse($"The hub refused the handshake: {error}");
            return hub;
        }

        /// <summary>Calls hub method <paramref name="target"/>; returns the error it answered with, or null when it succeeded.</summary>
        public async Task<string?> InvokeAsync(string target, params object?[] arguments)
        {
            var id = (++_invocations).ToString(CultureInfo.InvariantCulture);
            await SendAsync(JsonSerializer.Serialize(new { type = 1, invocationId = id, target, arguments }, ApiClient.Json));
            while (true)
            {
                var message = await NextAsync();
                var type = message.TryGetProperty("type", out var kind) ? kind.GetInt32() : 0;
                if (type == 7)
                {
                    throw new InvalidOperationException($"The hub closed the connection: {message}");
                }

                if (type == 3 && message.GetProperty("invocationId").GetString() == id)
                {
                    return message.TryGetProperty("error", out var error) ? error.GetString() : null;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", Ct);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or InvalidOperationException)
            {
                // Closed already.
            }

            _socket.Dispose();
        }

        private Task SendAsync(string message) =>
            _socket.SendAsync(Encoding.UTF8.GetBytes(message + RecordSeparator), WebSocketMessageType.Text, endOfMessage: true, Ct);

        /// <summary>The next message the hub sent (pings included), waiting up to a minute for it.</summary>
        private async Task<JsonElement> NextAsync()
        {
            var buffer = new byte[16 * 1024];
            while (_messages.Count == 0)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                wait.CancelAfter(TimeSpan.FromMinutes(1));
                using var frame = new MemoryStream();
                WebSocketReceiveResult received;
                do
                {
                    received = await _socket.ReceiveAsync(buffer, wait.Token);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        throw new InvalidOperationException("The hub closed the connection.");
                    }

                    frame.Write(buffer, 0, received.Count);
                }
                while (!received.EndOfMessage);

                _partial += Encoding.UTF8.GetString(frame.ToArray());
                int separator;
                while ((separator = _partial.IndexOf(RecordSeparator, StringComparison.Ordinal)) >= 0)
                {
                    using var document = JsonDocument.Parse(_partial[..separator]);
                    _messages.Enqueue(document.RootElement.Clone());
                    _partial = _partial[(separator + 1)..];
                }
            }

            return _messages.Dequeue();
        }
    }
}
