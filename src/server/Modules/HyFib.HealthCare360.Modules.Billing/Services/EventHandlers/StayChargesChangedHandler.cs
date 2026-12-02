using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Messaging;

namespace HyFib.HealthCare360.Modules.Billing.Services.EventHandlers;

/// <summary>
/// The charges of a stay whose discharge with dues management approved changed in the unit of work being saved: the
/// approval is checked against the dues the save leaves, and withdrawn when they grew past those it was given for
/// (<see cref="IpBillingService.RecheckDischargeApprovalAsync"/>). Checked once the unit of work is known, so a charge
/// reversed and charged again for less, as a day's bed charge is when a back-dated transfer changes its bed, leaves it.
/// </summary>
internal sealed class StayChargesChangedHandler(IpBillingService ip) : IDomainEventHandler<StayChargesChanged>
{
    public Task HandleAsync(StayChargesChanged changed, CancellationToken cancellationToken) =>
        ip.RecheckDischargeApprovalAsync(changed, cancellationToken);
}
