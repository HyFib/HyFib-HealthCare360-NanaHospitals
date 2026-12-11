using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Billing.Features.Payments;

/// <summary>
/// /api/v1/billing/refunds/{id}/payout-ways — the ways an approved refund may be paid out (MB-05), as the server holds
/// them when it is paid (<see cref="RefundPayouts"/>): what came in each way to the money it returns, less what went back
/// that way, and whether that way holds all of it.
/// </summary>
internal static class RefundPayoutEndpoints
{
    public static void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/v1/billing/refunds/{id:guid}/payout-ways", Ways).WithTags("Billing - Payments").RequirePermission(BillingPermissions.PaymentsCollect);

    private static async Task<IResult> Ways(Guid id, HospitalDbContext db, RefundService refunds, PatientAccessGuard guard, CancellationToken ct)
    {
        var refund = await db.Set<Refund>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (refund is null)
        {
            return Error.NotFound(nameof(Refund), id).ToProblem();
        }

        // How the patient paid is opened as the refund itself is (EHR-07).
        var access = await guard.EnsureCanOpenAsync(refund.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        // The gateway way holds the refund only when one online payment of this money can be reversed for all of it, as
        // paying it out that way needs (RefundService.GatewayPaymentForAsync).
        var ways = await RefundPayouts.LeftByModeAsync(db, refund, ct);
        var reversible = ways.Left.GetValueOrDefault(PaymentMode.PaymentGateway) >= refund.Amount && await refunds.GatewayPaymentForAsync(refund, ct) is not null;
        return TypedResults.Ok(RefundPayouts.Ways(refund, ways, reversible));
    }
}

/// <summary>
/// The ways a refund may be paid out: the ways its money came in (largest first, each with what is left to pay back that
/// way and whether that holds all of the refund), then a bank transfer and a cheque, which return any of it.
/// </summary>
/// <param name="Stay">The money is an admission's (its advances and bills), not one bill's.</param>
/// <param name="Preferred">The way to offer first: the first way the money came in that holds all of it, else a bank transfer.</param>
public sealed record RefundPayoutWays(Guid RefundId, decimal Amount, bool Stay, IReadOnlyList<RefundPayoutWay> Ways, PaymentMode Preferred);

/// <param name="Left">What came in this way and was not paid back that way yet; null for a bank transfer or cheque, which take any of it.</param>
/// <param name="Covers">The whole refund may go back this way (a refund is paid out one way).</param>
public sealed record RefundPayoutWay(PaymentMode Mode, decimal? Left, bool Covers);
