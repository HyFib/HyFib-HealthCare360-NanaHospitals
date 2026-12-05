using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Platform.Networking;

namespace HyFib.HealthCare360.Integrations.WhatsApp.Web;

/// <summary>
/// System health's warnings about the WhatsApp Web provider (WAW-08), while it is the chosen one: nobody acknowledged its
/// risks; no server runs its session; it has waited for its QR code, or been disconnected, longer than
/// <see cref="WhatsAppWebSettings.AlertAfter"/>; the day's cap is reached; or the page selectors are older than the ones
/// this version ships.
/// </summary>
internal sealed class WhatsAppWebHealthWarnings(
    IntegrationSettingsReader settings, WhatsAppWebStatusBoard board, IWhatsAppWebAcknowledgements acknowledgements, TimeProvider time) : IHealthWarningSource
{
    public async Task<IReadOnlyList<HealthWarning>> WarningsAsync(CancellationToken cancellationToken)
    {
        var config = await settings.ReadForAllFacilitiesAsync<WhatsAppSettings, WhatsAppSecrets>(IntegrationNames.WhatsApp, requireEnabled: true, cancellationToken);
        if (config.ActiveProvider != ProviderKeys.WhatsAppWeb)
        {
            return [];
        }

        var acknowledged = await acknowledgements.CurrentAsync(cancellationToken) is not null;
        var published = acknowledged ? await board.ReadAsync(cancellationToken) : null;
        return Of(config.Settings?.Web ?? new WhatsAppWebSettings(), acknowledged, published, time.GetUtcNow());
    }

    /// <summary>
    /// The warnings while WhatsApp Web is the chosen provider, from what is known: whether an administrator acknowledged the
    /// current statement of its risks, the status the session's server last published and whether it is still live, and
    /// the time now. Kept apart from the reads so that each rule is tested on its own.
    /// </summary>
    internal static IReadOnlyList<HealthWarning> Of(
        WhatsAppWebSettings web, bool acknowledged, (WhatsAppWebStatus Status, bool Live)? published, DateTimeOffset now)
    {
        if (!acknowledged)
        {
            return [new HealthWarning("whatsapp_web.unacknowledged", "warning", WhatsAppWebSender.NotAcknowledged)];
        }

        if (published is not ({ } status, true))
        {
            return
            [
                new HealthWarning("whatsapp_web.not_running", "warning",
                    "WhatsApp Web is the chosen WhatsApp provider, but no server runs its session: WhatsApp messages wait in the outbox. Check that the server that runs the background jobs is running."),
            ];
        }

        var warnings = new List<HealthWarning>();
        var stuck = now - status.StateSince > web.AlertAfter;
        var message = status.State switch
        {
            nameof(WhatsAppWebState.NeedsQr) => "WhatsApp Web is waiting for its QR code to be scanned: Administration, Integrations, WhatsApp Web.",
            nameof(WhatsAppWebState.LoggedOut) => "WhatsApp Web is logged out, and its messages wait: link it again in Administration, Integrations, WhatsApp Web.",
            nameof(WhatsAppWebState.Disconnected) => "WhatsApp Web is disconnected: the hospital's phone or the server is offline, and messages wait.",
            nameof(WhatsAppWebState.Failed) => "WhatsApp Web's browser does not start or keeps failing: " + (status.Detail ?? "see the server's log."),
            nameof(WhatsAppWebState.Starting) => "WhatsApp Web has been loading for a long time: check the server's internet connection, and its log.",
            _ => null,
        };
        if (stuck && message is not null)
        {
            warnings.Add(new HealthWarning("whatsapp_web.not_linked", "warning", message, status.Node));
        }

        if (status.SentToday >= web.Cap)
        {
            warnings.Add(new HealthWarning("whatsapp_web.cap_reached", "warning",
                $"WhatsApp Web has sent its {web.Cap} messages for today; the rest go tomorrow. Raise the daily cap only knowing it raises the risk of a ban.", status.Node));
        }

        if (status.SelectorVersion is { } version && string.CompareOrdinal(version, WhatsAppWebSelectors.ShippedVersion) < 0)
        {
            warnings.Add(new HealthWarning("whatsapp_web.old_selectors", "warning",
                $"WhatsApp Web's page selectors are set to version {version}, older than the {WhatsAppWebSelectors.ShippedVersion} this version of HC360 ships: remove the custom selectors to use the new ones."));
        }

        return warnings;
    }
}
