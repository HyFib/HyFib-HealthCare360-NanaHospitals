using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Platform.Contracts;

// Cross-module domain events. They live in Platform so modules can react to each other without compile-time
// dependencies (a module references only lower layers). They are raised from aggregate methods and dispatched
// in-process before SaveChanges commits, so handlers join the same transaction (all-or-nothing).
// Handlers: implement IDomainEventHandler<TEvent> anywhere in a module assembly — they are discovered automatically.

public enum OrderPriority
{
    Routine = 0,
    Urgent,
    Stat,
}

/// <summary>
/// A clinician ordered a service (lab test, imaging, cardiology test, procedure, physiotherapy, dialysis, diet,
/// blood). Raised by Clinical; Diagnostics / SpecialtyCare / SupportServices create work items, Billing may price it.
/// </summary>
public sealed record ServiceOrderPlaced(
    Guid OrderItemId,
    Guid OrderId,
    string OrderNumber,
    Guid PatientId,
    Guid? VisitId,
    Guid? AdmissionId,
    Guid FacilityId,
    Guid ServiceItemId,
    string ServiceCode,
    string ServiceName,
    ServiceCategory Category,
    OrderPriority Priority,
    Guid? OrderingPractitionerId,
    string? ClinicalNotes,
    DateTimeOffset OrderedAt,
    // Set for tests that are components of a health-checkup package: billed once under the package, never per line.
    Guid? PackageBookingId = null,
    // Units requested (e.g. blood units, physiotherapy sessions); 1 for ordinary tests.
    int Quantity = 1) : DomainEvent
{
    public bool IsPackageComponent => PackageBookingId is not null;
}

public sealed record ServiceOrderCancelled(Guid OrderItemId, Guid PatientId, string Reason) : DomainEvent;

/// <summary>
/// A department began the work of an order line it gives over time: the first dialysis session of a dialysis order started,
/// the first physiotherapy session given, the first unit of blood issued. Raised by the department's module; Clinical moves the
/// line from Ordered to In progress.
/// </summary>
public sealed record ServiceOrderStarted(Guid OrderItemId, Guid PatientId, DateTimeOffset StartedAt) : DomainEvent;

/// <summary>
/// A department gave all the work an order line asked for: the last of the dialysis sessions ordered, the physiotherapy
/// referral completed, the last of the units of blood requested issued (or the request closed with some of them, the rest
/// no longer to come). Raised by the department's module; Clinical completes the line, with <paramref name="Reference"/> (what
/// the department knows the work by, at most 64 characters: the last session's number, the referral's or the blood request's
/// id) as its result reference. A line a released report completes is completed by <see cref="DiagnosticReportReleased"/>
/// instead.
/// </summary>
public sealed record ServiceOrderCompleted(Guid OrderItemId, Guid PatientId, DateTimeOffset CompletedAt, string? Reference) : DomainEvent;

/// <summary>
/// A department ended the work of an order line before any of it was given or its result reported: the physiotherapist cancelled
/// the referral, the blood bank the request, the theatre desk the surgery, the laboratory the test, radiology or cardiology the
/// study, or the end of the patient's stay closed it. Raised by the department's module; Clinical cancels the line, with
/// <paramref name="Reason"/> as the doctor reads it on the order. The other way round from <see cref="ServiceOrderCancelled"/>,
/// with which Clinical tells the departments: the department that raises this has ended its own work, so Clinical tells nobody. A
/// department that ends its work because the line was cancelled raises it too; the line is closed already, and stays as it is.
/// </summary>
public sealed record ServiceOrderWithdrawn(Guid OrderItemId, Guid PatientId, string Reason) : DomainEvent;

public sealed record PrescriptionLine(
    Guid LineId,
    Guid? DrugItemId,
    string DrugName,
    string? GenericName,
    string? Strength,
    string? DosageForm,
    string? Route,
    string Dose,
    string Frequency,
    int DurationDays,
    decimal Quantity,
    string? Instructions,
    bool IsControlledDrug,
    string? SafetyOverride = null);

/// <summary>
/// A doctor signed an e-prescription (ERX-03). Pharmacy queues it for dispensing. A line signed over a blocking safety
/// alert (an allergy, a contraindicated interaction, a dose above the maximum) carries the alerts it was signed over
/// (<see cref="PrescriptionLine.SafetyOverride"/>), and <paramref name="SafetyOverrideReason"/> is the prescriber's reason:
/// the pharmacy does not dispense such a line until a pharmacist has acknowledged it. <paramref name="SignedByUserId"/> is
/// the account that signed it, which may not acknowledge its own override.
/// </summary>
public sealed record PrescriptionSigned(
    Guid PrescriptionId,
    string PrescriptionNumber,
    Guid PatientId,
    Guid? VisitId,
    Guid? AdmissionId,
    Guid FacilityId,
    Guid PractitionerId,
    bool IsInpatient,
    IReadOnlyList<PrescriptionLine> Lines,
    DateTimeOffset SignedAt,
    string? SafetyOverrideReason = null,
    Guid? SignedByUserId = null) : DomainEvent;

