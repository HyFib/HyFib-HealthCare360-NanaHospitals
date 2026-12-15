using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text;

namespace HyFib.HealthCare360.LoadTest;

/// <summary>What the held real-time connections did over the run (<c>--realtime</c>).</summary>
/// <param name="Users">Virtual users that held a connection.</param>
/// <param name="Opened">Connections opened, the first of each user and every one after.</param>
/// <param name="Reopened">Connections the server closed and the user opened again, as HC360 Desktop does when its token expires.</param>
/// <param name="Failures">Tries to connect that did not end in an open connection.</param>
/// <param name="HeldAtEnd">Connections open when the run ended.</param>
internal sealed record RealtimeResult(int Users, int Opened, int Reopened, int Failures, int HeldAtEnd);

/// <summary>
/// The real-time connection each workstation holds open for as long as HC360 Desktop runs: one WebSocket to
/// <c>/hubs/events</c>, which the server answers with its user's and facility's events. With <c>--realtime</c> each virtual
/// user holds one too, so a run measures the server with every user connected, not only while they make requests. The
/// connection speaks SignalR's JSON protocol: a handshake, then a ping every 15 s, as the server's own keep-alive expects
/// (its client timeout is 45 s). The server closes a connection when the token it opened with expires (10 minutes); the
/// user then opens another with a fresh token, and the run counts it.
/// </summary>
internal sealed class RealtimeConnections(Uri server, Stopwatch clock)
{
    /// <summary>The end of every SignalR JSON message.</summary>
    internal const char RecordSeparator = '\u001e';

    /// <summary>How often the connection says it is still there (SignalR's own default keep-alive).</summary>
    internal static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(15);

    /// <summary>After a try that failed, how long a user waits before the next.</summary>
    internal static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    private int _users;
    private int _opened;
    private int _reopened;
    private int _failures;
    private int _heldToEnd;

    /// <summary>The handshake that opens a SignalR connection in its JSON protocol.</summary>
    internal static ReadOnlyMemory<byte> Handshake { get; } = Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}" + RecordSeparator);

    /// <summary>SignalR's ping (message type 6).</summary>
    internal static ReadOnlyMemory<byte> Ping { get; } = Encoding.UTF8.GetBytes("{\"type\":6}" + RecordSeparator);

    public RealtimeResult Result => new(_users, _opened, _reopened, _failures, _heldToEnd);

    /// <summary>
    /// The hub's address for a WebSocket, with the token in the query as the server reads it there for <c>/hubs</c>
    /// (a browser's WebSocket can send no header). The SignalR client does the same once it has negotiated.
    /// </summary>
    internal static Uri Address(Uri server, string token)
    {
        var hub = new UriBuilder(new Uri(server, "hubs/events"))
        {
            Scheme = server.Scheme == Uri.UriSchemeHttp ? "ws" : "wss",
            Query = "access_token=" + Uri.EscapeDataString(token),
        };
        return hub.Uri;
    }

    /// <summary>Whether the server's first message accepts the handshake: an empty JSON object, or one without an error.</summary>
    internal static bool HandshakeAccepted(string message)
    {
        var first = message.Split(RecordSeparator)[0].Trim();
        return first.StartsWith('{') && !first.Contains("\"error\"", StringComparison.Ordinal);
    }

    /// <summary>
    /// Holds one user's connection from <paramref name="startsAt"/> to <paramref name="end"/>, opening it again whenever the
    /// server closes it or a try fails.
    /// </summary>
    public async Task HoldAsync(
        HttpMessageInvoker invoker, Func<Task<string>> token, Action forgetToken, TimeSpan startsAt, TimeSpan end, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _users);
        await DelayUntilAsync(startsAt, cancellationToken);
        var everOpened = false;
        while (clock.Elapsed < end && !cancellationToken.IsCancellationRequested)
        {
            var open = false;
            using var socket = new ClientWebSocket();
            // SignalR's pings keep it open; the WebSocket's own pings would only add to what the server answers.
            socket.Options.KeepAliveInterval = TimeSpan.Zero;
            socket.Options.CollectHttpResponseDetails = true;
            try
            {
                using (var connecting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    connecting.CancelAfter(ConnectTimeout);
                    await socket.ConnectAsync(Address(server, await token()), invoker, connecting.Token);
                    await socket.SendAsync(Handshake, WebSocketMessageType.Text, endOfMessage: true, connecting.Token);
                    if (!HandshakeAccepted(await ReceiveTextAsync(socket, connecting.Token)))
                    {
                        throw new WebSocketException("The server did not accept the SignalR handshake.");
                    }
                }

                open = true;
                Interlocked.Increment(ref _opened);
                if (everOpened)
                {
                    Interlocked.Increment(ref _reopened);
                }

                everOpened = true;
                if (await HoldOpenAsync(socket, end, cancellationToken))
                {
                    Interlocked.Increment(ref _heldToEnd);
                }
            }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException
                                       || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                if (!open)
                {
                    Interlocked.Increment(ref _failures);
                    if (socket.HttpStatusCode == HttpStatusCode.Unauthorized)
                    {
                        // The token was refused: sign in again before the next try.
                        forgetToken();
                    }

                    await DelayUntilAsync(TimeSpan.FromTicks(Math.Min((clock.Elapsed + RetryAfter).Ticks, end.Ticks)), cancellationToken);
                }
            }
        }
    }

    /// <summary>
    /// Reads what the server sends (events, its pings) and pings it, until it closes the connection or the run ends: true
    /// when the connection was still open at the end.
    /// </summary>
    private async Task<bool> HoldOpenAsync(ClientWebSocket socket, TimeSpan end, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var left = end - clock.Elapsed;
        stop.CancelAfter(left > TimeSpan.Zero ? left : TimeSpan.Zero);
        var pinging = PingAsync(socket, stop.Token);
        try
        {
            var buffer = new byte[16 * 1024];
            while ((await socket.ReceiveAsync(buffer.AsMemory(), stop.Token)).MessageType != WebSocketMessageType.Close)
            {
                // An event or the server's ping: the connection is alive.
            }

            return false;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // The run is over: close as the app does when it quits.
            if (socket.State == WebSocketState.Open)
            {
                using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "The load test is over.", closing.Token);
                }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
                {
                    // Closed anyway.
                }
            }

            return true;
        }
        finally
        {
            await stop.CancelAsync();
            await pinging;
        }
    }

    private static async Task PingAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(PingInterval);
            while (await timer.WaitForNextTickAsync(cancellationToken) && socket.State == WebSocketState.Open)
            {
                await socket.SendAsync(Ping, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
            // The connection is closing; the reader sees why.
        }
    }

    private static async Task<string> ReceiveTextAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[4 * 1024];
        using var message = new MemoryStream();
        ValueWebSocketReceiveResult received;
        do
        {
            received = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (received.MessageType == WebSocketMessageType.Close)
            {
                throw new WebSocketException("The server closed the connection during the handshake.");
            }

            await message.WriteAsync(buffer.AsMemory(0, received.Count), cancellationToken);
        }
        while (!received.EndOfMessage);

        return Encoding.UTF8.GetString(message.ToArray());
    }

    private async Task DelayUntilAsync(TimeSpan at, CancellationToken cancellationToken)
    {
        var wait = at - clock.Elapsed;
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, cancellationToken);
        }
    }
}
