using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;

namespace HyFib.HealthCare360.Modules.Billing.Services.EventHandlers;

/// <summary>
/// The charges of a stay whose discharge with dues management approved changed in the unit of work being saved: the approval
/// is checked once it has committed (<see cref="DischargeApprovalRecheckHandler"/>), against the dues as the clearance
/// counts them then, so a charge reversed and charged again for less, as a day's bed charge is when a back-dated transfer
/// changes its bed, or a final bill drafted with the stay's package, leaves it. The check is queued in the same unit of work,
/// so it is made exactly when the change is.
/// </summary>
internal sealed class StayChargesChangedHandler(IOutbox outbox) : IDomainEventHandler<StayChargesChanged>
{
    public Task HandleAsync(StayChargesChanged changed, CancellationToken cancellationToken)
    {
        outbox.Enqueue(DischargeApprovalRecheckHandler.Type, new DischargeApprovalRecheck(changed.AccountId));
        return Task.CompletedTask;
    }
}

/// <summary>The stay whose approval to discharge with dues is checked again.</summary>
internal sealed record DischargeApprovalRecheck(Guid AccountId);

/// <summary>
/// Checks a stay's approval to discharge with dues against its dues once its charges changed and committed
/// (<see cref="IpBillingService.RecheckDischargeApprovalAsync"/>): work in the database, on the local lane.
/// </summary>
internal sealed class DischargeApprovalRecheckHandler(IpBillingService ip) : IOutboxHandler
{
    public const string Type = "billing.discharge_approval_recheck";

    string IOutboxHandler.Type => Type;

    public OutboxLane Lane => OutboxLane.Local;

    public Task HandleAsync(OutboxMessage message, CancellationToken cancellationToken) =>
        ip.RecheckDischargeApprovalAsync(message.Read<DischargeApprovalRecheck>().AccountId, cancellationToken);
}

/// <summary>What the IP desk is told when a stay's approval to discharge with dues is withdrawn.</summary>
internal sealed record DischargeApprovalWithdrawnNotice(Guid FacilityId, Guid AccountId, string AdmissionNumber, decimal Dues, decimal Covered);

/// <summary>
/// Tells the IP desk that a stay's approval to discharge with dues was withdrawn. Queued in the unit of work that withdraws
/// it (<see cref="IpBillingService.RecheckDischargeApprovalAsync"/>), so the notice goes out only once the withdrawal has
/// committed, and not again when a check that failed to commit is retried.
/// </summary>
internal sealed class DischargeApprovalWithdrawnNoticeHandler(INotificationService notifications) : IOutboxHandler
{
    public const string Type = "billing.discharge_approval_withdrawn_notice";

    string IOutboxHandler.Type => Type;

    public OutboxLane Lane => OutboxLane.Local;

    public async Task HandleAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var notice = message.Read<DischargeApprovalWithdrawnNotice>();
        await notifications.NotifyPermissionHoldersAsync(
            BillingPermissions.IpManage,
            notice.FacilityId,
            "Discharge with dues approval withdrawn",
            $"The charges of admission {notice.AdmissionNumber} changed after management approved discharging it with dues: it owes ₹{Money.FormatInr(notice.Dues)}, more than the ₹{Money.FormatInr(notice.Covered)} approved. The discharge waits for a new approval.",
            $"/billing/ip-accounts/{notice.AccountId}",
            "billing",
            "warning",
            cancellationToken);
    }
}
