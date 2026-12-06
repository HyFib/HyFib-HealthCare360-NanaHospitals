using System.Linq.Expressions;

namespace HyFib.HealthCare360.Modules.Scheduling.Domain;

public enum AppointmentStatus
{
    Booked = 0,

    /// <summary>Confirmed by phone or by online prepayment.</summary>
    Confirmed,

    /// <summary>Arrived; a visit (and queue token) exists.</summary>
    CheckedIn,

    InConsultation,
    Completed,
    Cancelled,
    NoShow,

    /// <summary>Moved to another slot; the replacement appointment carries <see cref="Appointment.RescheduledFromId"/>.</summary>
    Rescheduled,
}

/// <summary>Where the booking came from (PMS-02, OA-*); drives reports and reminder wording.</summary>
public enum AppointmentChannel
{
    WalkIn = 0,
    Phone,
    Online,
    Portal,
    Kiosk,
    WhatsApp,
}

public enum AppointmentVisitType
{
    New = 0,
    FollowUp,
}

public enum AppointmentPaymentStatus
{
    Unpaid = 0,
    PaidOnline,
    PayAtHospital,
}

/// <summary>Coded cancellation reasons (reported in MIS); free text adds detail.</summary>
public enum CancellationReason
{
    PatientRequest = 0,
    DoctorUnavailable,
    HospitalRequest,
    Duplicate,
    PaymentNotReceived,
    Other,
}

public enum CancellationSource
{
    Staff = 0,
    Patient,
    System,
}

public enum AppointmentReminder
{
    DayBefore = 0,
    TwoHoursBefore,

    /// <summary>
    /// The patient is told that the doctor's leave or block, or a change to the doctor's sessions, takes the booking away and
    /// to choose another time (<c>appointment.doctor_unavailable</c>): once each time the booking becomes stranded, however
    /// often the leave is saved. It goes when the booking is stranded no longer, so a later leave over it tells them again.
    /// </summary>
    DoctorUnavailable,

    /// <summary>
    /// Not a message: the mark that a change to the weekly session the booking was taken from (edited or deleted) left it
    /// without a session while its time was still to come. The session's list of stranded bookings is the marked ones that
    /// no session covers now, whichever change stranded them, so a later change to the session keeps them on it, their time
    /// passed or not, until each is rebooked or cancelled. It goes, with the notice, once the booking is stranded no longer.
    /// </summary>
    SessionStranded,
}

/// <summary>Everything <see cref="Appointment.Book"/> needs, already checked against the slot engine.</summary>
public sealed record AppointmentBooking(
    Guid FacilityId,
    Guid PatientId,
    Guid PractitionerId,
    Guid DepartmentId,
    Guid? ScheduleId,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    int SeatNumber,
    AppointmentChannel Channel,
    AppointmentVisitType VisitType,
    bool IsTelehealth,
    string? Room,
    decimal FeeAmount,
    string? Reason,
    string? Notes,
    Guid? BookedByUserId);

/// <summary>
/// A reserved consultation slot with a practitioner (PMS-02, OA-01..05, TEL-01). State changes happen only through
/// the methods below so that every channel (front desk, phone, portal, waitlist, reminders) follows the same rules.
/// Rescheduling never edits the time of a booking: the old row becomes <see cref="AppointmentStatus.Rescheduled"/>
/// and a new row points back to it, so the history of changes is kept. <see cref="SeatNumber"/> (1..capacity) backs
/// a partial unique index that makes over-booking impossible even if two desks book the same slot at once.
/// </summary>
public sealed class Appointment : AuditableEntity, IFacilityScoped
{
    /// <summary>Appointments that still hold their seat in the slot (EF-translatable).</summary>
    public static Expression<Func<Appointment, bool>> HoldsSeatExpression { get; } =
        a => a.Status != AppointmentStatus.Cancelled && a.Status != AppointmentStatus.Rescheduled;

    public Guid FacilityId { get; set; }
    public string Number { get; set; } = string.Empty;
    public Guid PatientId { get; set; }
    public Guid PractitionerId { get; set; }
    public Guid DepartmentId { get; set; }

