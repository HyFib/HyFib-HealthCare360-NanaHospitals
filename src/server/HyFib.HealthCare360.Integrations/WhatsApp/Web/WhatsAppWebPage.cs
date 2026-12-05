using System.Diagnostics;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Integrations.Pdf;

namespace HyFib.HealthCare360.Integrations.WhatsApp.Web;

/// <summary>
/// WhatsApp Web's tab, driven over the DevTools protocol: the page is read and clicked through small scripts that take
/// the selectors (<see cref="WhatsAppWebSelectors"/>) as JSON arguments, so no selector or text is ever spliced into
/// script code. Nothing here logs what a page holds.
/// </summary>
internal sealed class WhatsAppWebPage
{
    private readonly DevToolsPipe _pipe;
    private readonly string _targetId;
    private readonly string _session;

    private WhatsAppWebPage(DevToolsPipe pipe, string targetId, string session)
    {
        _pipe = pipe;
        _targetId = targetId;
        _session = session;
    }

    public static async Task<WhatsAppWebPage> OpenAsync(DevToolsPipe pipe, string? userAgent, CancellationToken cancellationToken)
    {
        var target = await pipe.SendAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank" }, null, cancellationToken);
        var targetId = target.GetProperty("targetId").GetString()!;
        var attached = await pipe.SendAsync("Target.attachToTarget", new JsonObject { ["targetId"] = targetId, ["flatten"] = true }, null, cancellationToken);
        var page = new WhatsAppWebPage(pipe, targetId, attached.GetProperty("sessionId").GetString()!);
        await page.SendAsync("Page.enable", null, cancellationToken);
        await page.SendAsync("DOM.enable", null, cancellationToken);
        if (!string.IsNullOrWhiteSpace(userAgent))
        {
            // WhatsApp Web turns away a browser that calls itself headless.
            await page.SendAsync("Emulation.setUserAgentOverride", new JsonObject { ["userAgent"] = userAgent }, cancellationToken);
        }

        return page;
    }

    /// <summary>
    /// Goes to an address. The document being left is marked first, and every script reads nothing from a marked one, so
    /// nothing the old page still shows while the new one loads (an open chat, its compose box) is taken for the new one's.
    /// </summary>
    public async Task NavigateAsync(string url, CancellationToken cancellationToken)
    {
        await EvaluateAsync(Scripts.Leave, new JsonObject(), cancellationToken);
        await SendAsync("Page.navigate", new JsonObject { ["url"] = url }, cancellationToken);
    }

    /// <summary>What the page shows now, and its QR code as a PNG data URL when it shows one.</summary>
    public async Task<(WhatsAppWebScreen Screen, string? Qr, bool QrExpired)> ScreenAsync(WhatsAppWebSelectors s, CancellationToken cancellationToken)
    {
        var result = await EvaluateAsync(Scripts.Screen, new JsonObject
        {
            ["chatList"] = s.ChatList,
            ["offline"] = s.Offline,
            ["qrCode"] = s.QrCode,
            ["qrReload"] = s.QrReload,
        }, cancellationToken);
        if (result is not { ValueKind: JsonValueKind.Object } value)
        {
            return (WhatsAppWebScreen.Loading, null, false);
        }

        var screen = value.GetProperty("screen").GetString() switch
        {
            "chats" => WhatsAppWebScreen.Chats,
            "offline" => WhatsAppWebScreen.Offline,
            "qr" => WhatsAppWebScreen.Qr,
            _ => WhatsAppWebScreen.Loading,
        };
        var qr = value.TryGetProperty("qr", out var image) && image.ValueKind == JsonValueKind.String ? image.GetString() : null;
        return (screen, qr, value.TryGetProperty("expired", out var expired) && expired.ValueKind == JsonValueKind.True);
    }

    /// <summary>Clicks the button that brings back a QR code that timed out.</summary>
    public Task ReloadQrAsync(WhatsAppWebSelectors s, CancellationToken cancellationToken) =>
        EvaluateAsync(Scripts.Click, new JsonObject { ["selector"] = s.QrReload }, cancellationToken);

