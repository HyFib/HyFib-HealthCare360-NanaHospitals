using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Scheduling.Domain;

namespace HyFib.HealthCare360.Modules.Billing.Features.Portal;

/// <summary>
/// /api/v1/portal/payments/latest — the online payment started last in the portal for a patient on the signed-in mobile
/// number (PP-03). The gateway's own (hosted) payment page sends every patient back to one address of the hospital's
/// (<c>integrations.payment.paymentLinkCallbackUrl</c>); the portal asks here which bill or appointment they were paying,
/// and that page confirms the payment with the gateway. The server remembers it, not the browser: nothing about the
/// payment is kept in the browser's storage, and it survives a tab the phone closed while the patient was in a UPI app.
/// </summary>
internal static class PortalPaymentEndpoints
{
    /// <summary>
    /// How long after starting a payment the patient is taken back to it. A patient who comes back later, or who paid a
    /// link the hospital sent by SMS, sees the general thank-you page; the gateway's webhook records the payment either way.
    /// A hosted payment link lasts at least this long (<c>paymentLinkExpiryHours</c> is one hour or more).
    /// </summary>
    internal static readonly TimeSpan ReturnWindow = TimeSpan.FromHours(1);

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/portal/payments").WithTags("Patient Portal").RequirePermission(PatientsPermissions.Portal)
            .RequireFeature(FeatureKeys.PatientPortal);
        group.MapGet("/latest", Latest);
    }

    /// <summary>
    /// The payment started last within <see cref="ReturnWindow"/>, whatever has become of it since: a bill's gateway
    /// order made with "Pay now", or an appointment's online payment (at booking, or "Pay now"). None is 204.
    /// </summary>
    private static async Task<IResult> Latest(PortalPatientScope scope, HospitalDbContext db, TimeProvider time, CancellationToken ct)
    {
        var accessible = (await scope.AccessiblePatientIdsAsync(ct)).ToList();
        var since = time.GetUtcNow() - ReturnWindow;
        var bill = await db.Set<GatewayOrder>().AsNoTracking()
            .Where(o => o.Channel == PaymentChannel.Portal && o.BillId != null && accessible.Contains(o.PatientId) && o.CreatedAt >= since)
            .OrderByDescending(o => o.CreatedAt)
            .Select(o => new { o.Id, BillId = o.BillId!.Value, o.CreatedAt })
            .FirstOrDefaultAsync(ct);
        var appointment = await db.Set<Appointment>().AsNoTracking()
            .Where(a => accessible.Contains(a.PatientId) && a.PaymentStartedAt >= since)
            .OrderByDescending(a => a.PaymentStartedAt)
            .Select(a => new { a.Id, StartedAt = a.PaymentStartedAt!.Value })
            .FirstOrDefaultAsync(ct);

        if (appointment is not null && (bill is null || appointment.StartedAt > bill.CreatedAt))
        {
            return TypedResults.Ok(new PortalStartedPayment(PortalPaymentKind.Appointment, null, null, appointment.Id, appointment.StartedAt));
        }

        return bill is null
            ? TypedResults.NoContent()
            : TypedResults.Ok(new PortalStartedPayment(PortalPaymentKind.Bill, bill.BillId, bill.Id, null, bill.CreatedAt));
    }
}