    /// <summary>The recurring session the slot came from (null for extra sessions).</summary>
    public Guid? ScheduleId { get; set; }

    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public int SeatNumber { get; set; } = 1;
    public AppointmentStatus Status { get; set; }
    public AppointmentChannel Channel { get; set; }
    public AppointmentVisitType VisitType { get; set; }
    public bool IsTelehealth { get; set; }
    public string? Room { get; set; }
    public string? Reason { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset BookedAt { get; set; }
    public Guid? BookedByUserId { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }

    /// <summary>Consultation fee quoted at booking (INR); the bill is raised by Billing.</summary>
    public decimal FeeAmount { get; set; }

    public AppointmentPaymentStatus PaymentStatus { get; set; }
    public string? PaymentProvider { get; set; }
    public string? GatewayOrderId { get; set; }
    public string? GatewayPaymentId { get; set; }
    public decimal? AmountPaid { get; set; }
    public DateTimeOffset? PaidAt { get; set; }

    /// <summary>
    /// When the patient last started paying for the booking online: the portal attached the gateway order they pay with
    /// (<see cref="AttachPaymentOrder"/>, at booking or with "Pay now"). Where the gateway's own page sends the patient
    /// back, the portal asks the server which payment was started last (PP-03), so nothing is kept in the browser.
    /// </summary>
    public DateTimeOffset? PaymentStartedAt { get; set; }

    /// <summary>The gateway orders this booking had before <see cref="GatewayOrderId"/>, which may still be paid.</summary>
    public List<ReplacedPaymentOrder> ReplacedOrders { get; } = [];

    public Guid? VisitId { get; set; }
    public DateTimeOffset? CheckedInAt { get; set; }
    public DateTimeOffset? ConsultationStartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? NoShowAt { get; set; }

    public CancellationReason? CancelReasonCode { get; set; }
    public string? CancelReason { get; set; }
    public CancellationSource? CancelledBy { get; set; }
    public Guid? CancelledByUserId { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }

    public Guid? RescheduledFromId { get; set; }
    public Guid? RescheduledToId { get; set; }

    /// <summary>Set when the booking fulfilled a waitlist request.</summary>
    public Guid? WaitlistEntryId { get; set; }

    /// <summary>Still holds its seat (everything except cancelled and rescheduled).</summary>
    public bool HoldsSeat => Status is not (AppointmentStatus.Cancelled or AppointmentStatus.Rescheduled);

    /// <summary>Booked or confirmed: the patient has not arrived yet, so it may still be changed.</summary>
    public bool IsOpen => Status is AppointmentStatus.Booked or AppointmentStatus.Confirmed;

    /// <summary>Creates the booking and notifies other modules (VirtualCare creates the video session for telehealth).</summary>
    public static Appointment Book(AppointmentBooking booking, string number, DateTimeOffset now)
    {
        var appointment = new Appointment
        {
            FacilityId = booking.FacilityId,
            Number = number,
            PatientId = booking.PatientId,
            PractitionerId = booking.PractitionerId,
            DepartmentId = booking.DepartmentId,
            ScheduleId = booking.ScheduleId,
            StartsAt = booking.StartsAt,
            EndsAt = booking.EndsAt,
            SeatNumber = booking.SeatNumber,
            Status = AppointmentStatus.Booked,
            Channel = booking.Channel,
            VisitType = booking.VisitType,
            IsTelehealth = booking.IsTelehealth,
            Room = booking.Room,
            FeeAmount = booking.FeeAmount,
            Reason = booking.Reason,
            Notes = booking.Notes,
            BookedAt = now,
            BookedByUserId = booking.BookedByUserId,
            PaymentStatus = AppointmentPaymentStatus.Unpaid,
        };
        appointment.Raise(new AppointmentBooked(
            appointment.Id, appointment.PatientId, appointment.PractitionerId, appointment.StartsAt, appointment.Channel.ToString(), appointment.IsTelehealth));
        return appointment;
    }

    public Result Confirm(DateTimeOffset now)
    {
        if (Status == AppointmentStatus.Confirmed)
        {
            return Result.Success();
        }

        if (Status != AppointmentStatus.Booked)
        {
            return NotOpen("confirmed");
        }

        Status = AppointmentStatus.Confirmed;
        ConfirmedAt = now;
        return Result.Success();
    }

    /// <summary>Front-desk check-in is allowed on the day of the appointment only (early or late arrival is fine).</summary>
    public Result EnsureCanCheckIn(DateOnly today, HospitalCalendar calendar)
    {
        if (Status is AppointmentStatus.CheckedIn or AppointmentStatus.InConsultation)
        {
            return Error.Conflict("appointment.already_checked_in", "This appointment is already checked in.", new { visitId = VisitId });
        }

        if (!IsOpen)
        {
            return NotOpen("checked in");
        }

        return calendar.DateOf(StartsAt) == today
            ? Result.Success()
            : Error.Rule("appointment.not_today", "Only today's appointments can be checked in. Reschedule it to today first.");
    }

    /// <summary>Links the visit created at check-in (PMS-03). Repeating it for the same visit is harmless.</summary>
    public Result CheckIn(Guid visitId, DateTimeOffset now)
    {
        if (VisitId == visitId && Status is AppointmentStatus.CheckedIn or AppointmentStatus.InConsultation or AppointmentStatus.Completed)
        {
            return Result.Success();
        }

        if (!IsOpen)
        {
            return NotOpen("checked in");
        }

        Status = AppointmentStatus.CheckedIn;
        VisitId = visitId;
        CheckedInAt = now;
        return Result.Success();
    }

    /// <summary>Reverts a check-in whose visit was cancelled at the desk (for example checked in by mistake).</summary>
    public Result UndoCheckIn(Guid visitId)
    {
        if (VisitId != visitId || Status != AppointmentStatus.CheckedIn)
        {
            return Error.Rule("appointment.not_checked_in", "This appointment is not checked in with that visit.");
        }

        Status = ConfirmedAt is null ? AppointmentStatus.Booked : AppointmentStatus.Confirmed;
        VisitId = null;
        CheckedInAt = null;
        return Result.Success();
    }

    public Result StartConsultation(DateTimeOffset now)
    {
        if (Status == AppointmentStatus.InConsultation)
        {
            return Result.Success();
        }

        if (Status != AppointmentStatus.CheckedIn)
        {
            return Error.Rule("appointment.not_checked_in", "Check the patient in before starting the consultation.");
        }

        Status = AppointmentStatus.InConsultation;
        ConsultationStartedAt = now;
        return Result.Success();
    }

    public Result Complete(DateTimeOffset now)
    {
        if (Status == AppointmentStatus.Completed)
        {
            return Result.Success();
        }

        if (Status is not (AppointmentStatus.CheckedIn or AppointmentStatus.InConsultation))
        {
            return Error.Rule("appointment.not_checked_in", "Only checked-in appointments can be completed.");
        }

        Status = AppointmentStatus.Completed;
        CompletedAt = now;
        return Result.Success();
    }

    /// <summary>
    /// Cancels the booking. <see cref="CancellationReason.PaymentNotReceived"/> is a person's decision at the hospital,
    /// never HC360's: a booking whose online payment was started and never made stays booked, because a payment problem
    /// must never cost the patient their slot (gap #35, decided by the hospital). So that reason needs a member of staff
    /// who is signed in, and nothing that runs on its own (a job, an event handler, the gateway's answer) can give it.
    /// </summary>
    public Result Cancel(CancellationReason code, string? reason, CancellationSource by, Guid? userId, DateTimeOffset now)
    {
        if (code == CancellationReason.PaymentNotReceived && (by != CancellationSource.Staff || userId is null))
        {
            return Error.Rule("appointment.payment_cancel_staff_only", "Only hospital staff can cancel an appointment because the payment was not received.");
        }

        if (Status == AppointmentStatus.Cancelled)
        {
            return Error.Rule("appointment.already_cancelled", "This appointment is already cancelled.");
        }

        if (!IsOpen)
        {
            return Status is AppointmentStatus.CheckedIn or AppointmentStatus.InConsultation
                ? Error.Rule("appointment.checked_in", "The patient has already checked in. Cancel the visit instead.")
                : NotOpen("cancelled");
        }

        if (code == CancellationReason.Other && string.IsNullOrWhiteSpace(reason))
        {
            return Error.Field("reason", "Describe why the appointment is cancelled.");
        }

        Status = AppointmentStatus.Cancelled;
        CancelReasonCode = code;
        CancelReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        CancelledBy = by;
        CancelledByUserId = userId;
        CancelledAt = now;
        Raise(new AppointmentCancelled(Id, PatientId, CancelReason ?? Describe(code)));
        return Result.Success();
    }

    /// <summary>
    /// Moves this booking to <paramref name="replacement"/>: this row keeps its original time with status
    /// Rescheduled; online prepayment moves to the new booking. Other modules see the old booking as cancelled.
    /// <para>
    /// A booking not paid yet hands its gateway orders on too (<see cref="CarryOpenOrdersTo"/>): the patient may still pay
    /// one (a checkout left open on another tab, a UPI request approved late), and that money must pay the booking the patient
    /// now has, or be refunded as a second payment, never stay on the booking that moved. The orders it had before, which the
    /// caller loads into <see cref="ReplacedOrders"/>, go with it.
    /// </para>
    /// </summary>
    public Result MarkRescheduled(Appointment replacement, string? reason, Guid? userId, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            return NotOpen("rescheduled");
        }

        Status = AppointmentStatus.Rescheduled;
        RescheduledToId = replacement.Id;
        CancelReason = string.IsNullOrWhiteSpace(reason) ? $"Rescheduled to {replacement.Number}" : reason.Trim();
        CancelledByUserId = userId;
        CancelledAt = now;

        replacement.RescheduledFromId = Id;
        if (PaymentStatus == AppointmentPaymentStatus.PaidOnline)
        {
            replacement.PaymentStatus = AppointmentPaymentStatus.PaidOnline;
            replacement.PaymentProvider = PaymentProvider;
            replacement.GatewayOrderId = GatewayOrderId;
            replacement.GatewayPaymentId = GatewayPaymentId;
            replacement.AmountPaid = AmountPaid;
            replacement.PaidAt = PaidAt;
            replacement.Status = AppointmentStatus.Confirmed;
            replacement.ConfirmedAt = now;
        }
        else
        {
            CarryOpenOrdersTo(replacement, now);
            if (PaymentStatus == AppointmentPaymentStatus.PayAtHospital)
            {
                replacement.PaymentStatus = AppointmentPaymentStatus.PayAtHospital;
            }
        }

        Raise(new AppointmentCancelled(Id, PatientId, $"Rescheduled to {replacement.Number}"));
        return Result.Success();
    }

