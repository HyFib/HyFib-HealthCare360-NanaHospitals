using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;

namespace HyFib.HealthCare360.Modules.SupportServices.Services;

/// <summary>
/// An in-app CSSD alert to the holders of <paramref name="Permission"/> at a facility, queued on the outbox in the transaction of
/// the change it tells of (<see cref="SterilizationService.AlertType"/>).
/// </summary>
internal sealed record CssdAlert(string Permission, Guid FacilityId, string Title, string Body, string Link, string Severity);

/// <summary>
/// Delivers the CSSD alerts <see cref="SterilizationService"/> queues: a failed BI's recall and a BI unread past the longest
/// incubation. Queued with their change, they are stored exactly when it is, and one that fails to go out is tried again. In the
/// app only, so on the local lane: a recall's alert never waits behind the internet, nor behind the hold after a restore.
/// </summary>
internal sealed class CssdAlertOutboxHandler(INotificationService notifications) : IOutboxHandler
{
    public string Type => SterilizationService.AlertType;

    public OutboxLane Lane => OutboxLane.Local;

    public Task HandleAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var alert = message.Read<CssdAlert>();
        return notifications.NotifyPermissionHoldersAsync(
            alert.Permission, alert.FacilityId, alert.Title, alert.Body, alert.Link, "cssd", alert.Severity, cancellationToken);
    }
}
