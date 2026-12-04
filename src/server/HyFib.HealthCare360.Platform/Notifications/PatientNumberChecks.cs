namespace HyFib.HealthCare360.Platform.Notifications;

/// <summary>
/// Decides again, as an SMS or WhatsApp message about a patient goes out, whether it may still go to the number it was
/// queued for. A message is queued when its news is made (a report released, say) and may go out much later (after an
/// internet outage, or once held messages are released after a restore), and what decided it may have changed meanwhile:
/// a record put in a protected category, a number now shared with another patient. A message that carries a document makes
/// it only as it goes (a report's PDF with the results of that moment), so the decision of the moment it was queued is not
/// enough. The module that keeps the rule implements this (found in the modules' assemblies, as approval actions are);
/// with none implemented, every message goes as queued. A message withheld is marked suppressed with
/// <see cref="PatientNumberChecks.WithheldReason"/>, which names no reason a member of staff reading the log need not know.
/// </summary>
public interface IPatientNumberCheck
{
    /// <summary>
    /// Whether <paramref name="number"/> must not be sent the message <paramref name="templateKey"/> about the patient
    /// <paramref name="patientId"/>, now. The message may be to someone other than the patient (a critical result to the
    /// doctor, say): a check keeps to messages to the patient's own number.
    /// </summary>
    Task<bool> WithholdsAsync(Guid patientId, string number, string templateKey, CancellationToken cancellationToken);
}

/// <summary>The reason a message withheld by an <see cref="IPatientNumberCheck"/> shows on the notification log.</summary>
public static class PatientNumberChecks
{
    public const string WithheldReason = "Not sent: this message can't go to the patient's number. Give it to the patient in person.";
}