    /// <summary>
    /// Hands this unpaid booking's gateway orders to <paramref name="replacement"/> as orders it had before its own
    /// (<see cref="ReplacedOrders"/>): the current one, which this booking no longer names, and each earlier one no payment
    /// was found on. Billing's webhook, re-check and settlement match then find a payment on any of them under the replacement:
    /// the replacement's own payment when nothing else paid it, a second payment, refunded, otherwise
    /// (<see cref="TakeReplacedOrderPayment"/>). An order a payment was already found on stays here, as this booking's history.
    /// </summary>
    private void CarryOpenOrdersTo(Appointment replacement, DateTimeOffset now)
    {
        if (GatewayOrderId is { } open)
        {
            replacement.ReplacedOrders.Add(new ReplacedPaymentOrder
            {
                AppointmentId = replacement.Id,
                FacilityId = FacilityId,
                Provider = PaymentProvider,
                OrderId = open,
                ReplacedAt = now,
            });
            GatewayOrderId = null;
        }

        foreach (var order in ReplacedOrders.Where(o => o.GatewayPaymentId is null).ToList())
        {
            // The order's own key is moved first, so the unit of work sees it re-parented, not orphaned.
            order.AppointmentId = replacement.Id;
            ReplacedOrders.Remove(order);
            replacement.ReplacedOrders.Add(order);
        }
    }

