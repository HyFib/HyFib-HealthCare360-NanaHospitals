using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Integrations.WhatsApp.Web;

/// <summary>The hospital's day (India Standard Time), which the daily caps count in.</summary>
internal static class WhatsAppWebDay
{
    public static DateTimeOffset StartOf(DateTimeOffset instant)
    {
        var local = NumberFormat.ToHospitalTime(instant);
        return new DateTimeOffset(local.Date, local.Offset).ToUniversalTime();
    }

    public static DateTimeOffset NextStartAfter(DateTimeOffset instant) => StartOf(StartOf(instant) + TimeSpan.FromHours(36));
}

/// <summary>What has been sent today, and when the next message may go (from the send ledger).</summary>
internal sealed record WhatsAppWebUsage(int SentToday, int SentToRecipientToday, DateTimeOffset? NextSendAfter);

internal enum WhatsAppWebGate
{
    Go,

    /// <summary>Too soon after the last message: wait for <see cref="WhatsAppWebPace.Wait"/>.</summary>
    Wait,

    DailyCapReached,

    RecipientCapReached,
}

internal readonly record struct WhatsAppWebPace(WhatsAppWebGate Gate, TimeSpan Wait, string? Reason);

/// <summary>
/// The pacing and caps (WAW-04): a gap of at least <see cref="WhatsAppWebSettings.MinimumInterval"/> plus a random part of
/// <see cref="WhatsAppWebSettings.Jitter"/> between messages, at most <see cref="WhatsAppWebSettings.Cap"/> a day, and at
/// most <see cref="WhatsAppWebSettings.RecipientCap"/> a day to one number. A message held by a cap waits for the
/// hospital's next day, plus up to a quarter of an hour, so the morning does not start with a burst.
/// </summary>
internal static class WhatsAppWebPacer
{
    /// <summary>The longest a send waits for its turn within its outbox delivery; for longer, the outbox brings it back.</summary>
    public static readonly TimeSpan WaitInPlace = TimeSpan.FromSeconds(5);

    public static WhatsAppWebPace Check(DateTimeOffset now, WhatsAppWebUsage usage, WhatsAppWebSettings settings, Func<int, int>? random = null)
    {
        random ??= RandomNumberGenerator.GetInt32;
        if (usage.SentToday >= settings.Cap)
        {
            return new WhatsAppWebPace(WhatsAppWebGate.DailyCapReached, UntilTomorrow(now, random),
                string.Create(CultureInfo.InvariantCulture, $"WhatsApp Web has sent its {settings.Cap} messages for today; the rest go tomorrow."));
        }

        if (usage.SentToRecipientToday >= settings.RecipientCap)
        {
            return new WhatsAppWebPace(WhatsAppWebGate.RecipientCapReached, UntilTomorrow(now, random),
                string.Create(CultureInfo.InvariantCulture, $"This number has had its {settings.RecipientCap} WhatsApp Web messages for today; this one goes tomorrow."));
        }

        if (usage.NextSendAfter is { } next && next > now)
        {
            return new WhatsAppWebPace(WhatsAppWebGate.Wait, next - now, "WhatsApp Web sends one message at a time, slowly; this one waits its turn.");
        }

        return new WhatsAppWebPace(WhatsAppWebGate.Go, TimeSpan.Zero, null);
    }

    /// <summary>When the message after one sent at <paramref name="sentAt"/> may go.</summary>
    public static DateTimeOffset NextAfter(DateTimeOffset sentAt, WhatsAppWebSettings settings, Func<int, int>? random = null)
    {
        random ??= RandomNumberGenerator.GetInt32;
        var jitter = (int)settings.Jitter.TotalMilliseconds;
        return sentAt + settings.MinimumInterval + TimeSpan.FromMilliseconds(jitter <= 0 ? 0 : random(jitter + 1));
    }

    private static TimeSpan UntilTomorrow(DateTimeOffset now, Func<int, int> random) =>
        WhatsAppWebDay.NextStartAfter(now) - now + TimeSpan.FromSeconds(random(15 * 60));
}

/// <summary>The WhatsApp Web session's states (WAW-02).</summary>
internal enum WhatsAppWebState
{
    /// <summary>Not running: the provider is not chosen, its risks are not acknowledged, or an administrator logged it out.</summary>
    Stopped,

    Starting,

    /// <summary>Waiting for the hospital's phone to scan the QR code.</summary>
    NeedsQr,

    Linked,

    /// <summary>Linked, but the phone or this server is offline, so nothing can be sent.</summary>
    Disconnected,

    /// <summary>The phone unlinked this device, or an administrator logged it out: it must be linked again.</summary>
    LoggedOut,

    /// <summary>The browser would not start or stopped; it is started again after a pause.</summary>
    Failed,
}

/// <summary>What WhatsApp Web's page shows.</summary>
internal enum WhatsAppWebScreen
{
    Loading,
    Qr,
    Chats,
    Offline,
}

/// <summary>
/// The session's state from what its page shows (WAW-02). It decides nothing about the browser itself: the host starts,
/// stops and restarts that, and tells this what happened. <see cref="Since"/> is when the state began; a browser that
/// keeps failing and starting again is one spell, from when it first went down, so that system health can tell how long
/// WhatsApp Web has been down.
/// </summary>
internal sealed class WhatsAppWebStateMachine(TimeProvider time)
{
    private bool _wasLinked;
    private DateTimeOffset _startedAt = time.GetUtcNow();

    public WhatsAppWebState State { get; private set; } = WhatsAppWebState.Stopped;

    public DateTimeOffset Since { get; private set; } = time.GetUtcNow();

    public string? Detail { get; private set; }

