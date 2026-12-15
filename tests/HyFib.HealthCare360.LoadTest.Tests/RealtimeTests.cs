using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;

namespace HyFib.HealthCare360.LoadTest.Tests;

public sealed class RealtimeTests
{
    private static readonly Func<string, string?> WithPassword = name => name == LoadTestOptions.PasswordVariable ? "Load-Test-Pass-1" : null;

    [Fact]
    public void Realtime_connections_are_asked_for_by_a_flag()
    {
        string[] command = ["run", "--server", "https://hc360-srv:7360/", "--accounts", "loadtest01", "--test-server"];

        LoadTestOptions.Parse(command, WithPassword).Options.ShouldNotBeNull().Realtime.ShouldBeFalse("off unless asked for");
        LoadTestOptions.Parse([.. command, "--realtime", "--users", "20"], WithPassword).Options.ShouldNotBeNull().Realtime.ShouldBeTrue();
    }

    [Fact]
    public void The_hub_is_reached_as_a_websocket_with_the_token_in_the_query()
    {
        RealtimeConnections.Address(new Uri("https://hc360-srv:7360/"), "a.b+c/d")
            .ShouldBe(new Uri("wss://hc360-srv:7360/hubs/events?access_token=a.b%2Bc%2Fd"));
    }

    [Theory]
    [InlineData("{}\u001e", true)]
    [InlineData("{}\u001e{\"type\":6}\u001e", true)]
    [InlineData("{\"error\":\"Requested protocol 'json' is not available.\"}\u001e", false)]
    [InlineData("", false)]
    public void Only_a_handshake_the_server_accepts_opens_the_connection(string message, bool accepted) =>
        RealtimeConnections.HandshakeAccepted(message).ShouldBe(accepted);

    [Fact]
    public void The_report_says_how_the_connections_were_held()
    {
        var result = new LoadTestResult(
            new Uri("https://hc360-srv:7360/"), 20, TimeSpan.FromMinutes(60), [], [], Requests: 1000, Failures: 0, new Dictionary<int, int>(),
            Realtime: new RealtimeResult(Users: 20, Opened: 140, Reopened: 120, Failures: 1, HeldAtEnd: 20));

        Results.Markdown(result).ShouldContain(
            "Real-time connections (/hubs/events): 20 users held one each; 140 opened, 120 of them again after the server closed one (a token expiring), 1 tries failed, 20 open at the end.");
    }

    [Fact]
    public async Task A_connection_the_server_closes_is_opened_again_with_a_fresh_token_until_the_run_ends()
    {
        var ct = TestContext.Current.CancellationToken;
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var server = new Uri($"http://127.0.0.1:{port}/");
        using var listener = new HttpListener();
        listener.Prefixes.Add(server.AbsoluteUri);
        listener.Start();
        var requests = new ConcurrentQueue<string>();
        var handshakes = new ConcurrentQueue<string>();
        var serving = Task.Run(() => ServeAsync(listener, requests, handshakes, ct), ct);

        var clock = Stopwatch.StartNew();
        var connections = new RealtimeConnections(server, clock);
        var tokens = 0;
        using var invoker = new HttpMessageInvoker(new SocketsHttpHandler(), disposeHandler: true);
        await connections.HoldAsync(
            invoker, () => Task.FromResult($"token{Interlocked.Increment(ref tokens)}"), () => { }, TimeSpan.Zero, clock.Elapsed + TimeSpan.FromSeconds(3), ct);
        await serving.WaitAsync(TimeSpan.FromSeconds(10), ct);

        connections.Result.ShouldBe(new RealtimeResult(Users: 1, Opened: 2, Reopened: 1, Failures: 0, HeldAtEnd: 1));
        requests.ToArray().ShouldBe(new[] { "/hubs/events?access_token=token1", "/hubs/events?access_token=token2" });
        handshakes.ShouldAllBe(h => h == "{\"protocol\":\"json\",\"version\":1}\u001e");
    }

    /// <summary>Accepts two connections: closes the first after its handshake, as the server does when a token expires, and holds the second.</summary>
    private static async Task ServeAsync(HttpListener listener, ConcurrentQueue<string> requests, ConcurrentQueue<string> handshakes, CancellationToken ct)
    {
        var accepted = "{}\u001e"u8.ToArray();
        for (var n = 1; n <= 2; n++)
        {
            var context = await listener.GetContextAsync();
            requests.Enqueue(context.Request.Url!.PathAndQuery);
            var socket = (await context.AcceptWebSocketAsync(subProtocol: null)).WebSocket;
            var buffer = new byte[1024];
            var handshake = await socket.ReceiveAsync(buffer.AsMemory(), ct);
            handshakes.Enqueue(Encoding.UTF8.GetString(buffer, 0, handshake.Count));
            await socket.SendAsync(accepted.AsMemory(), WebSocketMessageType.Text, endOfMessage: true, ct);
            if (n == 1)
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "token expired", ct);
                continue;
            }

            try
            {
                while ((await socket.ReceiveAsync(buffer.AsMemory(), ct)).MessageType != WebSocketMessageType.Close)
                {
                    // Pings, until the client goes.
                }
            }
            catch (Exception ex) when (ex is WebSocketException or HttpListenerException or IOException)
            {
                // The client ended the run.
            }
        }
    }
}
