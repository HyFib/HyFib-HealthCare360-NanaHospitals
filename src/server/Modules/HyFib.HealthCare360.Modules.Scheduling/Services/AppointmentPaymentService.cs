using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Platform.Integrations;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Modules.Scheduling.Services;

/// <summary>What the portal needs to open the payment gateway's checkout.</summary>
public sealed record PaymentCheckout(string Provider, string OrderId, decimal Amount, string Currency, string? CheckoutKey, string? PaymentLinkUrl);

/// <summary>
/// Optional online prepayment for portal bookings (OA-03, PP-03). The gateway is a Platform abstraction that may not
/// be configured (or may be unreachable while the hospital's internet is down): in that case the booking simply
/// becomes "pay at hospital" — a payment problem must never cost the patient their slot. A payment is accepted only
/// after the gateway signature ("order_id|payment_id", Razorpay convention) verifies, or the gateway that took it says
/// so server to server (a hosted page such as Cashfree's returns no signature). The gateway of the booking's order is
/// asked, even after the facility has switched gateways. Nothing is posted to billing
/// here; <see cref="AppointmentPaymentCaptured"/> is raised for Billing to act on.
/// </summary>
public sealed class AppointmentPaymentService(
    HospitalDbContext db,
    IEnumerable<IPaymentGateway> gateways,
    TimeProvider time,
    ILogger<AppointmentPaymentService> logger)
{
    public const string Currency = "INR";

    /// <summary>The configured gateway (the last registration wins, as with any DI service), if any.</summary>
    private IPaymentGateway? Gateway { get; } = gateways.LastOrDefault();

    public bool IsAvailable => Gateway is not null;

    /// <summary>
    /// Creates a gateway order for the fee, or switches the booking to pay-at-hospital. With <paramref name="hosted"/> it
    /// creates a payment link instead, for when the portal cannot open the gateway's checkout (its script is blocked):
    /// the patient pays on the gateway's own page and the portal confirms it with <see cref="VerifyWithGatewayAsync"/>.
    /// The caller saves; before replacing an order the appointment already has, call <see cref="SettleOutstandingOrderAsync"/>.
    /// </summary>
    public async Task<PaymentCheckout?> StartCheckoutAsync(Appointment appointment, bool hosted, CancellationToken ct)
    {
        if (Gateway is null || appointment.FeeAmount <= 0 || !appointment.IsOpen)
        {
            appointment.ChoosePayAtHospital();
            return null;
        }

        var patient = await db.Set<Patient>().AsNoTracking()
            .Where(p => p.Id == appointment.PatientId)
            .Select(p => new { p.FullName, p.Phone, p.Email })
            .FirstOrDefaultAsync(ct);

        try
        {
            var request =
                new CreatePaymentOrder(
                    appointment.FeeAmount,
                    Currency,
                    appointment.Number,
                    $"Consultation fee {appointment.Number}",
                    patient?.FullName,
                    patient?.Phone,
                    patient?.Email,
                    new Dictionary<string, string> { ["appointmentId"] = appointment.Id.ToString(), ["module"] = "scheduling" });
            var order = hosted
                ? await Gateway.CreatePaymentLinkAsync(request, appointment.FacilityId, ct)
                : await Gateway.CreateOrderAsync(request, appointment.FacilityId, ct);

            var attached = appointment.AttachPaymentOrder(order.Provider, order.OrderId, time.GetUtcNow());
            if (attached.IsFailure)
            {
                return null;
            }

            return new PaymentCheckout(order.Provider, order.OrderId, order.Amount, order.Currency, order.CheckoutKey, order.PaymentLinkUrl);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Payment gateway {Provider} could not create an order for appointment {AppointmentId}; switching to pay at hospital",
                Gateway.Provider, appointment.Id);
            appointment.ChoosePayAtHospital();
            return null;
        }
    }

    /// <summary>
    /// What became of the order the appointment already has, asked before a new one replaces it, so the patient is not
    /// asked to pay for a booking already paid. A captured order is recorded (the caller saves); one still being paid, or
    /// a gateway that cannot say, stops a new order. An order that was never paid may be replaced: it is remembered, and
    /// money taken on it later is found by <see cref="CheckReplacedOrderAsync"/>.
    /// </summary>
    public async Task<Result> SettleOutstandingOrderAsync(Appointment appointment, CancellationToken ct)
    {
        if (Gateway is null || appointment.GatewayOrderId is not { } orderId || appointment.PaymentStatus == AppointmentPaymentStatus.PaidOnline)
        {
            return Result.Success();
        }

        PaymentStatusResult status;
        try
        {
            status = await Gateway.GetStatusAsync(orderId, appointment.PaymentProvider, appointment.FacilityId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not read the status of gateway order {OrderId} before replacing it for appointment {AppointmentId}", orderId, appointment.Id);
            return Error.Rule("payment.gateway_unavailable", "The payment gateway could not be reached. Try again shortly.");
        }

        return status switch
        {
            { Status: GatewayPaymentStatus.Captured, PaymentId: { } paymentId } =>
                appointment.MarkPaidOnline(orderId, paymentId, status.AmountPaid ?? appointment.FeeAmount, PaidAt(status, time.GetUtcNow())),
            { Status: GatewayPaymentStatus.Captured or GatewayPaymentStatus.Pending } =>
                Error.Rule("payment.in_progress", "A payment for this appointment is still being processed. Check its status again in a few minutes."),
            _ => Result.Success(),
        };
    }

    /// <summary>
    /// Verifies the checkout signature and records the payment. When the gateway can report the order status, a
    /// failed/unpaid order is rejected even if a signature was supplied. The caller saves.
    /// </summary>
    public async Task<Result> ConfirmAsync(Appointment appointment, string orderId, string paymentId, string signature, CancellationToken ct)
    {
        if (Gateway is null)
        {
            return Error.Rule("payment.unavailable", "Online payment is not available right now. Please pay at the hospital.");
        }

        // An order the booking had before its current one: one it replaced, or one a booking moved here carried (FO-6).
        ReplacedPaymentOrder? replaced = null;
        if (!string.Equals(appointment.GatewayOrderId, orderId, StringComparison.Ordinal))
        {
            replaced = OpenReplacedOrders(appointment).FirstOrDefault(o => string.Equals(o.OrderId, orderId, StringComparison.Ordinal));
            if (replaced is null)
            {
                return Error.Rule("payment.order_mismatch", "This payment does not belong to this appointment.");
            }
        }

        // A carried order was made at the facility of the booking that moved, perhaps another branch with its own gateway
        // account: it is checked with that account.
        var provider = replaced?.Provider ?? appointment.PaymentProvider;
        var facilityId = replaced?.FacilityId ?? appointment.FacilityId;
        if (!Gateway.VerifySignature($"{orderId}|{paymentId}", signature, provider, facilityId))
        {
            logger.LogWarning("Rejected payment confirmation with an invalid signature for appointment {AppointmentId}", appointment.Id);
            return Error.Forbidden("payment.invalid_signature", "The payment could not be verified. If money was deducted, it will be refunded automatically.");
        }

        var amount = appointment.FeeAmount;
        var paidAt = time.GetUtcNow();
        try
        {
            var status = await Gateway.GetStatusAsync(orderId, provider, facilityId, ct);
            if (status.Status is not (GatewayPaymentStatus.Captured or GatewayPaymentStatus.Pending))
            {
                return Error.Rule("payment.not_captured", "The payment has not been completed. Please try again or pay at the hospital.");
            }

            amount = status.AmountPaid ?? amount;
            paidAt = PaidAt(status, paidAt);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The signature already proves the payment; the status call is a second opinion only.
            logger.LogInformation(ex, "Could not fetch gateway status for order {OrderId}; relying on the verified signature", orderId);
        }

        if (replaced is not null)
        {
            var taken = appointment.TakeReplacedOrderPayment(replaced, paymentId, amount, paidAt, time.GetUtcNow());
            return taken.IsFailure ? taken.Error! : Result.Success();
        }

        return appointment.MarkPaidOnline(orderId, paymentId, amount, paidAt);
    }

    /// <summary>
    /// The booking a payment for <paramref name="appointment"/> goes to now: the booking itself, or, once it was moved
    /// (rescheduled), the booking it was moved to, following each move. A booking moved before its payment went through
    /// hands its open orders on with it (FO-6), so the patient who pays the checkout they had open, or comes back to check
    /// it, pays the booking they have: the portal answers for that booking, never "not this appointment's payment". The
    /// booking's earlier orders no payment was found on are loaded with it (<see cref="Appointment.ReplacedOrders"/>), for
    /// <see cref="ConfirmAsync"/> and <see cref="VerifyWithGatewayAsync"/> to find a payment on.
    /// </summary>
    public async Task<Appointment> CarrierAsync(Appointment appointment, CancellationToken ct)
    {
        var current = appointment;
        for (var moves = 0; moves < MaxMoves && current.Status == AppointmentStatus.Rescheduled && current.RescheduledToId is { } next; moves++)
        {
            var replacement = await db.Set<Appointment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .FirstOrDefaultAsync(a => a.Id == next && a.PatientId == appointment.PatientId, ct);
            if (replacement is null)
            {
                break;
            }

            current = replacement;
        }

        await db.Set<ReplacedPaymentOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(o => o.AppointmentId == current.Id && o.GatewayPaymentId == null)
            .LoadAsync(ct);
        return current;
    }

    /// <summary>How many moves <see cref="CarrierAsync"/> follows, against a chain that never ends.</summary>
    private const int MaxMoves = 20;

    /// <summary>The booking's orders from before its current one that no payment was found on, as loaded (<see cref="CarrierAsync"/>).</summary>
    private static List<ReplacedPaymentOrder> OpenReplacedOrders(Appointment appointment) =>
        [.. appointment.ReplacedOrders.Where(o => o.GatewayPaymentId is null)];

    /// <summary>
    /// Whether money was taken on one of the booking's earlier orders (<see cref="OpenReplacedOrders"/>), recording it
    /// as the booking's payment if so (<see cref="Appointment.TakeReplacedOrderPayment"/>). Null when none was paid, or the
    /// gateway could not say.
    /// </summary>
    private async Task<Result?> PaidOnEarlierOrderAsync(Appointment appointment, CancellationToken ct)
    {
        if (Gateway is null)
        {
            return null;
        }

        foreach (var order in OpenReplacedOrders(appointment))
        {
            PaymentStatusResult status;
            try
            {
                status = await Gateway.GetStatusAsync(order.OrderId, order.Provider ?? appointment.PaymentProvider, order.FacilityId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not read the status of earlier gateway order {OrderId} of appointment {AppointmentId}", order.OrderId, appointment.Id);
                continue;
            }

            if (status is not { Status: GatewayPaymentStatus.Captured, PaymentId: { } paymentId })
            {
                continue;
            }

            var now = time.GetUtcNow();
            var taken = appointment.TakeReplacedOrderPayment(order, paymentId, status.AmountPaid ?? appointment.FeeAmount, PaidAt(status, now), now);
            if (taken.IsFailure)
            {
                return taken.Error!;
            }

            if (appointment.PaymentStatus == AppointmentPaymentStatus.PaidOnline)
            {
                return Result.Success();
            }
        }

        return null;
    }

    /// <summary>
    /// Asks the gateway, server to server, whether the appointment's order was paid, and records the payment if so. A
    /// hosted payment page and the training gateway return no checkout signature, so the portal confirms those with this
    /// check. It is safe to repeat. The caller saves.
    /// </summary>
    public async Task<Result> VerifyWithGatewayAsync(Appointment appointment, CancellationToken ct)
    {
        if (appointment.PaymentStatus == AppointmentPaymentStatus.PaidOnline)
        {
            return Result.Success();
        }

        if (Gateway is null)
        {
            return Error.Rule("payment.unavailable", "Online payment is not available right now. Please pay at the hospital.");
        }

        if (appointment.GatewayOrderId is not { } orderId)
        {
            // A booking moved here before its payment went through has no order of its own yet, but the ones it carried.
            return await PaidOnEarlierOrderAsync(appointment, ct)
                   ?? Error.Rule("payment.not_started", "No online payment was started for this appointment.");
        }

        PaymentStatusResult status;
        try
        {
            status = await Gateway.GetStatusAsync(orderId, appointment.PaymentProvider, appointment.FacilityId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not read the status of gateway order {OrderId} for appointment {AppointmentId}", orderId, appointment.Id);
            return Error.Rule("payment.gateway_unavailable", "The payment gateway could not be reached. Try again shortly.");
        }

        if (status is { Status: GatewayPaymentStatus.Captured, PaymentId: { } paymentId })
        {
            return appointment.MarkPaidOnline(orderId, paymentId, status.AmountPaid ?? appointment.FeeAmount, PaidAt(status, time.GetUtcNow()));
        }

        // Not on its current order: perhaps on one it had before (a checkout left open, or carried from a moved booking).
        return await PaidOnEarlierOrderAsync(appointment, ct)
               ?? Error.Rule("payment.not_captured", "The payment has not been completed. Please try again or pay at the hospital.");
    }

    /// <summary>
    /// Asks the gateway, server to server, whether money was taken on <paramref name="order"/>, an order the appointment had
    /// before its current one, and records it if so (see <see cref="Appointment.TakeReplacedOrderPayment"/>): the booking's
    /// own payment when nothing else paid it, a second payment otherwise. Safe to repeat. The caller saves.
    /// </summary>
    public async Task<Result<ReplacedOrderPayment>> CheckReplacedOrderAsync(Appointment appointment, ReplacedPaymentOrder order, CancellationToken ct)
    {
        if (order.GatewayPaymentId is not null)
        {
            return ReplacedOrderPayment.AlreadyRecorded;
        }

        if (Gateway is null)
        {
            return Error.Rule("payment.unavailable", "Online payment is not available right now.");
        }

        PaymentStatusResult status;
        try
        {
            status = await Gateway.GetStatusAsync(order.OrderId, order.Provider ?? appointment.PaymentProvider, order.FacilityId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not read the status of replaced gateway order {OrderId} of appointment {AppointmentId}", order.OrderId, appointment.Id);
            return Error.Rule("payment.gateway_unavailable", "The payment gateway could not be reached. Try again shortly.");
        }

        var now = time.GetUtcNow();
        return status is { Status: GatewayPaymentStatus.Captured, PaymentId: { } paymentId }
            ? appointment.TakeReplacedOrderPayment(order, paymentId, status.AmountPaid ?? appointment.FeeAmount, PaidAt(status, now), now)
            : Error.Rule("payment.not_captured", "No payment was taken on this order.");
    }

    /// <summary>When the gateway took the money (the advance receipt's time), never later than now.</summary>
    private static DateTimeOffset PaidAt(PaymentStatusResult status, DateTimeOffset now) =>
        status.PaidAt is { } paidAt && paidAt < now ? paidAt : now;
}
