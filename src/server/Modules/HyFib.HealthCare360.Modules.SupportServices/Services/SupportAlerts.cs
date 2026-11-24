using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;

namespace HyFib.HealthCare360.Modules.SupportServices.Services;

/// <summary>
/// An in-app alert to the holders of <paramref name="Permission"/> at a facility, queued on the outbox in the transaction of the
/// change it tells of: a body released from the mortuary with dues outstanding (to billing), bio-medical waste kept beyond the
/// 48 hours (to the BMW nodal officer). Queued with their change, they are stored exactly when it is, and one that fails to go out
/// is tried again.
/// </summary>
internal sealed record SupportAlert(string Permission, Guid FacilityId, string Title, string Body, string Link, string Severity, string Category);

/// <summary>Delivers the alerts of <see cref="SupportAlert"/> in the app only, so on the local lane: they never wait behind the internet.</summary>
internal sealed class SupportAlertOutboxHandler(INotificationService notifications) : IOutboxHandler
{
    /// <summary>The outbox message type of a <see cref="SupportAlert"/>.</summary>
    public const string MessageType = "supportservices.alert";

    public string Type => MessageType;

    public OutboxLane Lane => OutboxLane.Local;

    public Task HandleAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var alert = message.Read<SupportAlert>();
        return notifications.NotifyPermissionHoldersAsync(
            alert.Permission, alert.FacilityId, alert.Title, alert.Body, alert.Link, alert.Category, alert.Severity, cancellationToken);
    }
}
