namespace HyFib.HealthCare360.Modules.HR.Domain;

public enum CredentialType
{
    MedicalCouncilRegistration = 0,
    NursingCouncil,
    BLS,
    ACLS,
    Other,
}

/// <summary>How close a credential is to expiry. Ordered so that a later stage is "more urgent".</summary>
public enum CredentialExpiryStage
{
    None = 0,
    DueIn30Days,
    DueIn7Days,
    Expired,
}

/// <summary>
/// Professional licence or certification (medical/nursing council registration, BLS, ACLS…). NABH requires that
/// clinicians practise only with valid credentials, so expiries are tracked and alerted at 30 and 7 days.
/// </summary>
public sealed class Credential : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid EmployeeId { get; set; }
    public CredentialType Type { get; set; }

    /// <summary>Display name, e.g. "Tamil Nadu Medical Council" or "PALS" for <see cref="CredentialType.Other"/>.</summary>
    public string Name { get; set; } = string.Empty;

    public string Number { get; set; } = string.Empty;
    public string? IssuingAuthority { get; set; }
    public DateOnly? IssuedOn { get; set; }

    /// <summary>Null for lifetime registrations.</summary>
    public DateOnly? ExpiresOn { get; set; }

    /// <summary>Scanned certificate in the encrypted file store.</summary>
    public Guid? FileId { get; set; }

    public string? Notes { get; set; }

    /// <summary>Last reminder stage sent, so each stage alerts exactly once even across restarts.</summary>
    public CredentialExpiryStage LastAlertStage { get; set; }

    public DateOnly? LastAlertedOn { get; set; }

    /// <summary>Changes the validity period; a renewed credential starts its reminder cycle again.</summary>
    public void SetValidity(DateOnly? issuedOn, DateOnly? expiresOn)
    {
        if (ExpiresOn != expiresOn)
        {
            LastAlertStage = CredentialExpiryStage.None;
            LastAlertedOn = null;
        }

        IssuedOn = issuedOn;
        ExpiresOn = expiresOn;
    }

    public void MarkAlerted(CredentialExpiryStage stage, DateOnly today)
    {
        LastAlertStage = stage;
        LastAlertedOn = today;
    }
}

/// <summary>Pure expiry rules used by the daily reminder job and the credential screens.</summary>
public static class CredentialExpiryPolicy
{
    public const int FirstReminderDays = 30;
    public const int FinalReminderDays = 7;

    /// <summary>A credential expiring today is still valid today, so it is "due in 7 days", not expired.</summary>
    public static CredentialExpiryStage StageFor(DateOnly? expiresOn, DateOnly today)
    {
        if (expiresOn is not { } expiry)
        {
            return CredentialExpiryStage.None;
        }

        var daysLeft = expiry.DayNumber - today.DayNumber;
        return daysLeft switch
        {
            < 0 => CredentialExpiryStage.Expired,
            <= FinalReminderDays => CredentialExpiryStage.DueIn7Days,
            <= FirstReminderDays => CredentialExpiryStage.DueIn30Days,
            _ => CredentialExpiryStage.None,
        };
    }

    /// <summary>Alert only when the stage has advanced since the last reminder (30 days → 7 days → expired).</summary>
    public static bool ShouldAlert(CredentialExpiryStage current, CredentialExpiryStage lastAlerted) =>
        current != CredentialExpiryStage.None && current > lastAlerted;
}

/// <summary>A council registration lapse as plain values: the council's credential type and the registration that expired last.</summary>
public sealed record CouncilLapse(CredentialType Type, LapsedRegistration Registration);

/// <summary>
/// Whether a clinician's council registration has lapsed on a day: a doctor's medical council registration (TNMC), a
/// nurse's nursing council registration (TNNMC), without which they do not practise. A registration is valid on a day from
/// its issue date (when recorded) to its expiry date (one expiring that day is still valid, one with no expiry date is for
/// life). Lapsed means at least one registration with the council has expired before that day and none is valid that day,
/// so a renewal issued after the gap does not cover the gap. A renewal counts however HR recorded it, as a new credential
/// or as new dates on the old one (<see cref="Credential.SetValidity"/>), except that an edit never moves a registration's
/// issue date past its old expiry date (a renewal after a gap is a new credential, so the gap stays a lapse). Nothing recorded,
/// or nothing yet expired, is not a lapse: HR goes live after the doctors do, and their registrations are entered then. A
/// registration not yet in force (issued after the day, with nothing expired) is treated exactly like none on record.
/// </summary>
public static class CouncilRegistrations
{
    /// <summary>The credential type HR records a council's registrations as.</summary>
    public static CredentialType TypeOf(ProfessionalCouncil council) =>
        council == ProfessionalCouncil.Nursing ? CredentialType.NursingCouncil : CredentialType.MedicalCouncilRegistration;