    /// <summary>
    /// Waits for the chat opened by a click-to-chat address: "compose" when it can be typed into (with the number of the
    /// hospital's messages it shows), "invalid" when WhatsApp said the number is not on WhatsApp, "qr" when the device is no
    /// longer linked, "timeout" when none of these came in time.
    /// </summary>
    public async Task<(string State, int Outgoing)> WaitForChatAsync(WhatsAppWebSelectors s, TimeSpan limit, CancellationToken cancellationToken)
    {
        var args = new JsonObject
        {
            ["popup"] = s.Popup,
            ["invalid"] = new JsonArray([.. s.InvalidNumberText.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(word => (JsonNode?)JsonValue.Create(word.ToLowerInvariant()))]),
            ["composeBox"] = s.ComposeBox,
            ["qrCode"] = s.QrCode,
            ["outgoing"] = s.OutgoingMessage,
        };
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            var result = await EvaluateAsync(Scripts.ChatState, args, cancellationToken);
            if (result is { ValueKind: JsonValueKind.Object } value && value.GetProperty("state").GetString() is { } state && state != "loading")
            {
                return (state, value.TryGetProperty("outgoing", out var count) ? count.GetInt32() : 0);
            }

            if (Stopwatch.GetElapsedTime(started) >= limit)
            {
                return ("timeout", 0);
            }

            await Task.Delay(250, cancellationToken);
        }
    }

    /// <summary>Closes a pop-up (the "not on WhatsApp" one).</summary>
    public Task ClosePopupAsync(WhatsAppWebSelectors s, CancellationToken cancellationToken) =>
        EvaluateAsync(Scripts.Click, new JsonObject { ["selector"] = s.PopupButton }, cancellationToken);

    /// <summary>Waits for an element to hold text (the click-to-chat address puts the message in the compose box); false when it did not in time.</summary>
    public async Task<bool> WaitForTextAsync(string selector, TimeSpan limit, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            if (await EvaluateAsync(Scripts.HasText, new JsonObject { ["selector"] = selector }, cancellationToken) is { ValueKind: JsonValueKind.True })
            {
                return true;
            }

            if (Stopwatch.GetElapsedTime(started) >= limit)
            {
                return false;
            }

            await Task.Delay(250, cancellationToken);
        }
    }

    /// <summary>Clicks a button found by a selector; false when there is none to click.</summary>
    public async Task<bool> ClickAsync(string selector, CancellationToken cancellationToken) =>
        await EvaluateAsync(Scripts.Click, new JsonObject { ["selector"] = selector }, cancellationToken) is { ValueKind: JsonValueKind.True };

    /// <summary>Presses Enter in whatever has the focus.</summary>
    public Task PressEnterAsync(CancellationToken cancellationToken) => PressAsync("Enter", 13, "\r", cancellationToken);

    /// <summary>Presses Escape, which closes the open chat.</summary>
    public Task PressEscapeAsync(CancellationToken cancellationToken) => PressAsync("Escape", 27, null, cancellationToken);

    private async Task PressAsync(string name, int keyCode, string? text, CancellationToken cancellationToken)
    {
        foreach (var type in new[] { "keyDown", "keyUp" })
        {
            var key = new JsonObject { ["type"] = type, ["key"] = name, ["code"] = name, ["windowsVirtualKeyCode"] = keyCode, ["nativeVirtualKeyCode"] = keyCode };
            if (type == "keyDown" && text is not null)
            {
                key["text"] = text;
            }

            await SendAsync("Input.dispatchKeyEvent", key, cancellationToken);
        }
    }

    /// <summary>Gives a file input a file, as choosing it in the file dialog would. False when there is no such input.</summary>
    public async Task<bool> SetFileAsync(string selector, string path, CancellationToken cancellationToken)
    {
        var found = await SendAsync("Runtime.evaluate", new JsonObject
        {
            ["expression"] = $"document.querySelector({JsonSerializer.Serialize(selector)})",
            ["returnByValue"] = false,
        }, cancellationToken);
        if (!found.TryGetProperty("result", out var result) || !result.TryGetProperty("objectId", out var objectId))
        {
            return false;
        }

        await SendAsync("DOM.setFileInputFiles", new JsonObject { ["files"] = new JsonArray(path), ["objectId"] = objectId.GetString() }, cancellationToken);
        return true;
    }

    /// <summary>Waits for an element to show; false when it did not in time.</summary>
    public async Task<bool> WaitForAsync(string selector, TimeSpan limit, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            if (await EvaluateAsync(Scripts.Visible, new JsonObject { ["selector"] = selector }, cancellationToken) is { ValueKind: JsonValueKind.True })
            {
                return true;
            }

            if (Stopwatch.GetElapsedTime(started) >= limit)
            {
                return false;
            }

            await Task.Delay(250, cancellationToken);
        }
    }

    /// <summary>Focuses an element and types into it, as a keyboard would.</summary>
    public async Task<bool> TypeAsync(string selector, string text, CancellationToken cancellationToken)
    {
        if (await EvaluateAsync(Scripts.Focus, new JsonObject { ["selector"] = selector }, cancellationToken) is not { ValueKind: JsonValueKind.True })
        {
            return false;
        }

        await SendAsync("Input.insertText", new JsonObject { ["text"] = text }, cancellationToken);
        return true;
    }

    /// <summary>
    /// How many messages the hospital's side of the open chat shows, and the last <paramref name="count"/> of them, oldest
    /// first; null while the page is between documents.
    /// </summary>
    public async Task<(int Total, IReadOnlyList<WhatsAppWebBubble> Last)?> OutgoingAsync(WhatsAppWebSelectors s, int count, CancellationToken cancellationToken)
    {
        var result = await EvaluateAsync(Scripts.Outgoing, new JsonObject
        {
            ["outgoing"] = s.OutgoingMessage,
            ["text"] = s.MessageText,
            ["count"] = count,
            ["pending"] = s.TickPending,
            ["sent"] = s.TickSent,
            ["delivered"] = s.TickDelivered,
            ["read"] = s.TickRead,
        }, cancellationToken);
        if (result is not { ValueKind: JsonValueKind.Object } value || !value.TryGetProperty("last", out var bubbles))
        {
            return null;
        }

        return (value.GetProperty("total").GetInt32(), Bubbles(bubbles));
    }

    private static List<WhatsAppWebBubble> Bubbles(JsonElement bubbles) =>
        [.. bubbles.EnumerateArray().Select(b => new WhatsAppWebBubble(
            b.GetProperty("text").GetString() ?? string.Empty,
            b.GetProperty("whole").GetString() ?? string.Empty,
            b.GetProperty("tick").GetString() switch
            {
                "read" => WhatsAppWebTick.Read,
                "delivered" => WhatsAppWebTick.Delivered,
                "sent" => WhatsAppWebTick.Sent,
                "pending" => WhatsAppWebTick.Pending,
                _ => WhatsAppWebTick.None,
            }))];

    /// <summary>
    /// The first unread chat whose last message is one of <paramref name="keywords"/> and is not in
    /// <paramref name="skip"/>: its name (the number, for someone not in the phone's contacts) and the keyword. The
    /// keywords are matched in the page, so the text of any other message never leaves it.
    /// </summary>
    public async Task<(string Title, string Keyword)?> NextKeywordChatAsync(
        WhatsAppWebSelectors s, IReadOnlyList<string> keywords, IReadOnlyCollection<string> skip, CancellationToken cancellationToken)
    {
        var result = await EvaluateAsync(Scripts.KeywordChat, new JsonObject
        {
            ["unread"] = s.UnreadChat,
            ["title"] = s.ChatTitle,
            ["preview"] = s.ChatPreview,
            ["keywords"] = new JsonArray([.. keywords.Select(k => (JsonNode?)JsonValue.Create(k))]),
            ["skip"] = new JsonArray([.. skip.Select(k => (JsonNode?)JsonValue.Create(k))]),
            ["click"] = false,
        }, cancellationToken);
        return result is { ValueKind: JsonValueKind.Object } value
            ? (value.GetProperty("title").GetString() ?? string.Empty, value.GetProperty("keyword").GetString() ?? string.Empty)
            : null;
    }

    /// <summary>
    /// Opens that chat (which marks it read on the phone too) and gives the id of its last incoming message: null when the
    /// chat did not open in time. The chat open before (another patient's) shows until this one replaces it, so the id
    /// counts only once it differs from the one shown before the click.
    /// </summary>
    public async Task<string?> OpenKeywordChatAsync(
        WhatsAppWebSelectors s, IReadOnlyList<string> keywords, string title, TimeSpan limit, CancellationToken cancellationToken)
    {
        var lastId = new JsonObject { ["incoming"] = s.IncomingMessage, ["attribute"] = s.MessageIdAttribute };
        var before = await EvaluateAsync(Scripts.LastIncomingId, lastId, cancellationToken) is { ValueKind: JsonValueKind.String } shown ? shown.GetString() : null;
        await EvaluateAsync(Scripts.KeywordChat, new JsonObject
        {
            ["unread"] = s.UnreadChat,
            ["title"] = s.ChatTitle,
            ["preview"] = s.ChatPreview,
            ["keywords"] = new JsonArray([.. keywords.Select(k => (JsonNode?)JsonValue.Create(k))]),
            ["skip"] = new JsonArray(),
            ["only"] = title,
            ["click"] = true,
        }, cancellationToken);
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            if (await EvaluateAsync(Scripts.LastIncomingId, lastId, cancellationToken) is { ValueKind: JsonValueKind.String } value
                && value.GetString() is { Length: > 0 } id && id != before)
            {
                return id;
            }

            if (Stopwatch.GetElapsedTime(started) >= limit)
            {
                return null;
            }

            await Task.Delay(250, cancellationToken);
        }
    }

    /// <summary>Logs out through WhatsApp Web's menu, as a person would: menu, "Log out", and "Log out" again to confirm.</summary>
    public async Task LogOutAsync(WhatsAppWebSelectors s, CancellationToken cancellationToken)
    {
        if (!await ClickAsync(s.MenuButton, cancellationToken))
        {
            return;
        }

        var args = new JsonObject { ["text"] = s.LogOutText.ToLowerInvariant() };
        for (var step = 0; step < 2; step++)
        {
            await Task.Delay(500, cancellationToken);
            await EvaluateAsync(Scripts.ClickByText, args, cancellationToken);
        }
    }

    public async Task CloseAsync(CancellationToken cancellationToken)
    {
        await _pipe.SendAsync("Target.closeTarget", new JsonObject { ["targetId"] = _targetId }, null, cancellationToken);
    }

    /// <summary>Runs a script's function with its arguments; null while the page is between documents or the script failed.</summary>
    private async Task<JsonElement?> EvaluateAsync(string function, JsonObject args, CancellationToken cancellationToken)
    {
        try
        {
            var reply = await SendAsync("Runtime.evaluate", new JsonObject
            {
                ["expression"] = $"({function})({args.ToJsonString()})",
                ["returnByValue"] = true,
                ["awaitPromise"] = true,
            }, cancellationToken);
            if (reply.TryGetProperty("exceptionDetails", out _) || !reply.TryGetProperty("result", out var result))
            {
                return null;
            }

            return result.TryGetProperty("value", out var value) ? value : null;
        }
        catch (DevToolsException) when (!_pipe.Closed.IsCompleted)
        {
            // A navigation destroyed the context the script ran in; the next look finds the new page.
            return null;
        }
    }

    private Task<JsonElement> SendAsync(string method, JsonObject? parameters, CancellationToken cancellationToken) =>
        _pipe.SendAsync(method, parameters, _session, cancellationToken);

    /// <summary>
    /// The page scripts. Each is a function of one argument, the JSON object of selectors and values it needs, and reads
    /// nothing (null) from a document that is being left (<see cref="Leave"/>).
    /// </summary>
    private static class Scripts
    {
        public const string Leave = "a => { window.__hc360Left = true; return true; }";

        private const string Helpers =
            "if (window.__hc360Left) return null;" +
            "const q = (s, r) => { try { return (r || document).querySelector(s); } catch { return null; } };" +
            "const qa = (s, r) => { try { return [...(r || document).querySelectorAll(s)]; } catch { return []; } };" +
            "const shown = e => !!e && !!(e.offsetWidth || e.offsetHeight || e.getClientRects().length);" +
            "const press = e => { const b = (e && e.closest('button,[role=\"button\"]')) || e; if (!b) return false; b.click(); return true; };";

        public const string Screen = "a => {" + Helpers +
            "if (shown(q(a.chatList))) return { screen: (!navigator.onLine || shown(q(a.offline))) ? 'offline' : 'chats' };" +
            "const qr = q(a.qrCode);" +
            "if (qr) { let image = null; try { image = qr.toDataURL('image/png'); } catch {} return { screen: 'qr', qr: image, expired: shown(q(a.qrReload)) }; }" +
            "return { screen: 'loading' }; }";

        public const string ChatState = "a => {" + Helpers +
            "for (const p of qa(a.popup)) { const t = (p.innerText || '').toLowerCase(); if (shown(p) && a.invalid.some(w => t.includes(w))) return { state: 'invalid' }; }" +
            "if (shown(q(a.composeBox))) return { state: 'compose', outgoing: qa(a.outgoing).length };" +
            "if (q(a.qrCode)) return { state: 'qr' };" +
            "return { state: 'loading' }; }";

        public const string Click = "a => {" + Helpers + "const e = qa(a.selector).find(shown); return e ? press(e) : false; }";

        public const string Visible = "a => {" + Helpers + "return qa(a.selector).some(shown); }";

        public const string Focus = "a => {" + Helpers + "const e = qa(a.selector).find(shown); if (!e) return false; e.focus(); return true; }";

        public const string HasText = "a => {" + Helpers + "const e = qa(a.selector).find(shown); return !!e && (e.innerText || '').trim().length > 0; }";

        public const string Outgoing = "a => {" + Helpers +
            "const all = qa(a.outgoing);" +
            "return { total: all.length, last: all.slice(-a.count).map(b => {" +
            "const t = q(a.text, b);" +
            "const tick = q(a.read, b) ? 'read' : q(a.delivered, b) ? 'delivered' : q(a.sent, b) ? 'sent' : q(a.pending, b) ? 'pending' : 'none';" +
            "return { text: t ? (t.innerText || '') : '', whole: b.innerText || '', tick }; }) }; }";

        public const string KeywordChat = "a => {" + Helpers +
            "for (const row of qa(a.unread)) {" +
            "const titles = qa(a.title, row), previews = qa(a.preview, row);" +
            "const text = e => e ? (e.getAttribute('title') || e.innerText || '') : '';" +
            "const title = text(titles[0]).trim();" +
            "const word = text(previews[previews.length - 1]).trim().replace(/[.!]+$/, '').toUpperCase();" +
            "if (!a.keywords.includes(word) || a.skip.includes(title) || (a.only !== undefined && a.only !== title)) continue;" +
            "if (a.click) { const target = q('[role=\"gridcell\"],[tabindex]', row) || row;" +
            "for (const type of ['mousedown', 'mouseup', 'click']) target.dispatchEvent(new MouseEvent(type, { bubbles: true, cancelable: true, view: window })); }" +
            "return { title, keyword: word }; }" +
            "return null; }";

        public const string LastIncomingId = "a => {" + Helpers +
            "const all = qa(a.incoming); const b = all[all.length - 1]; if (!b) return null;" +
            "const holder = b.closest('[' + a.attribute + ']') || q('[' + a.attribute + ']', b) || b;" +
            "return holder.getAttribute(a.attribute); }";

        public const string ClickByText = "a => {" + Helpers +
            "const e = qa('button,[role=\"button\"],[role=\"menuitem\"],li,div[aria-label]').filter(shown)" +
            ".find(x => (x.innerText || x.getAttribute('aria-label') || '').trim().toLowerCase() === a.text);" +
            "return e ? press(e) : false; }";
    }
}

/// <summary>A message's ticks as WhatsApp Web shows them.</summary>
internal enum WhatsAppWebTick
{
    None,
    Pending,
    Sent,
    Delivered,
    Read,
}

/// <summary>One of the hospital's messages in a chat: its text (a document's caption), all it shows, and its ticks.</summary>
internal sealed record WhatsAppWebBubble(string Text, string Whole, WhatsAppWebTick Tick);
