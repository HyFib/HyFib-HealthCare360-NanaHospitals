namespace HyFib.HealthCare360.Modules.Scheduling.Domain;

/// <summary>
/// A reminder the reminder job sent (or deliberately skipped) for an appointment, once per kind (OA-04), the notice that a
/// doctor's leave or a session change takes the booking away (<see cref="AppointmentReminder.DoctorUnavailable"/>), and the
/// mark that a change to the booking's weekly session stranded it (<see cref="AppointmentReminder.SessionStranded"/>).
/// It is kept here and not on the appointment, so a reminder pass never changes the appointment row: the row's version is
/// what the desk holds while it checks the patient in or changes the booking, and a reminder is not a change to the booking.
/// </summary>
public sealed class AppointmentReminderSent
{
    public const string Table = "appointment_reminders";

    public Guid AppointmentId { get; set; }

    public AppointmentReminder Kind { get; set; }

    /// <summary>
    /// When it was sent; for a notice, when the booking was found stranded and its patient was to be told; for a session's
    /// mark, when the change to the session stranded the booking.
    /// </summary>
    public DateTimeOffset SentAt { get; set; }

    /// <summary>
    /// The messages a notice queued, one per channel (their notification log ids), so the front office's list shows each
    /// booking's own: null while the notice waits for the outbox to queue them. They are kept only once the messages are
    /// queued, in the same transaction, so a delivery that fails on the way leaves the notice waiting for the retry.
    /// </summary>
    public List<Guid>? NotificationLogIds { get; set; }
}
