using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Integrations.Pdf;
using HyFib.HealthCare360.Integrations.WhatsApp.Web;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Integrations.Tests.WhatsApp.Web;

/// <summary>
/// SRS WAW-02, WAW-03, WAW-06, WAW-07: the WhatsApp Web session drives a real browser, with its persistent profile, through
/// a page that stands in for WhatsApp Web (<see cref="FakeWhatsAppWeb"/>) and uses the shipped selectors: the QR code until
/// a phone links the device, text and documents sent through the chat a click-to-chat address opens, a number that is not
/// on WhatsApp, the ticks, STOP and START from unread chats only, and logging out. The browser is the one
/// <c>HC360_TEST_BROWSER</c> names, else Playwright's Chromium (<c>PLAYWRIGHT_BROWSERS_PATH</c>), else Edge or Chrome;
/// without one the tests are skipped.
/// </summary>
public sealed class WhatsAppWebBrowserTests : IAsyncDisposable
{
    private const string Patient = "919876543210";

    private static readonly WhatsAppWebSettings Settings = new();

    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "hc360-whatsapp-web-tests", Guid.NewGuid().ToString("N")[..8]);
    private FakeWhatsAppWeb? _fake;
    private WhatsAppWebSession? _session;
    private DataDirectories? _directories;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeWhatsAppWeb Fake => _fake.ShouldNotBeNull();

    private WhatsAppWebSession Session => _session.ShouldNotBeNull();

    private DataDirectories Directories => _directories.ShouldNotBeNull();

    public async ValueTask DisposeAsync()
    {
        if (_session is not null)
        {
            await _session.DisposeAsync();
        }

        if (_fake is not null)
        {
            await _fake.DisposeAsync();
        }

        // The session has ended every process of the browser. On a busy Windows machine, one of them can finish exiting,
        // and let go of its files, many seconds later (the session logs so after 30 seconds), and until then the folder
        // cannot be deleted. It is a temporary folder: one still held after another minute is left behind rather than
        // failing a test whose checks have passed.
        for (var attempt = 1; Directory.Exists(_dataDirectory); attempt++)
        {
            try
            {
                Directory.Delete(_dataDirectory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 60)
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(1));
            }
        }
    }

    [Fact]
    public async Task Shows_the_QR_code_until_a_phone_links_the_device_and_tells_when_the_phone_goes_offline()
    {
        await StartAsync(linked: false);

        await ObserveUntilAsync(WhatsAppWebState.NeedsQr);
        var qr = Session.Qr.ShouldNotBeNull();
        qr.ShouldStartWith("data:image/png;base64,");

        // The QR code times out, and its reload button brings a new one.
        Fake.QrExpired = true;
        await ObserveUntilAsync(() => Session.QrExpired);
        await Session.ReloadQrAsync(Settings, Ct);
        await ObserveUntilAsync(() => !Session.QrExpired && Session.Qr is { } fresh && fresh != qr);
        Fake.QrReloads.ShouldBe(1);

        // The hospital's phone scans it.
        Fake.Linked = true;
        await ObserveUntilAsync(WhatsAppWebState.Linked);
        Session.Qr.ShouldBeNull();

        Fake.Offline = true;
        await ObserveUntilAsync(WhatsAppWebState.Disconnected);
        Fake.Offline = false;
        await ObserveUntilAsync(WhatsAppWebState.Linked);

        Fake.UserAgent.ShouldNotBeNull().ShouldNotContain("Headless");
        var profile = WhatsAppWebProfile.PathIn(Directories);
        Directory.EnumerateFileSystemEntries(profile).ShouldNotBeEmpty("the browser keeps the linked device in its profile");
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(profile).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task Sends_a_text_through_the_chat_its_click_to_chat_address_opens_and_reads_its_ticks_later()
    {
        await StartAsync(linked: true);
        await ObserveUntilAsync(WhatsAppWebState.Linked);
        var message = new WhatsAppWebOutgoing("+" + Patient, "Your bill NHOB260000001 is ready.\nPay 50% now & the rest at discharge: is that all right?");

        var outcome = await Session.SendAsync(message, Settings, Ct);

        (outcome.Status, outcome.Tick).ShouldBe((WhatsAppWebSendStatus.Sent, WhatsAppWebTick.Sent));
        Fake.SentTo(Patient).ShouldHaveSingleItem().Text.ShouldBe(message.Text);

        Fake.SetTick(Patient, "delivered");
        Find(await Session.RecentOutgoingAsync("+" + Patient, Settings, Ct), message).Tick.ShouldBe(WhatsAppWebTick.Delivered);
        Fake.SetTick(Patient, "read");
        Find(await Session.RecentOutgoingAsync("+" + Patient, Settings, Ct), message).Tick.ShouldBe(WhatsAppWebTick.Read);
        Fake.SentTo(Patient).Count.ShouldBe(1, "looking at the chat sends nothing");
    }

    [Fact]
    public async Task A_number_that_is_not_on_WhatsApp_is_refused_and_its_pop_up_closed()
    {
        await StartAsync(linked: true, fake => fake.NotOnWhatsApp("919000000000"));
        await ObserveUntilAsync(WhatsAppWebState.Linked);

        var outcome = await Session.SendAsync(new WhatsAppWebOutgoing("+919000000000", "Your appointment is at 10:30."), Settings, Ct);

        (outcome.Status, outcome.Detail).ShouldBe((WhatsAppWebSendStatus.NotOnWhatsApp, WhatsAppWebSession.NotOnWhatsApp));
        (await Session.RecentOutgoingAsync("+919000000000", Settings, Ct)).ShouldNotBeNull().ShouldBeEmpty();
        (await Session.SendAsync(new WhatsAppWebOutgoing("+" + Patient, "Your appointment is at 10:30."), Settings, Ct)).Status.ShouldBe(WhatsAppWebSendStatus.Sent);
    }

    [Fact]
    public async Task Sends_a_document_with_its_caption_through_the_attach_menu_and_keeps_no_copy()
    {
        await StartAsync(linked: true);
        await ObserveUntilAsync(WhatsAppWebState.Linked);
        var report = Encoding.ASCII.GetBytes("%PDF-1.7\n% a lab report\n%%EOF\n");
        var withCaption = new WhatsAppWebOutgoing("+" + Patient, "Your lab report is ready.", new WhatsAppWebAttachment("lab-report.pdf", report, "application/pdf"));
        var withoutCaption = new WhatsAppWebOutgoing("+" + Patient, string.Empty, new WhatsAppWebAttachment("discharge-summary.pdf", report, "application/pdf"));

        (await Session.SendAsync(withCaption, Settings, Ct)).Status.ShouldBe(WhatsAppWebSendStatus.Sent);
        (await Session.SendAsync(withoutCaption, Settings, Ct)).Status.ShouldBe(WhatsAppWebSendStatus.Sent);

        var sent = Fake.SentTo(Patient);
        sent.Select(m => (m.FileName, m.Text)).ShouldBe([("lab-report.pdf", "Your lab report is ready."), ("discharge-summary.pdf", null)]);
        sent.ShouldAllBe(m => m.Content != null && m.Content.SequenceEqual(report));
        Directory.EnumerateFileSystemEntries(Path.Combine(Directories.Temp, "whatsapp-web")).ShouldBeEmpty("the copy the browser attached is deleted");
    }

    [Fact]
    public async Task Finds_STOP_and_START_in_unread_chats_only_and_opens_no_other_chat()
    {
        await StartAsync(linked: true, fake =>
        {
            fake.AddChat("Ravi Kumar", "919812345678", "STOP", "false_919812345678@c.us_3EB0A1", unread: true);
            fake.AddChat("Meena", "919800011122", "When is my appointment? Please don't stop it", "false_919800011122@c.us_3EB0A2", unread: true);
            fake.AddChat("+91 98111 22233", "919811122233", "Start!", "false_919811122233@c.us_3EB0A3", unread: true);
            fake.AddChat("Old friend", "919800099988", "STOP", "false_919800099988@c.us_3EB0A4", unread: false);
            fake.AddChat("New contact", null, "unsubscribe", "false_ABCDEF123456@lid_3EB0A5", unread: true);
        });
        await ObserveUntilAsync(WhatsAppWebState.Linked);

        var found = await Session.ScanKeywordsAsync(Settings, WhatsAppWebKeywords.All, Ct);

        // A named contact's number comes from the message's id; a contact whose id carries no number is left to the phone.
        found.ShouldBe(
        [
            new WhatsAppWebKeywordMessage("+919812345678", "STOP", "false_919812345678@c.us_3EB0A1"),
            new WhatsAppWebKeywordMessage("+919811122233", "START", "false_919811122233@c.us_3EB0A3"),
            new WhatsAppWebKeywordMessage(null, "UNSUBSCRIBE", "false_ABCDEF123456@lid_3EB0A5"),
        ]);
        Fake.Opened.ShouldBe(["Ravi Kumar", "+91 98111 22233", "New contact"]);
        Fake.UnreadOf("Meena").ShouldBe(1, "a chat whose last message is no keyword is never opened");
        (await Session.ScanKeywordsAsync(Settings, WhatsAppWebKeywords.All, Ct)).ShouldBeEmpty("the chats looked at are read now");
    }

    [Fact]
    public async Task Logging_out_goes_through_the_menu_and_deletes_the_profile_with_the_device_keys()
    {
        await StartAsync(linked: true);
        await ObserveUntilAsync(WhatsAppWebState.Linked);
        var profile = WhatsAppWebProfile.PathIn(Directories);
        Directory.Exists(profile).ShouldBeTrue();

        await Session.LogOutAsync(Settings, "Logged out by the test.", Ct);

        (Fake.LogOuts, Fake.Linked).ShouldBe((1, false));
        (Session.State, Session.Detail, Session.IsRunningHere).ShouldBe((WhatsAppWebState.LoggedOut, "Logged out by the test.", false));
        Directory.Exists(profile).ShouldBeFalse();
    }

    /// <summary>The browser for these tests; skips the test when there is none.</summary>
    private static string Browser()
    {
        string? path;
        if (Environment.GetEnvironmentVariable("HC360_TEST_BROWSER") is { Length: > 0 } configured)
        {
            path = BrowserLocator.Find(configured);
        }
        else if (Environment.GetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH") is { Length: > 0 } playwright
            && Path.Combine(playwright, OperatingSystem.IsWindows() ? "chromium.exe" : "chromium") is var chromium && File.Exists(chromium))
        {
            path = chromium;
        }
        else
        {
            path = BrowserLocator.Find(null);
        }

        Assert.SkipWhen(path is null, "There is no browser here: set HC360_TEST_BROWSER to Chromium, Edge or Chrome to run these tests.");
        return path!;
    }

    private async Task StartAsync(bool linked, Action<FakeWhatsAppWeb>? arrange = null)
    {
        var browser = Browser();
        _fake = await FakeWhatsAppWeb.StartAsync(linked, Ct);
        arrange?.Invoke(_fake);

        var options = new WhatsAppWebOptions { BrowserPath = browser, BaseAddress = _fake.Address.ToString() };
        if (!OperatingSystem.IsWindows())
        {
            // Chromium will not start its sandbox as root, as these tests run in a container.
            options.BrowserSwitches.Add("--no-sandbox");
        }

        var platform = new PlatformOptions { DataDirectory = _dataDirectory };
        _directories = new DataDirectories(platform);
        _directories.EnsureCreated();
        _session = new WhatsAppWebSession(Options.Create(options), Options.Create(platform), _directories, TimeProvider.System, new TestOutputLogger());
        await _session.StartAsync(Settings, Ct);
    }

    private Task ObserveUntilAsync(WhatsAppWebState state) => ObserveUntilAsync(() => Session.State == state, state.ToString());

    /// <summary>Looks at the page, as the host does, until the condition holds; fails after half a minute.</summary>
    private async Task ObserveUntilAsync(Func<bool> condition, string? what = null)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            await Session.ObserveAsync(Settings, Ct);
            if (condition())
            {
                return;
            }

            if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(30))
            {
                throw new ShouldAssertException($"The session stayed {Session.State} ({Session.Detail}) instead of becoming {what ?? "as expected"}.");
            }

            await Task.Delay(100, Ct);
        }
    }

    /// <summary>The bubble of <paramref name="message"/>, found as the provider finds it: by keyed hashes of its text.</summary>
    private static WhatsAppWebBubble Find(IReadOnlyList<WhatsAppWebBubble>? bubbles, WhatsAppWebOutgoing message) =>
        WhatsAppWebText.Find(bubbles.ShouldNotBeNull(), Hash(message.Identity), null, Hash).ShouldNotBeNull();

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The session's log in the test's output, which shows when a test fails.</summary>
    private sealed class TestOutputLogger : ILogger<WhatsAppWebSession>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            TestContext.Current.TestOutputHelper?.WriteLine($"{logLevel}: {formatter(state, exception)}{(exception is null ? string.Empty : " " + exception.Message)}");
    }
}