    public Result MarkNoShow(DateTimeOffset now)
    {
        if (Status == AppointmentStatus.NoShow)
        {
            return Result.Success();
        }

        if (!IsOpen)
        {
            return NotOpen("marked as a no-show");
        }

        if (now < StartsAt)
        {
            return Error.Rule("appointment.not_started", "A no-show can be recorded only after the appointment time.");
        }

        Status = AppointmentStatus.NoShow;
        NoShowAt = now;
        return Result.Success();
    }

    /// <summary>
    /// The gateway order the patient pays this booking with. An order it replaces is remembered (see
    /// <see cref="ReplacedOrders"/>): the gateway can still take money on it.
    /// </summary>
    public Result AttachPaymentOrder(string provider, string orderId, DateTimeOffset now)
    {
        if (PaymentStatus == AppointmentPaymentStatus.PaidOnline)
        {
            return Error.Conflict("appointment.already_paid", "This appointment is already paid.");
        }

        if (!IsOpen)
        {
            return NotOpen("paid for");
        }

        Remember(GatewayOrderId, orderId, now);
        PaymentProvider = provider;
        GatewayOrderId = orderId;
        PaymentStatus = AppointmentPaymentStatus.Unpaid;
        PaymentStartedAt = now;
        return Result.Success();
    }

