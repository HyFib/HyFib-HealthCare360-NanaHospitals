namespace HyFib.HealthCare360.Modules.Clinical.Domain.Safety;

/// <summary>
/// The prescriber's medical council registration (ERX-02): a doctor practises, and so prescribes, only while registered
/// with a medical council. An e-prescription signed, or a ward medication order written, in the name of a doctor whose
/// registration has lapsed as HR records it (<see cref="IRegistrationStanding"/>) gets a blocking alert that names the
/// registration and when it expired. It goes ahead only with the clinical reason an override needs, audited at Critical.
/// The alert covers every line of the prescription, as the prescriber signs them all: the pharmacy then holds each line
/// until a pharmacist has read it, as for any alert a line was signed over.
/// </summary>
public static class PrescriberRegistrationCheck
{
    /// <summary>The alert's key: one per prescription or ward order.</summary>
    public const string Key = "registration:medical-council";

    /// <summary>
    /// The blocking alert of a prescription, or a ward order, in the name of <paramref name="prescriber"/>, whose medical
    /// council registration has lapsed (<paramref name="lapsed"/>), over the lines <paramref name="itemIds"/>.
    /// </summary>
    public static SafetyAlert Alert(string prescriber, LapsedRegistration lapsed, IReadOnlyList<Guid> itemIds) =>
        new(Key, SafetyAlertKind.Registration, SafetyAlertSeverity.Major, IsBlocking: true,
            $"REGISTRATION: {prescriber.Trim()}'s {lapsed.Describe()}, and no renewal is on record.",
            "A doctor prescribes only while registered with a State Medical Council or on the National Medical Register. "
            + "Go ahead only for a clinical reason that cannot wait: it is recorded and reviewed. HR records the renewal once it is shown.",
            itemIds);

    /// <summary>The check's result with the prescriber's alert, when there is one, first; every other finding stays.</summary>
    public static SafetyCheckResult With(SafetyCheckResult result, SafetyAlert? alert) =>
        alert is null ? result : new SafetyCheckResult([alert, .. result.Alerts.Where(a => a.Key != alert.Key)]);
}
