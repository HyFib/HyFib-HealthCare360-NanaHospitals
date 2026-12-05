namespace HyFib.HealthCare360.Integrations.WhatsApp.Web;

/// <summary>
/// The WhatsApp Web provider's own settings (<c>integrations.whatsapp</c> → <c>web</c>, WAW-04, WAW-05). WhatsApp Web is
/// not an API: HC360 drives the hospital's linked WhatsApp Business app the way a person at a browser would, which
/// breaches WhatsApp's terms of service, and WhatsApp can restrict or ban the number for it. The pacing and caps here keep
/// the sending slow and small, which lowers that risk but does not remove it. Every value is clamped when read
/// (<see cref="MinimumInterval"/> and the rest), so a typing slip cannot turn the safety off.
/// </summary>
internal sealed record WhatsAppWebSettings
{
    /// <summary>The shortest gap between two messages, in seconds (at least 10).</summary>
    public int MinimumSecondsBetweenSends { get; init; } = 30;

    /// <summary>Up to this many seconds more, chosen at random each time, so the messages do not go like clockwork.</summary>
    public int JitterSeconds { get; init; } = 30;

    /// <summary>The most messages a day, in the hospital's day (at most 1000).</summary>
    public int DailyCap { get; init; } = 200;

    /// <summary>The most messages to one number a day (at most 50).</summary>
    public int PerRecipientDailyCap { get; init; } = 5;

    /// <summary>How long the session may wait for its QR code to be scanned, or stay disconnected, before system health warns.</summary>
    public int AlertAfterMinutes { get; init; } = 30;

    /// <summary>Whether to look at unread chats, when idle, for STOP and START (WAW-07).</summary>
    public bool ScanForOptOuts { get; init; } = true;

    /// <summary>The browser identity to give WhatsApp Web; empty: the browser's own, without "Headless".</summary>
    public string? UserAgent { get; init; }

    /// <summary>Where things are on WhatsApp Web's page. WhatsApp changes its page without notice: see <see cref="WhatsAppWebSelectors"/>.</summary>
    public WhatsAppWebSelectors Selectors { get; init; } = new();

    public WhatsAppWebTimings Timings { get; init; } = new();

    public TimeSpan MinimumInterval => TimeSpan.FromSeconds(Math.Clamp(MinimumSecondsBetweenSends, 10, 3600));

    public TimeSpan Jitter => TimeSpan.FromSeconds(Math.Clamp(JitterSeconds, 0, 3600));

    public int Cap => Math.Clamp(DailyCap, 1, 1000);

    public int RecipientCap => Math.Clamp(PerRecipientDailyCap, 1, 50);

    public TimeSpan AlertAfter => TimeSpan.FromMinutes(Math.Clamp(AlertAfterMinutes, 5, 24 * 60));
}

/// <summary>
/// How long the provider waits for WhatsApp Web's page, in seconds. An outbox delivery has 30 seconds in all
/// (<c>OutboxDispatcher.HandlerTimeout</c>), so a send's waits stay well inside that.
/// </summary>
internal sealed record WhatsAppWebTimings
{
    /// <summary>For WhatsApp Web to load after the browser starts.</summary>
    public int StartSeconds { get; init; } = 90;

    /// <summary>For a chat to open from its click-to-chat address.</summary>
    public int ChatOpenSeconds { get; init; } = 15;

    /// <summary>For a message just sent to appear in the chat.</summary>
    public int SendConfirmSeconds { get; init; } = 8;

    /// <summary>For an attached document's caption box to appear.</summary>
    public int AttachSeconds { get; init; } = 8;

    public TimeSpan Start => TimeSpan.FromSeconds(Math.Clamp(StartSeconds, 10, 600));

    public TimeSpan ChatOpen => TimeSpan.FromSeconds(Math.Clamp(ChatOpenSeconds, 3, 20));

    public TimeSpan SendConfirm => TimeSpan.FromSeconds(Math.Clamp(SendConfirmSeconds, 2, 10));

    public TimeSpan Attach => TimeSpan.FromSeconds(Math.Clamp(AttachSeconds, 2, 10));
}

/// <summary>
/// Where things are on WhatsApp Web's page: CSS selectors, a few words to look for, and a pattern. WhatsApp changes its
/// page without notice, so these are settings, versioned: HC360 ships <see cref="ShippedVersion"/>, and an administrator
/// can override any of them (with a version of their own) until an update ships new ones. A selector may list several
/// alternatives, separated by commas, as CSS does. The defaults were written from WhatsApp Web's page as publicly
/// described when this was built and from the test page that mimics it; check them against the live page after linking.
/// </summary>
internal sealed record WhatsAppWebSelectors
{
    public const string ShippedVersion = "2026.12";

    public string Version { get; init; } = ShippedVersion;

    /// <summary>The chat list: present once the device is linked and WhatsApp Web has loaded.</summary>
    public string ChatList { get; init; } = "#pane-side";

    /// <summary>The QR code to scan, a canvas.</summary>
    public string QrCode { get; init; } = "canvas[aria-label*='scan' i], div[data-ref] canvas";

    /// <summary>The button that brings back a QR code that timed out.</summary>
    public string QrReload { get; init; } = "div[data-ref] button, button[aria-label*='reload' i], span[data-icon='refresh-large']";

