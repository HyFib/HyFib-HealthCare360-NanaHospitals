using HyFib.HealthCare360.Modules.Billing.Documents;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Localization;

namespace HyFib.HealthCare360.Modules.Billing.Features.Portal;

/// <summary>
/// /api/v1/portal/receipts — the receipts of the patients linked to the signed-in mobile number (PP-02, SRS revision 2.3):
/// their online payments, newest first (an appointment's prepayment, which no bill shows, and a bill paid online); the
/// receipts of one appointment, which follow a rescheduled booking; one receipt; and the hospital's PDF of it. A receipt
/// of a bill is shown on the bill's page as well. Payer settlements are the insurer's money and are never shown, and a
/// receipt of a patient the number does not reach is refused by its id (<see cref="PortalPatientScope"/>).
/// </summary>
internal static class PortalReceiptEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/portal/receipts").WithTags("Patient Portal").RequirePermission(PatientsPermissions.Portal)
            .RequireFeature(FeatureKeys.PatientPortal);
        group.MapGet("/", List);
        group.MapGet("/{id:guid}", Get);
        group.MapGet("/{id:guid}/pdf", Pdf);
    }

    /// <summary>
    /// The online payments of the patients the number reaches (or of one of them); with <paramref name="appointmentId"/>,
    /// the receipts of that booking's prepayment instead: the money paid for it, and the payment it carries when it
    /// replaced a booking that was moved.
    /// </summary>
    private static async Task<IResult> List(
        Guid? patientId, Guid? appointmentId, PortalPatientScope scope, HospitalDbContext db, TimeProvider time, CancellationToken ct)
    {
        var accessible = await scope.AccessiblePatientIdsAsync(ct);
        if (patientId is { } requested && !accessible.Contains(requested))
        {
            return Denied();
        }

        IQueryable<Receipt> receipts = db.Set<Receipt>();
        if (appointmentId is { } bookingId)
        {
            var booking = await db.Set<Appointment>().AsNoTracking()
                .Where(a => a.Id == bookingId)
                .Select(a => new { a.PatientId, a.GatewayPaymentId })
                .FirstOrDefaultAsync(ct);
            if (booking is null)
            {
                return Error.NotFound(nameof(Appointment), bookingId).ToProblem();
            }

            if (!accessible.Contains(booking.PatientId))
            {
                return Denied();
            }

            var paymentId = booking.GatewayPaymentId;
            var prepaid = db.Set<PatientAdvance>()
                .Where(a => a.AppointmentId == bookingId || (paymentId != null && a.GatewayPaymentId == paymentId))
                .Select(a => a.ReceiptId);
            receipts = receipts.Where(r => prepaid.Contains(r.Id));
        }
        else
        {
            receipts = receipts.Where(r => r.Source == ReceiptSource.PaymentGateway);
        }

        var ids = patientId is { } one ? [one] : accessible.ToList();
        var rows = await receipts.AsNoTracking().Include(r => r.Payments)
            .Where(r => ids.Contains(r.PatientId) && r.Purpose != ReceiptPurpose.PayerSettlement)
            .OrderByDescending(r => r.ReceivedAt)
            .ToListAsync(ct);
        return TypedResults.Ok(await PortalReceipts.DescribeAsync(db, rows, time, ct));
    }

    private static async Task<IResult> Get(Guid id, PortalPatientScope scope, HospitalDbContext db, TimeProvider time, CancellationToken ct)
    {
        var receipt = await FindVisibleAsync(db, scope, id, ct);
        return receipt.IsFailure
            ? receipt.Error!.ToProblem()
            : TypedResults.Ok((await PortalReceipts.DescribeAsync(db, [receipt.Value], time, ct)).Single());
    }

    /// <summary>The receipt as a PDF, laid out on the server (ADR-012) in the language the patient reads the portal in.</summary>
    private static async Task<IResult> Pdf(
        Guid id, PortalPatientScope scope, HospitalDbContext db, DocumentAssets assets, IPdfRenderer renderer, IAuditLogger audit, TimeProvider time,
        HttpContext http, CancellationToken ct)
    {
        var found = await FindVisibleAsync(db, scope, id, ct);
        if (found.IsFailure)
        {
            return found.Error!.ToProblem();
        }

        var receipt = found.Value;
        var shown = (await PortalReceipts.DescribeAsync(db, [receipt], time, ct)).Single();
        var uhid = (await PatientQueries.SummariesAsync(db, [receipt.PatientId], BillingTime.Today(time), fullContacts: false, ct))
            .GetValueOrDefault(receipt.PatientId)?.Uhid;
        var source = new ReceiptDocumentSource(
            receipt.FacilityId, shown.ReceiptNumber, shown.ReceivedAt, shown.Purpose, shown.Amount, shown.ReversedAmount, shown.PatientName, uhid,
            shown.BillNumber, shown.AppointmentNumber,
            [.. receipt.Payments.Select(p => new ReceiptDocumentLine(p.Mode, p.Amount, p.Reference, p.ExternalId))]);
        await audit.PatientRecordAccessedAsync(receipt.PatientId, $"Downloaded receipt {receipt.ReceiptNumber} as a PDF (patient portal)", ct);
        return await (await ReceiptDocument.BuildAsync(source, assets, DocumentText.For(http.PatientLanguage()), ct)).ToPdfAsync(renderer, ct);
    }

    /// <summary>A receipt the portal shows (any but a payer settlement), of a patient the signed-in number reaches.</summary>
    private static async Task<Result<Receipt>> FindVisibleAsync(HospitalDbContext db, PortalPatientScope scope, Guid id, CancellationToken ct)
    {
        var receipt = await db.Set<Receipt>().AsNoTracking().Include(r => r.Payments)
            .FirstOrDefaultAsync(r => r.Id == id && r.Purpose != ReceiptPurpose.PayerSettlement, ct);
        if (receipt is null)
        {
            return Error.NotFound(nameof(Receipt), id);
        }

        var access = await scope.EnsureAccessAsync(receipt.PatientId, ct);
        return access.IsFailure ? access.Error! : receipt;
    }

    private static IResult Denied() => Error.Forbidden("portal.patient_denied", "This record is not linked to your mobile number.").ToProblem();
}
