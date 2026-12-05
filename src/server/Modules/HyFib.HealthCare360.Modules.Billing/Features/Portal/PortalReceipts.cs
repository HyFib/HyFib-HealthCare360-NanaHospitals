using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Billing.Features.Portal;

/// <summary>
/// A receipt as the patient sees it in the portal (PP-02): the money received, when and how, what it paid for, and for
/// an online payment the gateway's payment id, the reference the patient's own bank and the gateway's e-mail show. Never
/// the counter, the cashier's name or the receipt's internal note.
/// </summary>
/// <param name="Modes">How it was paid, as the bill's receipts say it ("Cash", "Upi + Card", "PaymentGateway").</param>
/// <param name="PaidOnline">Paid on the payment gateway, from the portal.</param>
/// <param name="PaymentReference">The gateway's payment id of an online payment; none otherwise.</param>
/// <param name="AppointmentId">For an appointment's prepayment, the booking it was paid for (it moves with a rescheduled booking).</param>
/// <param name="ReversedAmount">What a reversal took back as money not received (a chargeback, say).</param>
public sealed record PortalReceipt(
    Guid Id,
    string ReceiptNumber,
    ReceiptPurpose Purpose,
    Guid PatientId,
    string? PatientName,
    decimal Amount,
    string Modes,
    bool PaidOnline,
    string? PaymentReference,
    DateTimeOffset ReceivedAt,
    Guid? BillId,
    string? BillNumber,
    Guid? AppointmentId,
    string? AppointmentNumber,
    decimal ReversedAmount);

internal static class PortalReceipts
{
    /// <summary>The receipts as the portal shows them, in the order given.</summary>
    public static async Task<List<PortalReceipt>> DescribeAsync(HospitalDbContext db, IReadOnlyList<Receipt> receipts, TimeProvider time, CancellationToken ct)
    {
        if (receipts.Count == 0)
        {
            return [];
        }

        var ids = receipts.Select(r => r.Id).ToList();
        var billIds = receipts.Where(r => r.BillId is not null).Select(r => r.BillId!.Value).Distinct().ToList();
        var bills = billIds.Count == 0
            ? []
            : await db.Set<Bill>().AsNoTracking().Where(b => billIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.BillNumber, ct);
        var advances = await db.Set<PatientAdvance>().AsNoTracking()
            .Where(a => ids.Contains(a.ReceiptId))
            .Select(a => new { a.ReceiptId, a.AppointmentId, a.AppointmentNumber })
            .ToDictionaryAsync(a => a.ReceiptId, ct);
        var reversed = await BillQueries.ReversedAsync(db, ids, ct);
        var patients = await PatientQueries.SummariesAsync(db, receipts.Select(r => r.PatientId), BillingTime.Today(time), fullContacts: true, ct);
        return [.. receipts.Select(r =>
        {
            var advance = advances.GetValueOrDefault(r.Id);
            return new PortalReceipt(
                r.Id, r.ReceiptNumber, r.Purpose, r.PatientId, patients.GetValueOrDefault(r.PatientId)?.FullName, r.Amount, r.ModeSummary,
                PaidOnline: r.Source == ReceiptSource.PaymentGateway,
                PaymentReference: GatewayPaymentId(r),
                r.ReceivedAt,
                r.BillId,
                r.BillId is { } bill ? bills.GetValueOrDefault(bill) : null,
                advance?.AppointmentId,
                advance?.AppointmentNumber,
                reversed.GetValueOrDefault(r.Id));
        })];
    }

    /// <summary>The gateway's payment id of an online payment (kept on its payment line); null for any other receipt.</summary>
    public static string? GatewayPaymentId(Receipt receipt) => receipt.Source == ReceiptSource.PaymentGateway
        ? receipt.Payments.FirstOrDefault(p => p.Mode == PaymentMode.PaymentGateway && !string.IsNullOrWhiteSpace(p.ExternalId))?.ExternalId
        : null;
}
