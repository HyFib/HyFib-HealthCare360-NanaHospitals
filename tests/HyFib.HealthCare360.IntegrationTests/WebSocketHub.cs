using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A SignalR hub connection over a WebSocket, as the apps keep theirs: its token is checked once, when it opens, and never
/// again, unlike a <see cref="LongPollingHub"/>, each of whose polls is a request of its own. Messages use the JSON hub
/// protocol, each ending with the record separator.
/// </summary>
internal sealed class WebSocketHub : IAsyncDisposable
{
    private const char RecordSeparator = '\u001e';

    private readonly WebSocket _socket;
    private readonly Queue<JsonElement> _unread = new();
    private readonly StringBuilder _partial = new();
    private int _invocations;

    private WebSocketHub(WebSocket socket) => _socket = socket;

    /// <summary>Whether the server has closed the connection, as far as this side has read.</summary>
    public bool Closed { get; private set; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Negotiates a connection to the hub at <paramref name="path"/> as <paramref name="client"/>'s user, opens its WebSocket
    /// with the client's token, and completes the protocol handshake.
    /// </summary>
    public static async Task<WebSocketHub> ConnectAsync(HospitalServer server, ApiClient client, string path)
    {
        using var negotiate = await client.Http.PostAsync($"{path}/negotiate?negotiateVersion=1", content: null, Ct);
        negotiate.StatusCode.ShouldBe(HttpStatusCode.OK, $"{path} should accept the connection.");
        var negotiated = await negotiate.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var connectionToken = negotiated.GetProperty("connectionToken").GetString().ShouldNotBeNull();
        var accessToken = client.Http.DefaultRequestHeaders.Authorization?.Parameter
                          ?? throw new InvalidOperationException("The client has no token.");

        var testServer = (TestServer)server.Services.GetRequiredService<IServer>();
        var webSockets = testServer.CreateWebSocketClient();
        webSockets.ConfigureRequest = request =>
        {
            foreach (var header in client.Http.DefaultRequestHeaders.Where(h => h.Key != "Authorization"))
            {
                request.Headers[header.Key] = header.Value.ToArray();
            }
        };
        var uri = new Uri($"ws://localhost{path}?id={Uri.EscapeDataString(connectionToken)}&access_token={Uri.EscapeDataString(accessToken)}");
        var hub = new WebSocketHub(await webSockets.ConnectAsync(uri, Ct));

        await hub.SendAsync("""{"protocol":"json","version":1}""");
        var handshake = await hub.ReceiveAsync(_ => true) ?? throw new InvalidOperationException("The hub closed the connection during the handshake.");
        handshake.TryGetProperty("error", out var error).ShouldBeFalse($"The hub refused the handshake: {error}");
        return hub;
    }

    /// <summary>
    /// Calls hub method <paramref name="target"/>. Answers whether it succeeded and the error it answered with; a call the
    /// server closed the connection on before answering did not succeed.
    /// </summary>
    public async Task<(bool Succeeded, string? Error)> InvokeAsync(string target, params object?[] arguments)
    {
        var id = (++_invocations).ToString(CultureInfo.InvariantCulture);
        await SendAsync(JsonSerializer.Serialize(new { type = 1, invocationId = id, target, arguments }, ApiClient.Json));
        var completion = await ReceiveAsync(message => message.TryGetProperty("type", out var type) && type.GetInt32() == 3
                                                       && message.GetProperty("invocationId").GetString() == id);
        if (completion is not { } answer)
        {
            return (false, null);
        }

        return answer.TryGetProperty("error", out var error) ? (false, error.GetString()) : (true, null);
    }

    /// <summary>Waits up to <paramref name="timeout"/> for the server to close the connection; answers whether it did.</summary>
    public async Task<bool> ClosesWithinAsync(TimeSpan timeout)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(timeout);
        try
        {
            while (!Closed)
            {
                await ReadAsync(deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            // Still open when the time was up.
        }

        return Closed;
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            try
            {
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException)
            {
                // Closed by the server meanwhile.
            }
        }

        _socket.Dispose();
    }

    private Task SendAsync(string message) =>
        _socket.SendAsync(Encoding.UTF8.GetBytes(message + RecordSeparator), WebSocketMessageType.Text, endOfMessage: true, Ct);

    /// <summary>The first message <paramref name="wanted"/> accepts; null once the server has closed the connection.</summary>
    private async Task<JsonElement?> ReceiveAsync(Func<JsonElement, bool> wanted)
    {
        while (true)
        {
            while (_unread.TryDequeue(out var message))
            {
                if (wanted(message))
                {
                    return message;
                }
            }

            if (Closed)
            {
                return null;
            }

            await ReadAsync(Ct);
        }
    }

    /// <summary>Reads one frame from the socket: its complete messages join the unread ones.</summary>
    private async Task ReadAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        WebSocketReceiveResult received;
        try
        {
            received = await _socket.ReceiveAsync(buffer, cancellationToken);
        }
        catch (Exception ex) when (ex is WebSocketException or IOException)
        {
            Closed = true;
            return;
        }

        if (received.MessageType == WebSocketMessageType.Close)
        {
            Closed = true;
            return;
        }

        _partial.Append(Encoding.UTF8.GetString(buffer, 0, received.Count));
        var text = _partial.ToString();
        var end = text.LastIndexOf(RecordSeparator);
        if (end < 0)
        {
            return;
        }

        _partial.Clear().Append(text[(end + 1)..]);
        foreach (var record in text[..end].Split(RecordSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            using var message = JsonDocument.Parse(record);
            var element = message.RootElement.Clone();

            // The server's "close" message: the connection ends with it.
            if (element.TryGetProperty("type", out var type) && type.GetInt32() == 7)
            {
                Closed = true;
            }

            _unread.Enqueue(element);
        }
    }
}