    /// <summary>
    /// Records a payment the gateway took on <paramref name="order"/>, an order this booking had before its current one.
    /// A booking no other payment has paid takes it as its own: that order becomes the booking's again, and the one that
    /// had replaced it is remembered in its place, so money taken on that one later is found too. On a booking another
    /// payment already paid, it is a second payment: recorded on the order and raised (<see cref="AppointmentPaidTwice"/>)
    /// for Billing to keep as an advance and refund. Recording the same payment again changes nothing.
    /// </summary>
    public Result<ReplacedOrderPayment> TakeReplacedOrderPayment(
        ReplacedPaymentOrder order, string paymentId, decimal amount, DateTimeOffset paidAt, DateTimeOffset now)
    {
        if (order.AppointmentId != Id)
        {
            return Error.Rule("payment.order_mismatch", "This payment does not belong to this appointment.");
        }

        if (order.GatewayPaymentId is { } recorded)
        {
            return string.Equals(recorded, paymentId, StringComparison.Ordinal)
                ? ReplacedOrderPayment.AlreadyRecorded
                : Error.Conflict("payment.order_paid", "Another payment is already recorded on this order.");
        }

        if (PaymentStatus == AppointmentPaymentStatus.PaidOnline)
        {
            if (string.Equals(GatewayPaymentId, paymentId, StringComparison.Ordinal))
            {
                return ReplacedOrderPayment.AlreadyRecorded;
            }

            order.GatewayPaymentId = paymentId;
            order.AmountPaid = Money.Round(amount);
            order.PaidAt = paidAt;
            Raise(new AppointmentPaidTwice(
                Id, Number, PatientId, FacilityId, order.AmountPaid.Value, order.Provider ?? PaymentProvider, order.OrderId, paymentId, paidAt));
            return ReplacedOrderPayment.PaidTwice;
        }

        ReplacedOrders.Remove(order);
        Remember(GatewayOrderId, order.OrderId, now);
        PaymentProvider = order.Provider ?? PaymentProvider;
        GatewayOrderId = order.OrderId;
        var paid = MarkPaidOnline(order.OrderId, paymentId, amount, paidAt);
        return paid.IsFailure ? paid.Error! : ReplacedOrderPayment.PaidTheBooking;
    }

    /// <summary>Remembers the booking's order <paramref name="previous"/> when <paramref name="next"/> takes its place.</summary>
    private void Remember(string? previous, string next, DateTimeOffset now)
    {
        if (previous is not null && !string.Equals(previous, next, StringComparison.Ordinal))
        {
            ReplacedOrders.Add(new ReplacedPaymentOrder
            {
                AppointmentId = Id,
                FacilityId = FacilityId,
                Provider = PaymentProvider,
                OrderId = previous,
                ReplacedAt = now,
            });
        }
    }

