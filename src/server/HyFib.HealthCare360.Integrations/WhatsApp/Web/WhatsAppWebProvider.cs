using System.Globalization;

namespace HyFib.HealthCare360.Integrations.WhatsApp.Web;

/// <summary>
/// The <c>whatsapp-web</c> provider (WAW-01): text, documents with a caption, and templates, through the hospital's own
/// WhatsApp Business app linked as a device. WhatsApp Web has no templates: a template message is sent as the text HC360
/// rendered from its template, the text the hospital had approved. This is not an API, and automating WhatsApp Web
/// breaches WhatsApp's terms: the number can be restricted or banned. The Cloud API provider (<c>meta</c>) remains the
/// supported one. The trace keeps the masked number and sizes, never the text.
/// </summary>
internal sealed class WhatsAppWebProvider(WhatsAppWebSender sender, IntegrationTrace trace) : IWhatsAppProvider
{
    /// <summary>What the administrator's "send test" sends when its template has no text of its own.</summary>
    public const string TestText = "This is a test message from HealthCare360, sent through WhatsApp Web.";

    public string Key => ProviderKeys.WhatsAppWeb;

    public Task<SendResult> SendTextAsync(WhatsAppTextMessage message, WhatsAppSettings settings, WhatsAppSecrets secrets, CancellationToken cancellationToken) =>
        SendAsync("send_text", new WhatsAppWebOutgoing(message.To, message.Text), message.Reference, settings, cancellationToken);

    public Task<SendResult> SendDocumentAsync(WhatsAppDocumentMessage message, WhatsAppSettings settings, WhatsAppSecrets secrets, CancellationToken cancellationToken) =>
        SendDocumentAsync("send_document", message.To, message.Caption, message.FileName, message.Content, message.ContentType, message.Reference, settings, cancellationToken);

    public Task<SendResult> SendTemplateAsync(WhatsAppTemplateMessage message, WhatsAppSettings settings, WhatsAppSecrets secrets, CancellationToken cancellationToken)
    {
        var text = TemplateText(message, settings);
        if (text is null)
        {
            return FailAsync("send_template", message.Reference, trace.Start(), $"The template {message.TemplateName} has no text for WhatsApp Web to send.");
        }

        return message.HeaderDocument is { } document
            ? SendDocumentAsync("send_template", message.To, text, document.FileName, document.Content, document.ContentType, message.Reference, settings, cancellationToken)
            : SendAsync("send_template", new WhatsAppWebOutgoing(message.To, text), message.Reference, settings, cancellationToken);
    }

    /// <summary>
    /// The template's text, rendered here: HC360 renders the message from its own template, the text the hospital had
    /// approved, and passes it as the parameters. The administrator's test template has none, and sends <see cref="TestText"/>.
    /// </summary>
    internal static string? TemplateText(WhatsAppTemplateMessage message, WhatsAppSettings settings)
    {
        var parts = message.BodyParameters.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (parts.Count > 0)
        {
            return string.Join("\n", parts);
        }

        return string.Equals(message.TemplateName, settings.TestTemplateName, StringComparison.OrdinalIgnoreCase) ? TestText : null;
    }

    /// <summary>
    /// The document's name as the browser attaches it, and as the patient sees it: the last part of any path (with either
    /// separator), letters, digits, dots, dashes, underscores and spaces only, at most 120 characters with its extension kept.
    /// </summary>
    internal static string SafeFileName(string name)
    {
        var last = name.Replace('\\', '/');
        last = last[(last.LastIndexOf('/') + 1)..];
        var cleaned = new string([.. last.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ' ')]).Trim().TrimStart('.');
        if (string.IsNullOrEmpty(cleaned))
        {
            return "document.pdf";
        }

        if (cleaned.Length <= 120)
        {
            return cleaned;
        }

        var extension = Path.GetExtension(cleaned) is { Length: <= 10 } kept ? kept : string.Empty;
        return cleaned[..(120 - extension.Length)].TrimEnd() + extension;
    }

    private Task<SendResult> SendDocumentAsync(
        string operation, string to, string? caption, string fileName, byte[] content, string contentType, string? reference, WhatsAppSettings settings,
        CancellationToken cancellationToken)
    {
        if (content.Length == 0)
        {
            return FailAsync(operation, reference, trace.Start(), "The document is empty.");
        }

        if (content.Length > Math.Clamp(settings.MaxDocumentMegabytes, 1, 100) * 1024L * 1024L)
        {
            return FailAsync(operation, reference, trace.Start(), "The document is larger than the configured WhatsApp limit.");
        }

        return SendAsync(operation, new WhatsAppWebOutgoing(to, caption ?? string.Empty, new WhatsAppWebAttachment(SafeFileName(fileName), content, contentType)),
            reference, settings, cancellationToken);
    }

    private async Task<SendResult> SendAsync(string operation, WhatsAppWebOutgoing message, string? reference, WhatsAppSettings settings, CancellationToken cancellationToken)
    {
        var started = trace.Start();

        // As the other providers' traces: the masked number and sizes. A document's name is safe here (SafeFileName).
        var summary = message.Document is { } document
            ? string.Create(CultureInfo.InvariantCulture,
                $"{{\"to\":\"{Phone.Mask(message.Phone)}\",\"length\":{message.Text.Length},\"file\":\"{document.FileName}\",\"bytes\":{document.Content.Length}}}")
            : string.Create(CultureInfo.InvariantCulture, $"{{\"to\":\"{Phone.Mask(message.Phone)}\",\"length\":{message.Text.Length}}}");
        var result = await sender.SendAsync(message, reference, settings.Web ?? new WhatsAppWebSettings(), cancellationToken);
        if (result.RetryAfter is null || result.Success)
        {
            await trace.LogAsync(IntegrationNames.WhatsApp, Key, operation, result.Success, started, reference, summary, result.ProviderMessageId, result.Error);
        }

        return result;
    }

    private async Task<SendResult> FailAsync(string operation, string? reference, long started, string error)
    {
        await trace.LogAsync(IntegrationNames.WhatsApp, Key, operation, false, started, reference, error: error);
        return SendResult.Fail(error);
    }
}