public sealed record PrescriptionCancelled(Guid PrescriptionId, Guid PatientId, string Reason) : DomainEvent;

/// <summary>
/// Clinical told the patient their prescription is ready (the "prescription shared" message, ERX-04): when the doctor
/// signed it, or, where the hospital requires the doctor's DSC, once signed with it. Raised once per prescription.
/// </summary>
public sealed record PrescriptionSharedWithPatient(
    Guid PrescriptionId,
    Guid PatientId,
    Guid? VisitId,
    Guid FacilityId,
    Guid PractitionerId,
    bool IsInpatient,
    DateTimeOffset SignedAt) : DomainEvent;

/// <summary>Raised by Inpatient on admission; Billing opens the IP account, Dietary/Pharmacy start ward workflows.</summary>
public sealed record PatientAdmitted(
    Guid AdmissionId,
    string AdmissionNumber,
    Guid PatientId,
    Guid VisitId,
    Guid FacilityId,
    Guid? WardId,
    Guid? BedId,
    Guid? BedServiceItemId,
    Guid? AdmittingPractitionerId,
    PayerType PayerType,
    DateTimeOffset AdmittedAt) : DomainEvent;

/// <summary>The patient moved to another bed, possibly in another ward; Billing prices later services for the new bed class.</summary>
public sealed record PatientTransferred(
    Guid AdmissionId,
    Guid PatientId,
    Guid? FromBedId,
    Guid ToBedId,
    Guid? ToBedServiceItemId,
    DateTimeOffset TransferredAt,
    Guid? ToWardId = null) : DomainEvent;

/// <summary>
/// The early warning chart a set of vital signs is scored on (Clinical chooses it): NEWS2 for adults of 16 and over
/// (Royal College of Physicians, 2017), a paediatric early warning score for children under 16 on the model of NHS
/// England's national PEWS (only where the hospital has switched it on: its respiration and heart-rate bands await the
/// paediatricians' sign-off), and the national maternity early warning score for a woman who is pregnant or within six
/// weeks after a delivery (MEWS, NHS England). Stored as a word, so new charts are added at the end.
/// </summary>
public enum EarlyWarningChart
{
    News2 = 0,
    Pews,
    Mews,
}

/// <summary>What an early warning score calls for from the ward: no more than the chart's observations, an urgent review, or an emergency response.</summary>
public enum EarlyWarningCall
{
    None = 0,
    Urgent,
    Emergency,
}

/// <summary>A set of vital signs' early warning score, on the chart the patient is scored on.</summary>
/// <param name="Level">
/// The chart's own escalation level in words: NEWS2 low, low-medium, medium or high; PEWS none, low, medium, high or
/// emergency; MEWS low, low-medium, medium or high.
/// </param>
/// <param name="Call">What the level asks of the ward (<see cref="EarlyWarningCall"/>).</param>
/// <param name="IsComplete">Every parameter the chart scores was taken; a score from fewer can only rise.</param>
/// <param name="Summary">"NEWS2 6", "PEWS 7 (medium)", "MEWS 3 (low-medium)": names the score, for notifications and lists.</param>
public sealed record EarlyWarningResult(EarlyWarningChart Chart, int Total, string Level, EarlyWarningCall Call, bool IsComplete, string Summary);

/// <summary>
/// A set of vital signs was recorded (Clinical). Carries its early warning score on the chart the patient is scored on
/// (<see cref="EarlyWarning"/>: NEWS2, PEWS or MEWS; null when nothing the chart reads was measured) and, when that chart
/// is NEWS2, the same score in the NEWS2 fields: Inpatient raises an early-warning escalation for a patient in a bed when
/// the score calls for an urgent review or an emergency response.
/// </summary>
public sealed record VitalSignsRecorded(
    Guid VitalSignsId,
    Guid PatientId,
    Guid? FacilityId,
    DateTimeOffset RecordedAt,
    Guid? RecordedByUserId,
    int? News2Total,
    bool News2AnySingleParameterThree,
    bool News2Complete,
    string? News2Summary,
    EarlyWarningResult? EarlyWarning = null) : DomainEvent;

/// <summary>
/// A set of vital signs was marked entered in error (Clinical). Inpatient closes the early-warning escalation those vital
/// signs raised and nobody answered, so a score that was never real does not hold the patient's discharge.
/// </summary>
public sealed record VitalSignsEnteredInError(Guid VitalSignsId, Guid PatientId, string Reason) : DomainEvent;

public sealed record DischargeInitiated(Guid AdmissionId, Guid PatientId, DateTimeOffset InitiatedAt) : DomainEvent;

