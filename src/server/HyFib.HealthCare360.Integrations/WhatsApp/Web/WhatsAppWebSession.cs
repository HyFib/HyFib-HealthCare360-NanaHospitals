using System.Security.Cryptography;
using System.Text.RegularExpressions;
using HyFib.HealthCare360.Integrations.Pdf;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Integrations.WhatsApp.Web;

/// <summary>
/// The WhatsApp Web session's settings in the server's settings file (<c>HealthCare360:WhatsAppWeb</c>), which only whoever
/// runs the server can change: which program it starts, and where it goes.
/// </summary>
internal sealed class WhatsAppWebOptions
{
    public const string SectionName = "HealthCare360:WhatsAppWeb";

    /// <summary>The browser. Empty: the PDF browser's (<c>HealthCare360:Pdf:BrowserPath</c>), else Edge or Chrome found on the server.</summary>
    public string? BrowserPath { get; set; }

    /// <summary>WhatsApp Web's address. Tests point it at a page of their own that mimics it.</summary>
    public string BaseAddress { get; set; } = "https://web.whatsapp.com";

    /// <summary>More browser switches, such as <c>--no-sandbox</c> where the server runs as root on Linux.</summary>
    public IList<string> BrowserSwitches { get; } = [];
}

/// <summary>A message for WhatsApp Web: text, or a document with its caption.</summary>
internal sealed record WhatsAppWebOutgoing(string Phone, string Text, WhatsAppWebAttachment? Document = null)
{
    /// <summary>What finds the message in the chat again, normalized: its text or caption, else the document's file name.</summary>
    public string Identity => WhatsAppWebText.Normalize(Document is null || !string.IsNullOrWhiteSpace(Text) ? Text : Document.FileName);
}

internal sealed record WhatsAppWebAttachment(string FileName, byte[] Content, string ContentType);

internal enum WhatsAppWebSendStatus
{
    Sent,

    /// <summary>WhatsApp says the number is not on WhatsApp.</summary>
    NotOnWhatsApp,

    NotLinked,

    /// <summary>The browser was busy with another message.</summary>
    Busy,

    /// <summary>It failed before anything was sent: safe to try again.</summary>
    NotSent,

    /// <summary>It failed after the send button was pressed: the message may have gone.</summary>
    Uncertain,
}

internal sealed record WhatsAppWebSendOutcome(WhatsAppWebSendStatus Status, WhatsAppWebTick Tick = WhatsAppWebTick.None, string? Detail = null);

/// <summary>
/// An unread chat's STOP or START: the sender's number when it could be read, the keyword, and WhatsApp Web's id of the
/// message when the page showed one (it tells a second STOP from the first; it is hashed, never kept).
/// </summary>
internal sealed record WhatsAppWebKeywordMessage(string? Phone, string Keyword, string? MessageId = null);

/// <summary>The session as the provider sees it (WAW-02, WAW-03).</summary>
internal interface IWhatsAppWebSession
{
    /// <summary>Whether this server runs the session: the one that runs the background jobs.</summary>
    bool IsRunningHere { get; }

    WhatsAppWebState State { get; }

    /// <summary>Why the session is in its state, when that is not plain (such as why it does not run); null otherwise.</summary>
    string? Detail { get; }

    Task<WhatsAppWebSendOutcome> SendAsync(WhatsAppWebOutgoing message, WhatsAppWebSettings settings, CancellationToken cancellationToken);

    /// <summary>The hospital's last messages in the chat with <paramref name="phone"/>; null when the chat could not be opened.</summary>
    Task<IReadOnlyList<WhatsAppWebBubble>?> RecentOutgoingAsync(string phone, WhatsAppWebSettings settings, CancellationToken cancellationToken);
}