    /// <summary>
    /// The registration of <paramref name="type"/> among <paramref name="credentials"/> that has lapsed on <paramref name="day"/>:
    /// the one that expired last before that day, when none of the type is valid that day. Null otherwise.
    /// </summary>
    public static Credential? LapsedOn(IEnumerable<Credential> credentials, CredentialType type, DateOnly day)
    {
        var registrations = credentials.Where(c => c.Type == type).ToList();
        return registrations.Any(c => IsValidOn(c, day))
            ? null
            : registrations.Where(c => c.ExpiresOn is { } expiry && expiry < day).MaxBy(c => c.ExpiresOn);
    }

    /// <summary>The council registrations among <paramref name="credentials"/> that have lapsed on <paramref name="day"/>, one per council.</summary>
    public static IReadOnlyList<Credential> LapsedOn(IEnumerable<Credential> credentials, DateOnly day)
    {
        var all = credentials as IReadOnlyCollection<Credential> ?? [.. credentials];
        return [.. new[] { CredentialType.MedicalCouncilRegistration, CredentialType.NursingCouncil }.Select(type => LapsedOn(all, type, day)).OfType<Credential>()];
    }

    /// <summary>The medical and nursing council registration types: the ones that stop a clinician prescribing or being rostered once they lapse.</summary>
    public static bool IsCouncilRegistration(CredentialType type) => type is CredentialType.MedicalCouncilRegistration or CredentialType.NursingCouncil;

    /// <summary>
    /// The council registration lapses among <paramref name="credentials"/> on <paramref name="day"/>, as plain values (so a
    /// later edit of the credentials does not change them): the type and the lapsed registration, one per council.
    /// </summary>
    public static IReadOnlyList<CouncilLapse> LapsesOn(IEnumerable<Credential> credentials, DateOnly day) =>
        [.. LapsedOn(credentials, day).Select(c => new CouncilLapse(c.Type, ToLapsed(c)))];

    /// <summary>
    /// The lapses in <paramref name="before"/> that are gone in <paramref name="after"/> (taken on the same day): a council
    /// whose registration had lapsed and now has none lapsed, because a registration was added, edited or removed, or the
    /// employee record's link to the practitioner moved. HR audits each at Warning, whatever the way it was done.
    /// </summary>
    public static IReadOnlyList<CouncilLapse> LapsesLifted(IReadOnlyList<CouncilLapse> before, IReadOnlyList<CouncilLapse> after) =>
        [.. before.Where(b => after.All(a => a.Type != b.Type))];

    /// <summary>A registration with no expiry date is for life; HR's note says so ("lifetime" or "for life").</summary>
    public static bool SaysLifetime(string? notes) =>
        notes is not null && (notes.Contains("lifetime", StringComparison.OrdinalIgnoreCase) || notes.Contains("for life", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether editing a council registration in place moves its issue date past its old expiry date: that is a renewal, and a
    /// renewal is recorded as a new credential, so the gap between the two stays on record as a lapse.
    /// </summary>
    public static bool MovesIssueDatePastExpiry(CredentialType oldType, DateOnly? oldExpiresOn, CredentialType newType, DateOnly? newIssuedOn) =>
        IsCouncilRegistration(oldType) && IsCouncilRegistration(newType) && oldExpiresOn is { } expiry && newIssuedOn is { } issued && issued > expiry;

    /// <summary>A lapsed registration as the other modules see it (<see cref="IRegistrationStanding"/>).</summary>
    public static LapsedRegistration ToLapsed(Credential registration) =>
        new(registration.Name, registration.Number, registration.ExpiresOn ?? throw new ArgumentException("A registration for life does not lapse.", nameof(registration)));

    /// <summary>Valid on <paramref name="day"/>: issued that day or earlier (or no issue date is recorded), and it expires that day or later, or never.</summary>
    public static bool IsValidOn(Credential registration, DateOnly day) =>
        (registration.IssuedOn is not { } issued || issued <= day) && (registration.ExpiresOn is not { } expiry || expiry >= day);
}
