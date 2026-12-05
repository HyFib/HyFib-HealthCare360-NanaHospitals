using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Integrations.WhatsApp.Web;

namespace HyFib.HealthCare360.Integrations.Features.Admin;

/// <summary>
/// The WhatsApp Web provider on the administration page (WAW-08). <c>Chosen</c>: WhatsApp is on in the settings for all
/// facilities and WhatsApp Web is its provider, so the session runs. <c>State</c> is the session's state as the server
/// that runs it last published it (<c>Stopped</c>, <c>Starting</c>, <c>NeedsQr</c>, <c>Linked</c>, <c>Disconnected</c>,
/// <c>LoggedOut</c>, <c>Failed</c>), or <c>NotRunning</c> when no server ever did; <c>Live</c> is false once that server
/// stopped publishing it. <c>Statement</c> is what an administrator acknowledges before anything is sent.
/// </summary>
public sealed record WhatsAppWebStatusDto(
    bool Chosen,
    string State,
    DateTimeOffset? StateSince,
    string? Detail,
    bool Live,
    string? Server,
    bool HasQr,
    int SentToday,
    DateTimeOffset? LastSentAt,
    WhatsAppWebLimitsDto Limits,
    string SelectorVersion,
    string ShippedSelectorVersion,
    string Statement,
    string StatementVersion,
    WhatsAppWebAcknowledgementDto? Acknowledgement,
    WhatsAppWebCommandDto? LastCommand);

/// <summary>The pacing and caps in force, after the bounds the server holds them to.</summary>
public sealed record WhatsAppWebLimitsDto(
    int MinimumSecondsBetweenSends, int JitterSeconds, int DailyCap, int PerRecipientDailyCap, int AlertAfterMinutes, bool ScanForOptOuts);

/// <summary>Who acknowledged the WhatsApp Web provider's risks, when, and which version of the statement.</summary>
public sealed record WhatsAppWebAcknowledgementDto(string StatementVersion, Guid? AcknowledgedBy, string AcknowledgedByName, DateTimeOffset AcknowledgedAt);

/// <summary>An administrator's request to the session (relink, log out, test) and, once carried out, how it went.</summary>
public sealed record WhatsAppWebCommandDto(
    Guid Id, WhatsAppWebCommandKind Kind, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt, bool? Succeeded, string? Result);

/// <summary>The QR code to scan, as a PNG data URL, and when it stops being shown (WhatsApp shows a new one every 20 s or so).</summary>
public sealed record WhatsAppWebQrDto(string Image, DateTimeOffset? ExpiresAt);

/// <summary>A test message to a number the administrator enters: <c>POST /api/v1/admin/integrations/whatsapp-web/self-test</c>.</summary>
public sealed record WhatsAppWebTestRequest(string? Phone);

public sealed class WhatsAppWebTestRequestValidator : AbstractValidator<WhatsAppWebTestRequest>
{
    public WhatsAppWebTestRequestValidator()
    {
        RuleFor(x => x.Phone).NotEmpty().WithMessage("Enter the number to send the test message to.").SafeText(32).PhoneNumber();
    }
}

/// <summary>
/// An administrator's acknowledgement of the risks: the version of the statement they read, and that they accept it.
/// <c>POST /api/v1/admin/integrations/whatsapp-web/acknowledgement</c>.
/// </summary>
public sealed record WhatsAppWebAcknowledgeRequest(string? StatementVersion, bool Accept);

public sealed class WhatsAppWebAcknowledgeRequestValidator : AbstractValidator<WhatsAppWebAcknowledgeRequest>
{
    public WhatsAppWebAcknowledgeRequestValidator()
    {
        RuleFor(x => x.StatementVersion).NotEmpty().SafeText(16)
            .Equal(WhatsAppWebRisk.StatementVersion).WithMessage("The statement has changed since it was shown: read it again.");
        RuleFor(x => x.Accept).Equal(true).WithMessage("Acknowledge the risks to use WhatsApp Web.");
    }
}