    /// <summary>Shown while the phone or this computer is offline: the session is then Disconnected.</summary>
    public string Offline { get; init; } = "span[data-icon='alert-phone'], span[data-icon='alert-computer'], span[data-icon='wifi-off'], span[data-icon='alert-update']";

    /// <summary>The box where a message is typed.</summary>
    public string ComposeBox { get; init; } = "footer div[contenteditable='true']";

    /// <summary>The button that sends what the compose box holds.</summary>
    public string SendButton { get; init; } = "footer button[aria-label='Send'], footer span[data-icon='send'], footer span[data-icon='wds-ic-send-filled']";

    /// <summary>A pop-up, such as the one that says a number is not on WhatsApp.</summary>
    public string Popup { get; init; } = "div[data-animate-modal-popup='true'], div[role='dialog']";

    /// <summary>Words, separated by <c>|</c>, that make a pop-up the "not on WhatsApp" one (matched without regard to case).</summary>
    public string InvalidNumberText { get; init; } = "invalid|isn't on whatsapp|not on whatsapp";

    /// <summary>The pop-up's button, to close it.</summary>
    public string PopupButton { get; init; } = "div[data-animate-modal-popup='true'] button, div[role='dialog'] button";

    /// <summary>The attach button, which brings up the file inputs.</summary>
    public string AttachButton { get; init; } = "footer button[title='Attach'], footer div[title='Attach'], footer span[data-icon='plus'], footer span[data-icon='plus-rounded'], footer span[data-icon='attach-menu-plus']";

    /// <summary>The file input for documents (it takes any type).</summary>
    public string DocumentInput { get; init; } = "input[type='file'][accept='*']";

    /// <summary>The caption box shown once a document is attached.</summary>
    public string CaptionBox { get; init; } = "div[contenteditable='true'][aria-label*='caption' i], div[contenteditable='true'][aria-placeholder*='caption' i]";

    /// <summary>The button that sends an attached document.</summary>
    public string MediaSendButton { get; init; } = "div[role='button'][aria-label='Send'], div[aria-label='Send'] span[data-icon='send'], span[data-icon='wds-ic-send-filled']";

    /// <summary>A message the hospital sent, in the open chat.</summary>
    public string OutgoingMessage { get; init; } = "div.message-out";

    /// <summary>A message the other person sent, in the open chat.</summary>
    public string IncomingMessage { get; init; } = "div.message-in";

    /// <summary>A message's text, inside its bubble.</summary>
    public string MessageText { get; init; } = "span.selectable-text";

    /// <summary>A sent message's ticks: still on its way (a clock), sent (one tick), delivered (two), read (two blue).</summary>
    public string TickPending { get; init; } = "span[data-icon='msg-time']";

    public string TickSent { get; init; } = "span[data-icon='msg-check']";

    public string TickDelivered { get; init; } = "span[data-icon='msg-dblcheck']";

    public string TickRead { get; init; } = "span[data-icon='msg-dblcheck'][aria-label*='read' i]";

    /// <summary>A chat with unread messages, in the chat list.</summary>
    public string UnreadChat { get; init; } = "#pane-side div[role='listitem']:has(span[aria-label*='unread' i]), #pane-side div[role='row']:has(span[aria-label*='unread' i])";

    /// <summary>In a chat-list row: the chat's name (its first match), which is the number for someone not in the phone's contacts.</summary>
    public string ChatTitle { get; init; } = "span[dir='auto'][title]";

    /// <summary>In a chat-list row: the last message's preview (its last match).</summary>
    public string ChatPreview { get; init; } = "span[title]";

    /// <summary>The attribute of a message bubble, or of an element inside it, that holds the message's id.</summary>
    public string MessageIdAttribute { get; init; } = "data-id";

    /// <summary>
    /// The pattern that finds the sender's number in that id (its first group), for someone whose chat shows a name. Ids
    /// that carry no number (WhatsApp's newer private ids) leave the STOP to be handled by hand.
    /// </summary>
    public string SenderPattern { get; init; } = @"^(?:true|false)_(\d{8,15})@c\.us";

    /// <summary>The menu button, the "Log out" item, and the button that confirms it.</summary>
    public string MenuButton { get; init; } = "header button[aria-label='Menu'], header span[data-icon='menu'], span[data-icon='more-refreshed']";

    public string LogOutText { get; init; } = "log out";
}

/// <summary>
/// What an administrator must read and accept before the WhatsApp Web provider sends anything (WAW-02). The version goes
/// up whenever the words change in substance, and an acknowledgement of an older version no longer counts.
/// </summary>
internal static class WhatsAppWebRisk
{
    public const string StatementVersion = "1";

    public const string Statement =
        "WhatsApp Web is not an API. HC360 will drive the hospital's own WhatsApp Business app, linked as a device, the way a " +
        "person at a browser would. Automating WhatsApp Web breaches WhatsApp's terms of service: WhatsApp can restrict or " +
        "ban the hospital's number at any time, without warning and without appeal, and messages may stop going, or go " +
        "twice, when WhatsApp changes its page. The WhatsApp Business Cloud API (provider \"meta\") remains the supported " +
        "way to send WhatsApp messages. HC360 sends slowly, within daily caps, and honours STOP, which lowers the risk " +
        "but does not remove it. The linked browser profile holds the device's keys: whoever has the server's data folder " +
        "can read and send the hospital's WhatsApp messages.";
}
