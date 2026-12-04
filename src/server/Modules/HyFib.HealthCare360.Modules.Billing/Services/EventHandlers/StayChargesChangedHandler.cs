using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Messaging;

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