/// <summary>
/// The discharge was revoked (the clinical condition changed): the stay goes on, and Billing takes the account back to
/// open, so it is not settled while the patient is still in a bed.
/// </summary>
public sealed record DischargeRevoked(Guid AdmissionId, Guid PatientId, DateTimeOffset RevokedAt) : DomainEvent;

public sealed record PatientDischarged(Guid AdmissionId, Guid PatientId, Guid VisitId, string DischargeType, DateTimeOffset DischargedAt) : DomainEvent;

/// <summary>
/// An admission made in error (or for a patient who never arrived) was cancelled. Inpatient cancels the admission's
/// visit in the same transaction, so Billing reacts through <c>VisitCancelled</c>; other modules close what they opened
/// for the admission (diet orders, ward indents, surgery bookings), as they do at discharge.
/// </summary>
public sealed record AdmissionCancelled(Guid AdmissionId, Guid PatientId, Guid VisitId, Guid FacilityId, string Reason, DateTimeOffset CancelledAt) : DomainEvent;

public enum DiagnosticKind
{
    Laboratory = 0,
    Radiology,
    Cardiology,
}

/// <summary>
/// A verified lab/radiology/cardiology report was released (Engagement notifies the patient; EHR shows it).
/// <paramref name="ReferringPractitionerId"/> is the hospital doctor the order names (for a test ordered at the counter, with
/// no clinical order behind it, the doctor the patient was referred by); Clinical files the report for that doctor when there
/// is no clinical order to take the ordering doctor from. <paramref name="FacilityId"/> is the facility the report was made at.
/// </summary>
public sealed record DiagnosticReportReleased(
    Guid ReportId,
    DiagnosticKind Kind,
    Guid PatientId,
    Guid? VisitId,
    Guid? OrderItemId,
    string Title,
    bool HasCriticalFindings,
    DateTimeOffset ReleasedAt,
    Guid? ReferringPractitionerId = null,
    Guid? FacilityId = null) : DomainEvent;

/// <summary>The side of the body a procedure was done on, checked at site marking and WHO Time-out for surgery.</summary>
public enum ProcedureSide
{
    NotApplicable = 0,
    Left,
    Right,
    Bilateral,
}

/// <summary>
/// An operation finished: the patient left the theatre after the WHO Sign-out (OT-03). Raised by SpecialtyCare; Clinical
/// records the procedure on the patient's longitudinal record (EHR-01). <paramref name="ProcedureCode"/> is whatever code
/// the booking carries (an ICD-10-PCS code or the hospital's own service code).
/// </summary>
public sealed record SurgeryCompleted(
    Guid SurgeryBookingId,
    string BookingNumber,
    Guid FacilityId,
    Guid PatientId,
    Guid? AdmissionId,
    Guid? VisitId,
    string? ProcedureCode,
    string ProcedureName,
    ProcedureSide Side,
    Guid? SurgeonId,
    DateTimeOffset? StartedAt,
    DateTimeOffset CompletedAt) : DomainEvent;

public sealed record AppointmentBooked(
    Guid AppointmentId,
    Guid PatientId,
    Guid PractitionerId,
    DateTimeOffset StartsAt,
    string Channel,
    bool IsTelehealth) : DomainEvent;

public sealed record AppointmentCancelled(Guid AppointmentId, Guid PatientId, string? Reason) : DomainEvent;

public sealed record DispensedLine(Guid? PrescriptionLineId, Guid ItemId, string ItemName, string? BatchNumber, decimal Quantity);

/// <summary>Medication issued by OP/IP pharmacy (feeds the nursing medication administration record).</summary>
public sealed record MedicationDispensed(
    Guid DispenseId,
    Guid PatientId,
    Guid? AdmissionId,
    Guid? PrescriptionId,
    IReadOnlyList<DispensedLine> Lines,
    DateTimeOffset DispensedAt) : DomainEvent;

public sealed record PaymentReceived(
    Guid ReceiptId,
    string ReceiptNumber,
    Guid PatientId,
    Guid? BillId,
    Guid? VisitId,
    Guid? AdmissionId,
    decimal Amount,
    string Mode,
    DateTimeOffset ReceivedAt,
    Guid? FacilityId = null) : DomainEvent;

public sealed record BillFinalized(
    Guid BillId,
    string BillNumber,
    Guid PatientId,
    Guid? VisitId,
    Guid? AdmissionId,
    decimal NetAmount,
    DateTimeOffset FinalizedAt,
    Guid? FacilityId = null) : DomainEvent;

/// <summary>
/// A finalized bill was cancelled; whatever was paid on it becomes refundable. Billing reverses doctor-fee accruals in
/// the same transaction; Engagement drops the bill from the patient's spend.
/// </summary>
public sealed record BillCancelled(
    Guid BillId,
    string BillNumber,
    Guid FacilityId,
    Guid PatientId,
    decimal NetAmount,
    string Reason,
    DateTimeOffset CancelledAt) : DomainEvent;

