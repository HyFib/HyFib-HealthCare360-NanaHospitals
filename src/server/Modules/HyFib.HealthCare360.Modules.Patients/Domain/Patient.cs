namespace HyFib.HealthCare360.Modules.Patients.Domain;

public enum PatientCategory
{
    General = 0,
    Staff,
    StaffDependent,
    SeniorCitizen,
    Vip,
    Corporate,
    Insurance,
    GovernmentScheme,
    BelowPovertyLine,
    Charity,
    International,
}

/// <summary>"S/O, D/O, W/O…" as printed on Indian registration cards.</summary>
public enum GuardianRelation
{
    SonOf = 0,
    DaughterOf,
    WifeOf,
    HusbandOf,
    FatherOf,
    MotherOf,
    Guardian,
}

/// <summary>
/// Master patient record, identified by a UHID shared across all facilities of the hospital group.
/// ABHA and Aadhaar are stored encrypted, each with a blind index for search and duplicate detection. Staff see the last
/// four digits of the Aadhaar number; opening it in full takes a permission and a reason, and is recorded
/// (<see cref="AadhaarOpening"/>).
/// </summary>
public sealed class Patient : AuditableEntity
{
    public string Uhid { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string? MiddleName { get; set; }
    public string? LastName { get; set; }

    /// <summary>Denormalised "First Middle Last" used for fuzzy search (trigram index).</summary>
    public string FullName { get; set; } = string.Empty;

    public Gender Gender { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    public bool IsDateOfBirthEstimated { get; set; }
    public BloodGroup BloodGroup { get; set; }
    public MaritalStatus MaritalStatus { get; set; }

    /// <summary>Primary mobile in E.164 (+919876543210).</summary>
    public string? Phone { get; set; }

    /// <summary>
    /// When someone last showed that <see cref="Phone"/> reaches this patient (ASVS V6.6.1): the desk entered a code sent to
    /// it as the patient read it out, the number was changed with a code to the new number, or the portal account of the
    /// number gave the patient's date of birth or UHID. Null until then. See <see cref="IsPhoneVerified"/>.
    /// </summary>
    public DateTimeOffset? PhoneVerifiedAt { get; set; }

    /// <summary>
    /// The number (E.164) that was verified at <see cref="PhoneVerifiedAt"/>. The verification holds only while the record
    /// still has this number, so any change of the number, by whatever route, leaves the new one unverified until it is
    /// verified in turn.
    /// </summary>
    public string? PhoneVerifiedNumber { get; set; }

    public string? AlternatePhone { get; set; }
    public string? Email { get; set; }
    public Address Address { get; set; } = new();

    public string? GuardianName { get; set; }
    public GuardianRelation? GuardianRelation { get; set; }
    public string? EmergencyContactName { get; set; }
    public string? EmergencyContactPhone { get; set; }
    public string? EmergencyContactRelation { get; set; }

    public string? Occupation { get; set; }
    public string? Religion { get; set; }
    public string? Nationality { get; set; } = "Indian";
    public string? PreferredLanguage { get; set; }
    public PatientCategory Category { get; set; }

    /// <summary>The 14-digit ABHA number (digits only), encrypted.</summary>
    [SensitiveData]
    public string? AbhaNumberCipher { get; set; }

    /// <summary>Blind index of the ABHA number, for search and duplicate checks; kept out of the audit trail like the number.</summary>
    [SensitiveData]
    public string? AbhaNumberIndex { get; set; }

    /// <summary>The number as staff see it: <c>XX-XXXX-XXXX-1234</c>.</summary>
    public string? AbhaNumberMasked { get; set; }

    /// <summary>ABHA address (<c>name@abdm</c>, or <c>@sbx</c> on the sandbox), lower case.</summary>
    public string? AbhaAddress { get; set; }

    /// <summary>The last four digits of the Aadhaar number, all that is shown of it.</summary>
    public string? AadhaarLast4 { get; set; }

    /// <summary>
    /// The Aadhaar number, encrypted. Null with a number on record (<see cref="AadhaarIndex"/>) when it was linked before HC360
    /// kept the number in full, or by a fingerprint check: entering it again adds it.
    /// </summary>
    [SensitiveData]
    public string? AadhaarCipher { get; set; }

    /// <summary>Blind index of the Aadhaar number, for search and duplicate checks.</summary>
    [SensitiveData]
    public string? AadhaarIndex { get; set; }

    /// <summary>When the desk ticked that the patient agreed to give the number.</summary>
    public DateTimeOffset? AadhaarConsentAt { get; set; }

    /// <summary>The member of staff who ticked it.</summary>
    public Guid? AadhaarConsentBy { get; set; }

    public Guid? PhotoFileId { get; set; }
    public Guid RegisteredFacilityId { get; set; }
    public DateTimeOffset RegisteredAt { get; set; }

    /// <summary>Restricted record: opening it requires a permission or an audited break-the-glass reason.</summary>
    public bool IsVip { get; set; }

    /// <summary>Confidential kinds of record in the chart (HIV, mental health, MTP): see <see cref="SensitiveCategory"/>.</summary>
    public SensitiveCategory SensitiveCategories { get; set; }

    public bool IsDeceased { get; set; }
    public DateTimeOffset? DeceasedAt { get; set; }
    public Guid? MergedIntoPatientId { get; set; }
    public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;

    public void SetName(string? title, string firstName, string? middleName, string? lastName)
    {
        Title = Clean(title);
        FirstName = firstName.Trim();
        MiddleName = Clean(middleName);
        LastName = Clean(lastName);
        FullName = ComposeFullName(FirstName, MiddleName, LastName);
    }

    public string? AgeDisplay(DateOnly today) => DateOfBirth is { } dob ? Age.Format(dob, today) : null;

    /// <summary>
    /// The record's mobile number is known to reach the patient: it was verified, and it is still the number verified. Only
    /// then does the patient portal show the record to whoever signs in with the number, and do messages to it carry a
    /// report, a prescription, a bill or a discharge summary (VerifiedNumbers).
    /// </summary>
    public bool IsPhoneVerified => Phone is not null && PhoneVerifiedAt is not null && PhoneVerifiedNumber == Phone;

    /// <summary>Records that <see cref="Phone"/>, as it is now, was shown to reach the patient at <paramref name="now"/>. Nothing to verify without a number.</summary>
    public void MarkPhoneVerified(DateTimeOffset now)
    {
        if (Phone is null)
        {
            return;
        }

        PhoneVerifiedAt = now;
        PhoneVerifiedNumber = Phone;
    }

    /// <summary>Call once the UHID is allocated; notifies other modules in the same transaction.</summary>
    public void MarkRegistered() => Raise(new PatientRegistered(Id, Uhid, RegisteredFacilityId));

    public void MarkMergedInto(Guid targetPatientId)
    {
        MergedIntoPatientId = targetPatientId;
        IsActive = false;
        AbhaNumberIndex = null;
        AadhaarIndex = null;
        Raise(new PatientsMerged(Id, targetPatientId));
    }

    /// <summary>
    /// Sets whether the patient is deceased, and since when (null when the time is not known). Marking a living patient
    /// deceased tells other modules in the same transaction (<see cref="PatientDeceased"/>): their bookings end, so no
    /// reminder or offer goes to the family. Taking the mark back tells nobody: what ended stays ended.
    /// </summary>
    public void SetDeceased(bool deceased, DateTimeOffset? at)
    {
        var died = deceased && !IsDeceased;
        (IsDeceased, DeceasedAt) = (deceased, deceased ? at : null);
        if (died)
        {
            Raise(new PatientDeceased(Id, at));
        }
    }

    /// <summary>Keeps the Aadhaar number the patient gave, with the desk's tick that they agreed.</summary>
    public void KeepAadhaar(KeptAadhaar number, AadhaarConsent consent)
    {
        ArgumentNullException.ThrowIfNull(number);
        ArgumentNullException.ThrowIfNull(consent);
        (AadhaarCipher, AadhaarLast4, AadhaarIndex) = (number.Cipher, number.Last4, number.Index);
        (AadhaarConsentAt, AadhaarConsentBy) = (consent.At, consent.By);
    }

    /// <summary>Takes the Aadhaar number off the record, with the consent it was kept on.</summary>
    public void RemoveAadhaar()
    {
        AadhaarCipher = AadhaarLast4 = AadhaarIndex = null;
        (AadhaarConsentAt, AadhaarConsentBy) = (null, null);
    }

    public static string ComposeFullName(string firstName, string? middleName, string? lastName) =>
        string.Join(' ', new[] { firstName, middleName, lastName }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed record PatientRegistered(Guid PatientId, string Uhid, Guid FacilityId) : DomainEvent;

public sealed record PatientsMerged(Guid SourcePatientId, Guid TargetPatientId) : DomainEvent;

/// <summary>A patient was marked deceased (a death certificate, an expired discharge, or the record's own mark); <paramref name="DiedAt"/> when known.</summary>
public sealed record PatientDeceased(Guid PatientId, DateTimeOffset? DiedAt) : DomainEvent;

/// <summary>
/// An audited, time-boxed emergency opening of a restricted (VIP or confidential) record by one user (EHR-07,
/// break-the-glass). Kept in the database rather than in one server's memory, so it holds on every API node behind the
/// reverse proxy and after a restart (SCAL-01). The reason, and the alert to those who review the audit trail, are in the
/// audit trail.
/// </summary>
[NotAudited]
public sealed class BreakGlassAccess : Entity
{
    public Guid PatientId { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset GrantedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
}
