using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Integrations.Tests.WhatsApp.Web;

/// <summary>
/// Serves the page that stands in for WhatsApp Web (FakeWhatsAppWeb.html, embedded in this assembly) on a free port of
/// this machine, and keeps what it shows across page loads, as WhatsApp's servers would: whether a phone has linked the
/// device, its QR code, the chats and their messages, the ticks and the offline warning. Tests change these as the phone
/// or the patients would, and read what the page did: the messages sent, the chats opened, the log-outs.
/// </summary>
internal sealed class FakeWhatsAppWeb : IAsyncDisposable
{
    private static readonly Lazy<string> Html = new(() =>
    {
        using var resource = typeof(FakeWhatsAppWeb).Assembly.GetManifestResourceStream("FakeWhatsAppWeb.html")
            ?? throw new InvalidOperationException("FakeWhatsAppWeb.html is not embedded in the test assembly.");
        using var reader = new StreamReader(resource);
        return reader.ReadToEnd();
    });

    private readonly Lock _gate = new();
    private readonly List<Chat> _chats = [];
    private readonly List<string> _opened = [];
    private readonly HashSet<string> _notOnWhatsApp = [];
    private WebApplication? _app;
    private bool _linked;
    private bool _offline;
    private bool _qrExpired;
    private int _qrRef = 1;
    private int _qrReloads;
    private int _logOuts;
    private int _nextMessage;
    private string? _userAgent;

    private FakeWhatsAppWeb()
    {
    }

    /// <summary>Where the page is, with a trailing slash.</summary>
    public Uri Address { get; private set; } = null!;

    /// <summary>Whether a phone has linked this device: the page shows the chats, else the QR code.</summary>
    public bool Linked
    {
        get => Read(() => _linked);
        set => Write(() => _linked = value);
    }

    /// <summary>Whether the page warns that the phone is offline.</summary>
    public bool Offline
    {
        get => Read(() => _offline);
        set => Write(() => _offline = value);
    }

    /// <summary>Whether the QR code has timed out and shows its reload button.</summary>
    public bool QrExpired
    {
        get => Read(() => _qrExpired);
        set => Write(() => _qrExpired = value);
    }

    public int QrReloads => Read(() => _qrReloads);

    public int LogOuts => Read(() => _logOuts);

    /// <summary>The browser identity the page saw.</summary>
    public string? UserAgent => Read(() => _userAgent);

    /// <summary>The chats the page opened, by name (or key), in order.</summary>
    public IReadOnlyList<string> Opened => Read(() => _opened.ToList());

    public static async Task<FakeWhatsAppWeb> StartAsync(bool linked, CancellationToken cancellationToken)
    {
        var fake = new FakeWhatsAppWeb { _linked = linked };
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        app.MapGet("/", Page);
        app.MapGet("/send", Page);
        app.MapGet("/__state", (string? ua) => Json(fake.State(ua)));
        app.MapGet("/__chat", (string key, int? open) => Json(fake.OpenChat(key, open == 1)));
        app.MapPost("/__send", async (HttpRequest request) => Json(fake.Send(await JsonNode.ParseAsync(request.Body, cancellationToken: request.HttpContext.RequestAborted))));
        app.MapPost("/__logout", () => Json(fake.LogOut()));
        app.MapPost("/__reloadqr", () => Json(fake.ReloadQr()));
        await app.StartAsync(cancellationToken);
        fake._app = app;
        fake.Address = new Uri(app.Urls.First().TrimEnd('/') + "/");
        return fake;
    }

    /// <summary>Numbers (digits only) that WhatsApp says are not on WhatsApp.</summary>
    public void NotOnWhatsApp(string digits) => Write(() => _notOnWhatsApp.Add(digits));

    /// <summary>A chat in the list whose last message, from the other person, is <paramref name="text"/>.</summary>
    /// <param name="title">The chat's name: a contact's name, or the number for someone not in the phone's contacts.</param>
    /// <param name="phone">The number's digits, for opening the chat by its click-to-chat address; null when unknown.</param>
    /// <param name="messageId">WhatsApp Web's id of that message.</param>
    public void AddChat(string title, string? phone, string text, string messageId, bool unread) => Write(() =>
    {
        var chat = new Chat("id:" + _chats.Count.ToString(CultureInfo.InvariantCulture), title, phone) { Unread = unread ? 1 : 0 };
        chat.Messages.Add(new Message(Outgoing: false, messageId, text, null, null));
        _chats.Add(chat);
    });

    /// <summary>The hospital's messages in the chat with the number <paramref name="digits"/>, oldest first.</summary>
    public IReadOnlyList<Message> SentTo(string digits) =>
        Read(() => _chats.Where(c => c.Phone == digits).SelectMany(c => c.Messages).Where(m => m.Outgoing).ToList());