/// <summary>Money went back to the patient (cash, card reversal, UPI, bank transfer, cheque or a gateway refund).</summary>
public sealed record RefundPaid(
    Guid RefundId,
    string RefundNumber,
    Guid FacilityId,
    Guid PatientId,
    Guid? BillId,
    decimal Amount,
    DateTimeOffset PaidAt) : DomainEvent;

/// <summary>
/// Money a receipt recorded from the patient never arrived (a cheque returned unpaid, a payment the bank never settled,
/// or one a training simulator made up): <paramref name="Amount"/> of receipt <paramref name="ReceiptId"/> no longer
/// counts as paid. Engagement takes it off the patient's spend.
/// </summary>
public sealed record PaymentReversed(
    Guid ReversalId,
    string ReversalNumber,
    Guid ReceiptId,
    Guid FacilityId,
    Guid PatientId,
    Guid? BillId,
    decimal Amount,
    DateTimeOffset ReversedAt) : DomainEvent;

/// <summary>
/// A refund recorded as paid out never reached the patient: <paramref name="Amount"/> of refund
/// <paramref name="RefundId"/> counts as the patient's again. Engagement adds it back to the patient's spend.
/// </summary>
public sealed record RefundPayoutReversed(
    Guid ReversalId,
    string ReversalNumber,
    Guid RefundId,
    Guid FacilityId,
    Guid PatientId,
    Guid? BillId,
    decimal Amount,
    DateTimeOffset ReversedAt) : DomainEvent;

/// <summary>
/// Someone replied STOP (<paramref name="OptedOut"/>) or START to the hospital's WhatsApp number. Raised by Integrations
/// once for each newly received reply that is the number's latest, so webhook redeliveries and older replies arriving
/// late raise nothing. The platform records the number's WhatsApp opt-out, which the notification pipeline honours;
/// Engagement updates the marketing consent of the patients registered with the number.
/// </summary>
/// <param name="Phone">The sender's mobile number in E.164.</param>
/// <param name="RepliedAt">When the person sent the reply (WhatsApp's timestamp, or the time it arrived when missing).</param>
/// <param name="ProviderMessageId">The reply's WhatsApp message id (wamid).</param>
/// <param name="FacilityId">The facility whose WhatsApp number received it, when the webhook names one.</param>
public sealed record WhatsAppOptOutChanged(
    string Phone,
    bool OptedOut,
    DateTimeOffset RepliedAt,
    string ProviderMessageId,
    Guid? FacilityId) : DomainEvent;

/// <summary>
/// The retention period for out-patient (<paramref name="Inpatient"/> false) or in-patient medical records changed
/// (see <see cref="Settings.RecordRetention"/>). Raised by Privacy when an administrator changes the schedule; Clinical
/// moves the retention date of the charts already completed by the difference, so every chart follows the schedule.
/// </summary>
public sealed record RecordRetentionChanged(bool Inpatient, int PreviousYears, int Years) : DomainEvent;

/// <summary>
/// A goods receipt was posted into stock (raised by Supply chain, in the posting's transaction). The Tally day book dates
/// a purchase by the day its goods were received (<see cref="IPurchaseAccountsSource"/>), so a receipt posted after that
/// day joins a day book that may have gone to Tally already: Billing then puts that day back in the Tally queue, as it
/// does for an online payment recorded late.
/// </summary>
/// <param name="Number">The goods receipt's number, which its purchase voucher carries.</param>
/// <param name="ReceivedOn">The day the goods were received: the day book the purchase is in.</param>
public sealed record GoodsReceiptPosted(Guid GoodsReceiptId, string Number, Guid FacilityId, DateOnly ReceivedOn, DateTimeOffset PostedAt) : DomainEvent;

/// <summary>
/// A record that belongs to the day book of an earlier day was saved: a sale entered from paper after a downtime is dated
/// at the time on the paper (<see cref="Source"/> names the module's record, <see cref="Reference"/> its number). That day
/// may have gone to Tally already, so Billing puts it back in the Tally queue when it did, as it does for a goods receipt
/// posted late. Raised in the transaction that saves the record, by a module whose entries Billing does not write itself;
/// nothing is raised for a record of today, which tonight's post sends.
/// </summary>
/// <param name="Date">The hospital's (IST) day the record is dated, which is the day book it is in.</param>
/// <param name="Source">The record's kind, for the log: "pharmacy.sale".</param>
/// <param name="Reference">The record's number, which its voucher carries.</param>
public sealed record DayBookEntryBackdated(Guid FacilityId, DateOnly Date, string Source, string Reference) : DomainEvent;
