namespace HyFib.HealthCare360.Modules.Billing.Domain;

// Billing-internal domain events. Cross-module events (BillFinalized, BillCancelled, PaymentReceived, RefundPaid) live in
// Platform.Contracts.

/// <summary>
/// The patient's share of a bill is settled in full, whatever settled it: a payment by any route (counter, POS, gateway),
/// an IP or patient advance adjusted against it, the payer's cover of a bill born settled, or a credit note or write-off
/// clearing what was due. Raised on each move to Paid, so a bill that owes again and is settled again raises it again.
/// Drives doctor-fee accrual for facilities that accrue on payment.
/// </summary>
public sealed record BillPaid(Guid BillId, Guid FacilityId) : DomainEvent;

/// <summary>
/// A bill that was paid in full owes again: money recorded on it never arrived (a receipt reversal). Doctor fees accrued
/// on payment are reversed, and accrue again when the bill is paid.
/// </summary>
public sealed record BillPaymentReversed(Guid BillId, Guid FacilityId) : DomainEvent;