    /// <summary>The browser is starting.</summary>
    public void Starting()
    {
        _startedAt = time.GetUtcNow();
        Set(WhatsAppWebState.Starting, "WhatsApp Web is starting.");
    }

    /// <summary>What the page shows now. A page that keeps loading past <paramref name="startLimit"/> fails the start.</summary>
    public void Observe(WhatsAppWebScreen screen, TimeSpan startLimit)
    {
        switch (screen)
        {
            case WhatsAppWebScreen.Chats:
                _wasLinked = true;
                Set(WhatsAppWebState.Linked, null);
                break;
            case WhatsAppWebScreen.Qr when _wasLinked || State == WhatsAppWebState.LoggedOut:
                Set(WhatsAppWebState.LoggedOut, "The phone no longer has this device linked. Scan the new QR code to link it again.");
                break;
            case WhatsAppWebScreen.Qr:
                Set(WhatsAppWebState.NeedsQr, "Scan the QR code with the hospital's WhatsApp Business app: Settings, Linked devices, Link a device.");
                break;
            case WhatsAppWebScreen.Offline:
                Set(WhatsAppWebState.Disconnected, "The phone or this server is offline. Messages wait until it is back.");
                break;
            case WhatsAppWebScreen.Loading when State == WhatsAppWebState.Starting && time.GetUtcNow() - _startedAt > startLimit:
                Set(WhatsAppWebState.Failed, "WhatsApp Web did not load. Check the server's internet connection.");
                break;
        }
    }

    /// <summary>The browser stopped or could not be driven.</summary>
    public void Failed(string detail) => Set(WhatsAppWebState.Failed, detail);

    /// <summary>The device was logged out on purpose: whatever shows next needs a new QR code.</summary>
    public void LoggedOut(string detail)
    {
        _wasLinked = false;
        Set(WhatsAppWebState.LoggedOut, detail);
    }

    public void Stopped(string? detail) => Set(WhatsAppWebState.Stopped, detail);

    private void Set(WhatsAppWebState state, string? detail)
    {
        if (state != State)
        {
            if (!(Down(state) && Down(State)))
            {
                Since = time.GetUtcNow();
            }

            State = state;
        }

        Detail = detail;
    }

    private static bool Down(WhatsAppWebState state) => state is WhatsAppWebState.Starting or WhatsAppWebState.Failed;
}

/// <summary>When a browser that failed may be started again: after 5 s, then 15 s, 30 s, 1, 2 and 5 minutes.</summary>
internal sealed class WhatsAppWebRestarts
{
    private static readonly TimeSpan[] Pauses =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5)];

    private int _failures;
    private DateTimeOffset? _notBefore;

    public int Failures => _failures;

    public bool MayStart(DateTimeOffset now) => _notBefore is not { } notBefore || now >= notBefore;

    /// <summary>Another failure: the pause before the next start.</summary>
    public TimeSpan Failed(DateTimeOffset now)
    {
        var pause = Pauses[Math.Min(_failures, Pauses.Length - 1)];
        _failures++;
        _notBefore = now + pause;
        return pause;
    }

    /// <summary>The browser runs and shows WhatsApp Web: the next failure starts the pauses afresh.</summary>
    public void Succeeded()
    {
        _failures = 0;
        _notBefore = null;
    }
}

/// <summary>A message's text as compared with what the chat shows.</summary>
internal static class WhatsAppWebText
{
    /// <summary>
    /// Spaces collapsed and WhatsApp's formatting marks dropped (<c>*bold*</c> shows without its stars), so a message
    /// matches its bubble.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var normalized = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = normalized.Length > 0;
                continue;
            }

            if (c is '*' or '_' or '~' or '`' or '\u200E' or '\u200F')
            {
                continue;
            }

            if (space)
            {
                normalized.Append(' ');
                space = false;
            }

            normalized.Append(c);
        }

        return normalized.ToString();
    }

    /// <summary>
    /// How much of a long message's start is compared on its own: WhatsApp shows a long message cut short, with "Read
    /// more", and a start this long is the message's own.
    /// </summary>
    public const int PrefixLength = 200;

    /// <summary>Whether a bubble shows the message whose normalized text, caption or file name is <paramref name="identity"/>.</summary>
    public static bool Shows(WhatsAppWebBubble bubble, string identity) =>
        identity.Length > 0 && Candidates(bubble.Text, bubble.Whole).Any(candidate => candidate == identity
            || (candidate.Length >= PrefixLength && identity.Length > PrefixLength && identity.StartsWith(candidate[..PrefixLength], StringComparison.Ordinal)));

    /// <summary>
    /// The newest bubble that shows the message whose keyed hashes the ledger keeps (its text's, and its start's when long),
    /// computing the same hashes of what each bubble shows.
    /// </summary>
    public static WhatsAppWebBubble? Find(IReadOnlyList<WhatsAppWebBubble> bubbles, string fingerprint, string? prefixFingerprint, Func<string, string> hash) =>
        bubbles.LastOrDefault(bubble => Candidates(bubble.Text, bubble.Whole).Any(candidate =>
            hash(candidate) == fingerprint
            || (prefixFingerprint is not null && candidate.Length >= PrefixLength && hash(candidate[..PrefixLength]) == prefixFingerprint)));

    /// <summary>A bubble's text whole, and each of its lines: a document's bubble shows its file name on a line of its own.</summary>
    public static IEnumerable<string> Candidates(string? text, string? whole)
    {
        if (Normalize(text) is { Length: > 0 } normalized)
        {
            yield return normalized;
        }

        foreach (var line in (whole ?? string.Empty).Split('\n'))
        {
            if (Normalize(line) is { Length: > 0 } candidate)
            {
                yield return candidate;
            }
        }
    }
}