    /// <summary>Moves the ticks of the hospital's last message to that number on: "delivered" or "read".</summary>
    public void SetTick(string digits, string tick) => Write(() => _chats.Where(c => c.Phone == digits).SelectMany(c => c.Messages).Last(m => m.Outgoing).Tick = tick);

    public int UnreadOf(string title) => Read(() => _chats.Single(c => c.Title == title).Unread);

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private static IResult Page() => Results.Text(Html.Value, "text/html; charset=utf-8");

    private static IResult Json(JsonNode node) => Results.Text(node.ToJsonString(), "application/json");

    private JsonObject State(string? userAgent) => Read(() =>
    {
        _userAgent = userAgent ?? _userAgent;
        return new JsonObject
        {
            ["linked"] = _linked,
            ["offline"] = _offline,
            ["qrRef"] = "2@ref-" + _qrRef.ToString(CultureInfo.InvariantCulture),
            ["qrExpired"] = _qrExpired,
            ["chats"] = new JsonArray([.. _chats.Where(c => c.Title is not null).Select(c => (JsonNode)new JsonObject
            {
                ["key"] = c.Key,
                ["title"] = c.Title,
                ["preview"] = c.Messages.LastOrDefault() is { } last ? last.Text ?? last.FileName : string.Empty,
                ["unread"] = c.Unread,
            })]),
        };
    });

    private JsonObject OpenChat(string key, bool open) => Read(() =>
    {
        if (Find(key) is not { } chat)
        {
            return new JsonObject { ["onWhatsApp"] = false };
        }

        if (open)
        {
            _opened.Add(chat.Title ?? chat.Key);
            chat.Unread = 0;
        }

        return new JsonObject
        {
            ["onWhatsApp"] = true,
            ["key"] = chat.Key,
            ["title"] = chat.Title ?? "+" + chat.Phone,
            ["messages"] = new JsonArray([.. chat.Messages.Select(m => (JsonNode)new JsonObject
            {
                ["out"] = m.Outgoing,
                ["id"] = m.Id,
                ["text"] = m.Text,
                ["file"] = m.FileName,
                ["tick"] = m.ShownTick,
                ["time"] = m.Time,
            })]),
        };
    });

    private JsonObject Send(JsonNode? body) => Read(() =>
    {
        var chat = Find(body?["key"]?.GetValue<string>() ?? string.Empty) ?? throw new InvalidOperationException("The page sent to a chat that is not open.");
        var content = body?["content"]?.GetValue<string>();
        _nextMessage++;
        chat.Messages.Add(new Message(
            Outgoing: true,
            $"true_{chat.Phone}@c.us_{_nextMessage:X8}",
            body?["text"]?.GetValue<string>() is { Length: > 0 } text ? text : null,
            body?["fileName"]?.GetValue<string>(),
            content is null ? null : Convert.FromBase64String(content)));
        return new JsonObject { ["ok"] = true };
    });

    private JsonObject LogOut() => Read(() =>
    {
        _linked = false;
        _logOuts++;
        return new JsonObject { ["ok"] = true };
    });

    private JsonObject ReloadQr() => Read(() =>
    {
        _qrExpired = false;
        _qrRef++;
        _qrReloads++;
        return new JsonObject { ["ok"] = true };
    });

    // A click-to-chat address opens the chat with its number, which WhatsApp starts when there is none yet.
    private Chat? Find(string key)
    {
        if (!key.StartsWith("phone:", StringComparison.Ordinal))
        {
            return _chats.FirstOrDefault(c => c.Key == key);
        }

        var digits = key["phone:".Length..];
        if (_notOnWhatsApp.Contains(digits))
        {
            return null;
        }

        if (_chats.FirstOrDefault(c => c.Phone == digits) is { } known)
        {
            return known;
        }

        var chat = new Chat(key, null, digits);
        _chats.Add(chat);
        return chat;
    }

    private T Read<T>(Func<T> read)
    {
        lock (_gate)
        {
            return read();
        }
    }

    private void Write(Action write)
    {
        lock (_gate)
        {
            write();
        }
    }

    private sealed class Chat(string key, string? title, string? phone)
    {
        public string Key => key;

        public string? Title => title;

        public string? Phone => phone;

        public int Unread { get; set; }

        public List<Message> Messages { get; } = [];
    }

    /// <summary>A message in a chat; one of the hospital's shows a clock for a moment, then one tick, unless told otherwise.</summary>
    internal sealed record Message(bool Outgoing, string Id, string? Text, string? FileName, byte[]? Content)
    {
        private readonly long _sentAt = Stopwatch.GetTimestamp();

        public string Time => "10:00";

        public string? Tick { get; set; }

        public string ShownTick => Tick ?? (Stopwatch.GetElapsedTime(_sentAt) > TimeSpan.FromMilliseconds(300) ? "sent" : "pending");
    }
}