    /// <summary>
    /// Records a verified online payment. A payment that arrives after the booking was cancelled is still recorded
    /// (money was taken) so Billing can refund it; only an open booking becomes Confirmed.
    /// </summary>
    public Result MarkPaidOnline(string orderId, string paymentId, decimal amount, DateTimeOffset now)
    {
        if (PaymentStatus == AppointmentPaymentStatus.PaidOnline)
        {
            return string.Equals(GatewayPaymentId, paymentId, StringComparison.Ordinal)
                ? Result.Success()
                : Error.Conflict("appointment.already_paid", "This appointment is already paid.");
        }

        if (GatewayOrderId is null || !string.Equals(GatewayOrderId, orderId, StringComparison.Ordinal))
        {
            return Error.Rule("payment.order_mismatch", "This payment does not belong to this appointment.");
        }

        PaymentStatus = AppointmentPaymentStatus.PaidOnline;
        GatewayPaymentId = paymentId;
        AmountPaid = Money.Round(amount);
        PaidAt = now;
        if (Status == AppointmentStatus.Booked)
        {
            Status = AppointmentStatus.Confirmed;
            ConfirmedAt = now;
        }

        Raise(new AppointmentPaymentCaptured(Id, Number, PatientId, PractitionerId, FacilityId, AmountPaid.Value, PaymentProvider, orderId, paymentId, now));
        return Result.Success();
    }

    /// <summary>The patient will pay at the counter (chosen, or the payment gateway is unavailable).</summary>
    public void ChoosePayAtHospital()
    {
        if (PaymentStatus != AppointmentPaymentStatus.PaidOnline)
        {
            PaymentStatus = AppointmentPaymentStatus.PayAtHospital;
        }
    }

    public static string Describe(CancellationReason code) => code switch
    {
        CancellationReason.PatientRequest => "Cancelled at the patient's request",
        CancellationReason.DoctorUnavailable => "Doctor unavailable",
        CancellationReason.HospitalRequest => "Cancelled by the hospital",
        CancellationReason.Duplicate => "Duplicate booking",
        CancellationReason.PaymentNotReceived => "Payment not received",
        _ => "Cancelled",
    };

    private Error NotOpen(string action) => Error.Rule("appointment.not_open", Status switch
    {
        AppointmentStatus.Cancelled => $"A cancelled appointment cannot be {action}.",
        AppointmentStatus.Rescheduled => $"This appointment was rescheduled; the new appointment must be {action} instead.",
        AppointmentStatus.Completed => $"A completed appointment cannot be {action}.",
        AppointmentStatus.NoShow => $"A no-show appointment cannot be {action}.",
        AppointmentStatus.CheckedIn or AppointmentStatus.InConsultation => $"The patient has already arrived; the appointment cannot be {action}.",
        _ => $"This appointment cannot be {action}.",
    });
}

/// <summary>
/// An online prepayment for an appointment was verified (OA-03). Billing can handle it to issue an advance receipt;
/// Scheduling itself never posts to billing.
/// </summary>
public sealed record AppointmentPaymentCaptured(
    Guid AppointmentId,
    string AppointmentNumber,
    Guid PatientId,
    Guid PractitionerId,
    Guid FacilityId,
    decimal Amount,
    string? Provider,
    string GatewayOrderId,
    string GatewayPaymentId,
    DateTimeOffset PaidAt) : DomainEvent;

/// <summary>
/// A booking another payment had already paid online was paid again, on an order it had before its current one (the
/// patient restarted the payment and paid both). Billing keeps the second payment as a patient advance and asks for its
/// refund, which a second person approves.
/// </summary>
public sealed record AppointmentPaidTwice(
    Guid AppointmentId,
    string AppointmentNumber,
    Guid PatientId,
    Guid FacilityId,
    decimal Amount,
    string? Provider,
    string GatewayOrderId,
    string GatewayPaymentId,
    DateTimeOffset PaidAt) : DomainEvent;
