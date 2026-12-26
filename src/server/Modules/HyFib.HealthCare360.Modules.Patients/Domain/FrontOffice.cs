using System.Linq.Expressions;

namespace HyFib.HealthCare360.Modules.Patients.Domain;

public enum EnquiryType
{
    General = 0,
    Appointment,
    DoctorAvailability,
    Billing,
    Insurance,
    HealthPackage,
    Admission,
    Complaint,
    Other,
}

public enum EnquiryChannel
{
    WalkIn = 0,
    Phone,
    WhatsApp,
    Email,
    Website,
}

public enum EnquiryStatus
{
    Open = 0,
    InProgress,
    Resolved,
    Converted,
}

/// <summary>Walk-in or phone enquiry at the front desk (can be converted to a patient or CRM lead).</summary>
public sealed class Enquiry : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public EnquiryType Type { get; set; }
    public EnquiryChannel Channel { get; set; }
    public string Details { get; set; } = string.Empty;
    public EnquiryStatus Status { get; set; }
    public string? Response { get; set; }
    public Guid? AssignedToUserId { get; set; }
    public Guid? PatientId { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

public enum VisitorPassStatus
{
    Active = 0,
    CheckedOut,
    Expired,
    Revoked,
}

/// <summary>Why someone who is not a patient is let into the hospital.</summary>
public enum VisitorKind
{
    /// <summary>To see or stay with a patient, or a general visitor.</summary>
    Patient = 0,

    /// <summary>To meet the management: an owner, a director, an administrator or a department head.</summary>
    Management,

    /// <summary>For repair or maintenance work in the hospital: the building, its services or its equipment.</summary>
    Repair,
}

/// <summary>
/// Everyone let into the hospital who is not a patient: attendants and visitors of in-patients (ward access control),
/// people who come to meet the management, and people who come for repair work, with what they did.
/// </summary>
public sealed class VisitorPass : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public string PassNumber { get; set; } = string.Empty;
    public Guid? PatientId { get; set; }
    public string VisitorName { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Relation { get; set; }
    public string? IdProofType { get; set; }

    /// <summary>The last four characters of the ID shown, all that is kept of it, but for an attendant's Aadhaar number.</summary>
    public string? IdProofLast4 { get; set; }

    /// <summary>The Aadhaar number an attendant gave as their ID, encrypted (<see cref="KeptAadhaar"/>); null for any other ID or visitor.</summary>
    [SensitiveData]
    public string? AadhaarCipher { get; set; }

    /// <summary>Blind index of the attendant's Aadhaar number, to find their passes by it.</summary>
    [SensitiveData]
    public string? AadhaarIndex { get; set; }

    /// <summary>When the desk ticked that the attendant agreed to give it; whoever issued the pass ticked it.</summary>
    public DateTimeOffset? AadhaarConsentAt { get; set; }

    public string? Purpose { get; set; }
    public string? Location { get; set; }
    public bool IsAttendant { get; set; }
    public DateTimeOffset ValidFrom { get; set; }
    public DateTimeOffset ValidUntil { get; set; }
    public VisitorPassStatus Status { get; set; }
    public DateTimeOffset? CheckedOutAt { get; set; }
    public Guid? PhotoFileId { get; set; }

    public VisitorKind Kind { get; set; }

    /// <summary>The company or organisation a management or repair visitor comes from.</summary>
    public string? Organisation { get; set; }

    /// <summary>Whom a management visitor came to meet, or who a repair person met or was called by.</summary>
    public string? PersonToMeet { get; set; }

    /// <summary>Repair only: what was done, recorded when the person leaves. What needed repair is <see cref="Purpose"/>.</summary>
    public string? WorkDone { get; private set; }

    /// <summary>Repair only: whether the work is finished. False when someone has to come again; null until they leave.</summary>
    public bool? WorkFinished { get; private set; }

    /// <summary>
    /// The passes of the people inside at this moment: not closed, and within their time. A repair person past theirs is
    /// still inside, since they are checked out with what they did (<see cref="FinishRepair"/>).
    /// </summary>
    public static Expression<Func<VisitorPass, bool>> InsideAt(DateTimeOffset at) =>
        v => v.Status == VisitorPassStatus.Active && (v.ValidUntil > at || v.Kind == VisitorKind.Repair);

    /// <summary>
    /// The visitor leaves, or the pass is revoked. A repair person is checked out with what they did
    /// (<see cref="FinishRepair"/>), so that no repair leaves the hospital without its record.
    /// </summary>
    public Result Close(VisitorPassStatus status, DateTimeOffset at)
    {
        if (Status != VisitorPassStatus.Active)
        {
            return Error.Rule("visitor.closed", "This pass is already closed.");
        }

        if (Kind == VisitorKind.Repair && status == VisitorPassStatus.CheckedOut)
        {
            return Error.Rule("visitor.work_needed", "Record what was done before checking this person out.");
        }

        Status = status;
        CheckedOutAt = at;
        return Result.Success();
    }

    /// <summary>The repair person leaves: what they did, and whether the work is finished.</summary>
    public Result FinishRepair(string workDone, bool finished, DateTimeOffset at)
    {
        if (Kind != VisitorKind.Repair)
        {
            return Error.Rule("visitor.not_repair", "This pass is not for repair work.");
        }

        if (Status != VisitorPassStatus.Active)
        {
            return Error.Rule("visitor.closed", "This pass is already closed.");
        }

        WorkDone = workDone.Trim();
        WorkFinished = finished;
        Status = VisitorPassStatus.CheckedOut;
        CheckedOutAt = at;
        return Result.Success();
    }
}

public enum ConsentType
{
    GeneralTreatment = 0,
    DataSharing,
    Telehealth,
    Research,
    SmsWhatsAppUpdates,
    MarketingCommunication,
    Photography,
    HighRiskProcedure,
    Anaesthesia,
    BloodTransfusion,

    /// <summary>The patient was given the hospital's privacy notice (DPDP Act s.5, Rules 2025 rule 3), at the version in force.</summary>
    PrivacyNotice,
}

/// <summary>Recorded consent (EHR-06): version, who captured it, witness, proxy signer and revocation.</summary>
public sealed class PatientConsent : AuditableEntity
{
    public Guid PatientId { get; set; }
    public ConsentType Type { get; set; }
    public string ConsentVersion { get; set; } = "1.0";
    public bool Granted { get; set; }
    public DateTimeOffset CapturedAt { get; set; }
    public Guid? CapturedByUserId { get; set; }
    public string? WitnessName { get; set; }

    /// <summary>Set when a guardian/relative consented on the patient's behalf.</summary>
    public string? SignedByRelation { get; set; }

    public string? SignedByName { get; set; }
    public Guid? DocumentFileId { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? RevokedReason { get; set; }

    /// <summary>Who recorded the withdrawal: a staff member, the patient on the portal, or null for an automatic one (a WhatsApp STOP).</summary>
    public Guid? RevokedByUserId { get; set; }

    public string? Notes { get; set; }

    /// <summary>
    /// Record sharing (<see cref="ConsentType.DataSharing"/>) only: the accounts that may read the record through the FHIR
    /// API, each another care provider's integration account. Empty: every account the hospital gave FHIR access.
    /// </summary>
    public List<Guid> ShareWith { get; set; } = [];

    /// <summary>Record sharing only: what the record may be read for (<see cref="SharingPurpose"/>). Empty: any purpose.</summary>
    public List<SharingPurpose> SharePurposes { get; set; } = [];

    /// <summary>
    /// Record sharing only: the kinds of records shared (<see cref="SharedRecordKind"/>). Empty: all of them but those a
    /// consent must name (<see cref="SharedRecordKinds.NamedOnly"/>).
    /// </summary>
    public List<SharedRecordKind> ShareKinds { get; set; } = [];

    /// <summary>Record sharing only: the first day (hospital time) of the records shared; earlier ones are not.</summary>
    public DateOnly? ShareRecordsFrom { get; set; }

    /// <summary>Record sharing only: the last day (hospital time) of the records shared; later ones are not.</summary>
    public DateOnly? ShareRecordsTo { get; set; }

    /// <summary>Record sharing only: the last day (hospital time) the consent lets anyone read; it ends by itself after it.</summary>
    public DateOnly? ShareUntil { get; set; }

    /// <summary>A record-sharing consent limited in any way (who, what for, which records, which dates, until when).</summary>
    public bool IsScopedSharing => ShareWith.Count > 0 || SharePurposes.Count > 0 || ShareKinds.Count > 0
        || ShareRecordsFrom is not null || ShareRecordsTo is not null || ShareUntil is not null;

    public bool IsActive => Granted && RevokedAt is null;

    /// <summary>
    /// Standing permissions (sharing records, messages, video consultations, research, photographs) and the privacy notice
    /// given hold until the patient withdraws them, so a withdrawal or a later refusal ends every earlier grant of the type. The other types
    /// are consents for one stay or procedure (general treatment, a high-risk procedure, anaesthesia, a transfusion): a
    /// patient may have several, and each is withdrawn on its own.
    /// </summary>
    public static bool IsStandingPermission(ConsentType type) => type is ConsentType.DataSharing or ConsentType.SmsWhatsAppUpdates
        or ConsentType.MarketingCommunication or ConsentType.Telehealth or ConsentType.Research or ConsentType.Photography
        or ConsentType.PrivacyNotice;

    /// <summary>
    /// Withdraws a consent that was given. The record stays as history, marked with when, by whom and why. A refusal
    /// has nothing to withdraw (a new consent is recorded if the patient now agrees), and a withdrawal is final.
    /// </summary>
    public Result Revoke(string reason, Guid? userId, DateTimeOffset at)
    {
        if (RevokedAt is not null)
        {
            return Error.Rule("consent.revoked", "This consent has already been withdrawn.");
        }

        if (!Granted)
        {
            return Error.Rule("consent.not_granted", "This records a refusal, so there is nothing to withdraw. Record a new consent if the patient now agrees.");
        }

        RevokedAt = at;
        RevokedReason = reason.Trim();
        RevokedByUserId = userId;
        return Result.Success();
    }
}

public enum PatientDocumentType
{
    IdProof = 0,
    InsuranceCard,
    ExternalReport,
    ReferralLetter,
    Consent,
    Prescription,
    DischargeSummary,
    Imaging,
    Photo,
    Other,
}

/// <summary>Document attached to the patient record (the encrypted file itself is in the platform file store).</summary>
public sealed class PatientDocument : AuditableEntity
{
    public Guid PatientId { get; set; }
    public Guid FileId { get; set; }
    public PatientDocumentType Type { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateOnly? DocumentDate { get; set; }
    public string? Source { get; set; }
    public string? Notes { get; set; }
}