/// <summary>
/// The long-lived WhatsApp Web session (WAW-02, WAW-03): one browser, with its persistent profile, and WhatsApp Web's tab,
/// on the server that runs the background jobs. <see cref="WhatsAppWebHost"/> starts, watches and stops it; the provider
/// sends through it. One thing at a time happens in the tab: a send that finds it busy for more than a moment goes back to
/// the outbox. Nothing here logs a number, a message, a page's content or the profile's path.
/// </summary>
internal sealed class WhatsAppWebSession(
    IOptions<WhatsAppWebOptions> options, IOptions<PlatformOptions> platform, DataDirectories directories, TimeProvider time,
    ILogger<WhatsAppWebSession> logger) : IWhatsAppWebSession, IAsyncDisposable
{
    public const string NotOnWhatsApp = "The number is not on WhatsApp.";

    /// <summary>How long a send waits for the tab when something else has it.</summary>
    private static readonly TimeSpan BusyWait = TimeSpan.FromSeconds(3);

    private readonly SemaphoreSlim _tab = new(1, 1);
    private readonly WhatsAppWebStateMachine _machine = new(time);
    private HeadlessBrowser? _browser;
    private WhatsAppWebPage? _page;
    private string? _qr;

    public bool IsRunningHere => Volatile.Read(ref _browser) is not null;

    public WhatsAppWebState State => _machine.State;

    public DateTimeOffset StateSince => _machine.Since;

    public string? Detail => _machine.Detail;

    /// <summary>The QR code to scan, as a PNG data URL, while the session waits to be linked.</summary>
    public string? Qr => _machine.State is WhatsAppWebState.NeedsQr or WhatsAppWebState.LoggedOut ? Volatile.Read(ref _qr) : null;

    /// <summary>Whether the QR code shown timed out and wants its reload button.</summary>
    public bool QrExpired { get; private set; }

    /// <summary>When the browser was last started.</summary>
    public DateTimeOffset? StartedAt { get; private set; }

    private string BaseAddress => options.Value.BaseAddress.TrimEnd('/');

    /// <summary>Starts the browser and opens WhatsApp Web. Throws when it cannot (the host pauses and tries again).</summary>
    public async Task StartAsync(WhatsAppWebSettings settings, CancellationToken cancellationToken)
    {
        await _tab.WaitAsync(cancellationToken);
        try
        {
            if (_browser is not null)
            {
                return;
            }

            _machine.Starting();
            StartedAt = time.GetUtcNow();
            var path = BrowserLocator.Find(options.Value.BrowserPath ?? platform.Value.Pdf.BrowserPath)
                ?? throw new InvalidOperationException(
                    "There is no browser for WhatsApp Web on this server: install Microsoft Edge or Google Chrome, or set HealthCare360:WhatsAppWeb:BrowserPath.");
            var profile = WhatsAppWebProfile.Prepare(directories);
            string[] switches = ["--window-size=1280,900", "--lang=en-US", .. options.Value.BrowserSwitches];
            if (!string.IsNullOrWhiteSpace(settings.UserAgent))
            {
                switches = [.. switches, $"--user-agent={settings.UserAgent.Trim()}"];
            }

            HeadlessBrowser browser;
            try
            {
                browser = await HeadlessBrowser.StartAsync(
                    path, new BrowserProfile(profile, "WhatsApp Web browser", Persistent: true, switches, LogOutput: false), logger, cancellationToken);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or DevToolsException)
            {
                throw new InvalidOperationException($"The WhatsApp Web browser ({Path.GetFileName(path)}) could not be started.", ex);
            }

            try
            {
                var userAgent = string.IsNullOrWhiteSpace(settings.UserAgent)
                    ? browser.UserAgent?.Replace("HeadlessChrome", "Chrome", StringComparison.Ordinal)
                    : settings.UserAgent.Trim();
                var page = await WhatsAppWebPage.OpenAsync(browser.Pipe, userAgent, cancellationToken);
                await page.NavigateAsync(BaseAddress + "/", cancellationToken);
                _page = page;
                Volatile.Write(ref _browser, browser);
                logger.LogInformation("WhatsApp Web browser started ({Product})", browser.Product);
            }
            catch
            {
                await browser.DisposeAsync();
                throw;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _machine.Failed(ex is InvalidOperationException ? ex.Message : "The WhatsApp Web browser could not be started.");
            throw;
        }
        finally
        {
            _tab.Release();
        }
    }

    /// <summary>Looks at the page and updates the state; does nothing while the tab is busy.</summary>
    public async Task ObserveAsync(WhatsAppWebSettings settings, CancellationToken cancellationToken)
    {
        if (!await _tab.WaitAsync(TimeSpan.Zero, cancellationToken))
        {
            return;
        }

        try
        {
            if (_browser is null || _page is null)
            {
                return;
            }

            if (_browser.Closed.IsCompleted)
            {
                await StopBrowserAsync();
                _machine.Failed("The WhatsApp Web browser stopped.");
                return;
            }

            var (screen, qr, expired) = await _page.ScreenAsync(settings.Selectors, cancellationToken);
            _machine.Observe(screen, settings.Timings.Start);
            Volatile.Write(ref _qr, screen == WhatsAppWebScreen.Qr ? qr : null);
            QrExpired = screen == WhatsAppWebScreen.Qr && expired;
            if (_machine.State == WhatsAppWebState.Failed)
            {
                await StopBrowserAsync();
            }
        }
        catch (DevToolsException)
        {
            await StopBrowserAsync();
            _machine.Failed("The WhatsApp Web browser stopped answering.");
        }
        finally
        {
            _tab.Release();
        }
    }

    /// <summary>Brings back a QR code that timed out.</summary>
    public async Task ReloadQrAsync(WhatsAppWebSettings settings, CancellationToken cancellationToken)
    {
        if (!await _tab.WaitAsync(TimeSpan.Zero, cancellationToken))
        {
            return;
        }

        try
        {
            if (_page is not null)
            {
                await _page.ReloadQrAsync(settings.Selectors, cancellationToken);
            }
        }
        catch (DevToolsException)
        {
            // The next look finds what happened.
        }
        finally
        {
            _tab.Release();
        }
    }

    public async Task<WhatsAppWebSendOutcome> SendAsync(WhatsAppWebOutgoing message, WhatsAppWebSettings settings, CancellationToken cancellationToken)
    {
        if (!await _tab.WaitAsync(BusyWait, cancellationToken))
        {
            return new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.Busy, Detail: "WhatsApp Web is busy with another message; this one goes on the next try.");
        }

        string? folder = null;
        var pressed = false;
        try
        {
            if (_page is not { } page || _browser is not { Closed.IsCompleted: false })
            {
                return new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.NotLinked, Detail: "WhatsApp Web is not running.");
            }

            if (_machine.State != WhatsAppWebState.Linked)
            {
                return new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.NotLinked, Detail: NotLinkedText(_machine.State));
            }

            var s = settings.Selectors;
            var digits = message.Phone.TrimStart('+');
            await page.NavigateAsync(message.Document is null
                ? $"{BaseAddress}/send?phone={digits}&text={Uri.EscapeDataString(message.Text)}"
                : $"{BaseAddress}/send?phone={digits}", cancellationToken);
            var (state, before) = await page.WaitForChatAsync(s, settings.Timings.ChatOpen, cancellationToken);
            switch (state)
            {
                case "invalid":
                    await page.ClosePopupAsync(s, cancellationToken);
                    return new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.NotOnWhatsApp, Detail: NotOnWhatsApp);
                case "qr":
                    _machine.Observe(WhatsAppWebScreen.Qr, settings.Timings.Start);
                    return new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.NotLinked, Detail: NotLinkedText(_machine.State));
                case not "compose":
                    return new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.NotSent, Detail: "The chat did not open in time; the message goes on the next try.");
            }

            if (message.Document is null)
            {
                if (!await page.WaitForTextAsync(s.ComposeBox, settings.Timings.SendConfirm, cancellationToken))
                {
                    return new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.NotSent, Detail: "WhatsApp Web did not put the message in the chat's box.");
                }

                pressed = true;
                if (!await page.ClickAsync(s.SendButton, cancellationToken))
                {
                    await page.PressEnterAsync(cancellationToken);
                }
            }
            else
            {
                folder = Path.Combine(directories.Temp, "whatsapp-web", Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)));
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, message.Document.FileName);
                await File.WriteAllBytesAsync(file, message.Document.Content, cancellationToken);
                if (!await page.ClickAsync(s.AttachButton, cancellationToken) || !await AttachAsync(page, s.DocumentInput, file, settings.Timings.Attach, cancellationToken))
                {
                    return new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.NotSent, Detail: "WhatsApp Web's attach button or document input was not found.");
                }

                if (!await page.WaitForAsync(s.CaptionBox, settings.Timings.Attach, cancellationToken))
                {
                    return new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.NotSent, Detail: "The document did not attach.");
                }

                if (!string.IsNullOrWhiteSpace(message.Text))
                {
                    await page.TypeAsync(s.CaptionBox, message.Text, cancellationToken);
                }

                pressed = true;
                if (!await page.ClickAsync(s.MediaSendButton, cancellationToken))
                {
                    await page.PressEnterAsync(cancellationToken);
                }
            }

            if (await ConfirmAsync(page, s, before, message.Identity, settings.Timings.SendConfirm, cancellationToken) is not { } tick)
            {
                return new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.Uncertain, Detail: "WhatsApp Web did not show the message as sent in time; the next try checks the chat first.");
            }

            await CloseChatAsync(page);
            return new WhatsAppWebSendOutcome(WhatsAppWebSendStatus.Sent, tick);
        }
        catch (DevToolsException)
        {
            return new WhatsAppWebSendOutcome(pressed ? WhatsAppWebSendStatus.Uncertain : WhatsAppWebSendStatus.NotSent, Detail: "The WhatsApp Web browser stopped answering.");
        }
        finally
        {
            if (folder is not null)
            {
                TryDelete(folder);
            }

            _tab.Release();
        }
    }

    public async Task<IReadOnlyList<WhatsAppWebBubble>?> RecentOutgoingAsync(string phone, WhatsAppWebSettings settings, CancellationToken cancellationToken)
    {
        if (!await _tab.WaitAsync(BusyWait, cancellationToken))
        {
            return null;
        }

        try
        {
            if (_page is not { } page || _machine.State != WhatsAppWebState.Linked)
            {
                return null;
            }

            await page.NavigateAsync($"{BaseAddress}/send?phone={phone.TrimStart('+')}", cancellationToken);
            var (state, _) = await page.WaitForChatAsync(settings.Selectors, settings.Timings.ChatOpen, cancellationToken);
            switch (state)
            {
                case "invalid":
                    await page.ClosePopupAsync(settings.Selectors, cancellationToken);
                    return [];
                case "compose":
                    // Bubbles render a moment after the box.
                    await Task.Delay(500, cancellationToken);
                    var bubbles = (await page.OutgoingAsync(settings.Selectors, 10, cancellationToken))?.Last;
                    await CloseChatAsync(page);
                    return bubbles;
                default:
                    return null;
            }
        }
        catch (DevToolsException)
        {
            return null;
        }
        finally
        {
            _tab.Release();
        }
    }

    /// <summary>
    /// Looks at unread chats, only, for STOP and START (WAW-07). The keywords are matched in the page, so no other
    /// message's text leaves it; a chat whose last message is a keyword is opened, which marks it read on the phone too,
    /// and its sender's number is taken from the chat's name or, failing that, from its last message's id.
    /// </summary>
    public async Task<IReadOnlyList<WhatsAppWebKeywordMessage>> ScanKeywordsAsync(WhatsAppWebSettings settings, IReadOnlyList<string> keywords, CancellationToken cancellationToken)
    {
        if (!await _tab.WaitAsync(TimeSpan.Zero, cancellationToken))
        {
            return [];
        }

        try
        {
            if (_page is not { } page || _machine.State != WhatsAppWebState.Linked)
            {
                return [];
            }

            var s = settings.Selectors;
            var found = new List<WhatsAppWebKeywordMessage>();
            var seen = new List<string>();
            for (var i = 0; i < 10 && await page.NextKeywordChatAsync(s, keywords, seen, cancellationToken) is { } chat; i++)
            {
                seen.Add(chat.Title);
                var id = await page.OpenKeywordChatAsync(s, keywords, chat.Title, settings.Timings.ChatOpen, cancellationToken);
                found.Add(new WhatsAppWebKeywordMessage(SenderOf(chat.Title, id, s.SenderPattern), chat.Keyword, id));
            }

            if (seen.Count > 0)
            {
                await CloseChatAsync(page);
            }

            return found;
        }
        catch (DevToolsException)
        {
            return [];
        }
        finally
        {
            _tab.Release();
        }
    }

    /// <summary>
    /// Unlinks the device: through WhatsApp Web's menu when it is linked, then by deleting the profile and the keys in it,
    /// so the next start shows a new QR code.
    /// </summary>
    public async Task LogOutAsync(WhatsAppWebSettings settings, string detail, CancellationToken cancellationToken)
    {
        await _tab.WaitAsync(cancellationToken);
        try
        {
            if (_page is { } page && _machine.State is WhatsAppWebState.Linked or WhatsAppWebState.Disconnected)
            {
                try
                {
                    await page.LogOutAsync(settings.Selectors, cancellationToken);
                    await page.WaitForAsync(settings.Selectors.QrCode, TimeSpan.FromSeconds(10), cancellationToken);
                }
                catch (DevToolsException)
                {
                    // Deleting the profile below unlinks this side whatever happened in the page.
                }
            }

            await StopBrowserAsync();
            if (!await WhatsAppWebProfile.DeleteAsync(directories))
            {
                logger.LogWarning("The WhatsApp Web profile could not be deleted after logging out; it is tried again at the next log out");
            }

            _machine.LoggedOut(detail);
        }
        finally
        {
            _tab.Release();
        }
    }

    /// <summary>
    /// Closes the browser; the profile stays, so the device stays linked. <paramref name="loggedOut"/>: it was logged out
    /// earlier and stays so until someone asks to link it again.
    /// </summary>
    public async Task StopAsync(string? detail, bool loggedOut = false)
    {
        await _tab.WaitAsync();
        try
        {
            await StopBrowserAsync();
            if (loggedOut)
            {
                _machine.LoggedOut(detail ?? "WhatsApp Web is logged out.");
            }
            else
            {
                _machine.Stopped(detail);
            }
        }
        finally
        {
            _tab.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopBrowserAsync();
        _tab.Dispose();
    }

    internal static string NotLinkedText(WhatsAppWebState state) => state switch
    {
        WhatsAppWebState.NeedsQr or WhatsAppWebState.LoggedOut => "WhatsApp Web is not linked: an administrator must scan its QR code.",
        WhatsAppWebState.Disconnected => "WhatsApp Web is disconnected: the phone or the server is offline.",
        WhatsAppWebState.Starting => "WhatsApp Web is starting.",
        _ => "WhatsApp Web is not running.",
    };

    /// <summary>The sender's number: the chat's name when it is a number, else what the pattern finds in the message's id.</summary>
    internal static string? SenderOf(string title, string? messageId, string pattern)
    {
        var digits = title.Count(char.IsAsciiDigit);
        if (digits >= 8 && title.All(c => char.IsAsciiDigit(c) || c is '+' or ' ' or '-' or '(' or ')' or '\u00A0'))
        {
            return Phone.Normalize(title.Trim());
        }

        if (string.IsNullOrEmpty(messageId) || string.IsNullOrWhiteSpace(pattern))
        {
            return null;
        }

        try
        {
            var match = Regex.Match(messageId, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            return match.Success && match.Groups.Count > 1 ? Phone.Normalize("+" + match.Groups[1].Value) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// Closes the open chat, so that a reply to it arrives unread, where the STOP scan looks, rather than in a chat on
    /// screen that WhatsApp marks read at once. Best effort: it changes nothing that was sent.
    /// </summary>
    private static async Task CloseChatAsync(WhatsAppWebPage page)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await page.PressEscapeAsync(limit.Token);
        }
        catch (Exception ex) when (ex is DevToolsException or OperationCanceledException)
        {
            // The next navigation leaves the chat anyway.
        }
    }

    // The file input appears a moment after the attach button is pressed.
    private static async Task<bool> AttachAsync(WhatsAppWebPage page, string input, string file, TimeSpan limit, CancellationToken cancellationToken)
    {
        for (var waited = TimeSpan.Zero; waited <= limit; waited += TimeSpan.FromMilliseconds(250))
        {
            if (await page.SetFileAsync(input, file, cancellationToken))
            {
                return true;
            }

            await Task.Delay(250, cancellationToken);
        }

        return false;
    }

    /// <summary>
    /// Waits for the message to show in the chat with at least one tick: a new bubble of the hospital's that shows it. Null
    /// when it did not in time (still a clock, or not there).
    /// </summary>
    private static async Task<WhatsAppWebTick?> ConfirmAsync(
        WhatsAppWebPage page, WhatsAppWebSelectors s, int before, string identity, TimeSpan limit, CancellationToken cancellationToken)
    {
        for (var waited = TimeSpan.Zero; waited <= limit; waited += TimeSpan.FromMilliseconds(250))
        {
            if (await page.OutgoingAsync(s, 3, cancellationToken) is { } outgoing && outgoing.Total > before
                && outgoing.Last.LastOrDefault(b => WhatsAppWebText.Shows(b, identity)) is { Tick: >= WhatsAppWebTick.Sent } bubble)
            {
                return bubble.Tick;
            }

            await Task.Delay(250, cancellationToken);
        }

        return null;
    }

    private static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The temporary folder is cleared with the others.
        }
    }

    private async Task StopBrowserAsync()
    {
        var browser = Interlocked.Exchange(ref _browser, null);
        _page = null;
        Volatile.Write(ref _qr, null);
        if (browser is not null)
        {
            await browser.DisposeAsync();
            logger.LogInformation("WhatsApp Web browser closed");
        }
    }
}
