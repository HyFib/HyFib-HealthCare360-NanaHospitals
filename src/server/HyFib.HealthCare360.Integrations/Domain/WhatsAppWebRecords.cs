namespace HyFib.HealthCare360.Integrations.Domain;

/// <summary>Where a message sent through WhatsApp Web stands in <see cref="WhatsAppWebSend"/>.</summary>
public enum WhatsAppWebSendState
{
    /// <summary>Recorded, and nothing has been done in the browser yet: safe to send.</summary>
    Pending = 0,

    /// <summary>
    /// The send began in the browser and did not end: the message may have gone. The next try looks for it in the chat
    /// before sending it again.
    /// </summary>
    Sending,

    Sent,

    /// <summary>WhatsApp refused it for good: the number is not on WhatsApp.</summary>
    Failed,
}

/// <summary>
/// The WhatsApp Web provider's send ledger (WAW-05): one row per message, by the caller's reference (a notification's log
/// id), so that a delivery tried again does not send the message twice. It is written on a connection of its own, so
/// that what it says survives the outbox delivery that wrote it being rolled back or timed out. The number is kept
/// encrypted, beside a keyed hash that counts messages per number for the daily cap; the text is not kept, only a keyed
/// hash of it that finds the message in the chat again.
/// </summary>
[NotAudited]
public sealed class WhatsAppWebSend : Entity
{
    /// <summary>The caller's reference: the notification's log id, or the inbound message a reply answers.</summary>
    public string Reference { get; set; } = string.Empty;

    public WhatsAppWebSendState State { get; set; }

    /// <summary>The number, in E.164, encrypted (<c>IFieldProtector.Protect</c>).</summary>
    public string Recipient { get; set; } = string.Empty;

    /// <summary>A keyed hash of the number (<c>IFieldProtector.FixedBlindIndex</c>), for the per-number daily cap.</summary>
    public string RecipientIndex { get; set; } = string.Empty;

    /// <summary>A keyed hash of the text, the caption or the file name, to find the message among the chat's bubbles.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>The same for the start of a long text, which WhatsApp shows cut short.</summary>
    public string? PrefixFingerprint { get; set; }

    public bool IsDocument { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the browser last began sending it.</summary>
    public DateTimeOffset? SendingAt { get; set; }

    public DateTimeOffset? SentAt { get; set; }

    /// <summary>When the next message may go, at the earliest (the pacing, chosen when this one went).</summary>
    public DateTimeOffset? NextSendAfter { get; set; }

    /// <summary>When its two ticks were first seen.</summary>
    public DateTimeOffset? DeliveredAt { get; set; }

    /// <summary>When its blue ticks were first seen.</summary>
    public DateTimeOffset? ReadAt { get; set; }

    /// <summary>When its ticks were last looked at.</summary>
    public DateTimeOffset? CheckedAt { get; set; }

    /// <summary>Whether its delivery has been passed on to the notification log.</summary>
    public bool DeliveryReported { get; set; }

    public string? Error { get; set; }
}

/// <summary>
/// The WhatsApp Web session's state, shared through the database with the other servers and the administration page
/// (WAW-02): one row, written by the server that runs the background jobs, where the session runs. A row past
/// <see cref="ExpiresAt"/> belongs to a server that has stopped. The QR code to scan is kept only for a minute.
/// </summary>
[NotAudited]
public sealed class WhatsAppWebStatus
{
    public const string SessionKey = "session";

    public string Key { get; set; } = SessionKey;

    public string Node { get; set; } = string.Empty;

    public string State { get; set; } = string.Empty;

    public DateTimeOffset StateSince { get; set; }

    public string? Detail { get; set; }

    /// <summary>The QR code to scan, as a PNG data URL, while the session waits to be linked.</summary>
    public string? Qr { get; set; }

    public DateTimeOffset? QrExpiresAt { get; set; }

    public int SentToday { get; set; }

    public DateTimeOffset? LastSentAt { get; set; }

    public string? SelectorVersion { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>What an administrator asked the WhatsApp Web session to do.</summary>
public enum WhatsAppWebCommandKind
{
    /// <summary>Unlink the device, if linked, and show a new QR code.</summary>
    Relink = 0,

    /// <summary>Unlink the device and stop until someone asks to link again.</summary>
    LogOut,

    /// <summary>Send a test message to a number the administrator gave.</summary>
    Test,
}

/// <summary>
/// An administrator's request to the WhatsApp Web session (WAW-08), carried out by the server that runs it. The test's
/// number is kept encrypted, and cleared once the test is done.
/// </summary>
public sealed class WhatsAppWebCommand : AuditableEntity
{
    public WhatsAppWebCommandKind Kind { get; set; }

    /// <summary>The test's number, encrypted (<c>IFieldProtector.Protect</c>), until the test is done.</summary>
    public string? TestRecipient { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public bool? Succeeded { get; set; }

    public string? Result { get; set; }
}

/// <summary>
/// An administrator's acknowledgement of the WhatsApp Web provider's risks (WAW-02): who, when, and which version of the
/// statement (<c>WhatsAppWebRisk</c>). The provider sends nothing without one for the current version.
/// </summary>
public sealed class WhatsAppWebAcknowledgement : AuditableEntity
{
    public string StatementVersion { get; set; } = string.Empty;

    public Guid? AcknowledgedBy { get; set; }

    public string AcknowledgedByName { get; set; } = string.Empty;

    public DateTimeOffset AcknowledgedAt { get; set; }
}
