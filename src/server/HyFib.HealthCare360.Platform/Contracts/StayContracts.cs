namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>How the patient came to be admitted, as the claim form's Part B asks it.</summary>
public enum StayAdmissionKind
{
    Elective = 0,
    Emergency,
    DayCare,
    Maternity,

    /// <summary>Transferred in from another hospital.</summary>
    TransferIn,
}

/// <summary>Where the admission came from: the hospital's own OPD, its emergency department, a referral or a walk-in.</summary>
public enum StayAdmissionSource
{
    OutPatient = 0,
    Emergency,
    Referral,
    Direct,
}

/// <summary>How a stay ended. LAMA: left against medical advice; DAMA: discharged against medical advice on request.</summary>
public enum StayEnding
{
    Normal = 0,

    /// <summary>Transferred out to another hospital.</summary>
    Referred,
    Lama,
    Dama,
    Absconded,
    Expired,
}

/// <summary>Who signed the form of a stay that ended against medical advice, or that nobody would.</summary>
public enum StayFormSigner
{
    Patient = 0,
    Relative,
    RefusedToSign,
}

/// <summary>
/// One continuous period in one bed: the ward and bed by the names staff use, the bed's class (the bed service the ward
/// charges, such as "Private room"), whether the ward is critical care, and why the patient moved there.
/// </summary>
public sealed record StayBedPeriod(
    string Ward,
    string Bed,
    string? RoomClass,
    bool IsCriticalCare,
    DateTimeOffset From,
    DateTimeOffset? To,
    string? TransferReason);

/// <summary>
/// The stay's days as its bed days are charged: <see cref="LengthOfStay"/> under the facility's bed-day policy (a day at
/// each midnight census, or every calendar day when <see cref="CalendarDays"/>), and <see cref="CriticalCareDays"/>, those
/// of them the patient spent in a critical-care bed at the day's census point. The bill counts the same days, so the
/// discharge summary and the bill agree.
/// </summary>
public sealed record StayDays(int LengthOfStay, int CriticalCareDays, bool CalendarDays);

/// <summary>A stay that ended against medical advice: who signed the form (or that nobody would), who explained the risks, and the witness.</summary>
public sealed record StayAgainstAdvice(
    StayFormSigner SignedBy,
    string? SignatoryName,
    string? SignatoryRelationship,
    string? RisksExplainedBy,
    string? Witness,
    bool FormOnFile);

/// <summary>A patient who absconded: when last seen, who searched, and whether the police and the relatives were told.</summary>
public sealed record StayAbsconding(
    DateTimeOffset? LastSeenAt,
    string? SearchedBy,
    bool PoliceInformed,
    string? PoliceStation,
    string? PoliceReference,
    bool RelativesInformed,
    string? RelativeInformed);

/// <summary>
/// An in-patient stay as the documents of a stay print it (the discharge summary, the claim documents): the IP number, how
/// and when the patient was admitted and discharged, the bed history and the days, and how a stay that ended other than
/// routinely ended.
/// </summary>
/// <param name="DischargeInitiatedAt">When the discharge began (the doctor's advice to discharge), while it has.</param>
/// <param name="Ending">How the stay ended; null while it goes on.</param>
/// <param name="DischargeNotes">What was recorded with the discharge (for a referral, where and why).</param>
public sealed record StayDetails(
    Guid AdmissionId,
    string AdmissionNumber,
    Guid PatientId,
    StayAdmissionKind AdmissionKind,
    StayAdmissionSource Source,
    DateTimeOffset AdmittedAt,
    string? ProvisionalDiagnosis,
    string? ReferredBy,
    bool IsMlc,
    string? MlcNumber,
    DateTimeOffset? DischargeInitiatedAt,
    StayEnding? Ending,
    DateTimeOffset? DischargedAt,
    string? DischargeNotes,
    IReadOnlyList<StayBedPeriod> Beds,
    StayDays Days)
{
    /// <summary>For a LAMA or DAMA stay, its form as recorded; null otherwise or when none was recorded.</summary>
    public StayAgainstAdvice? AgainstAdvice { get; init; }

    /// <summary>For an absconded patient, the ward's report; null otherwise.</summary>
    public StayAbsconding? Absconding { get; init; }

    /// <summary>For a death, the number of the certificate the stay was closed with.</summary>
    public string? DeathCertificateNumber { get; init; }

    /// <summary>For a medico-legal death, that its certificate waits for the post-mortem.</summary>
    public bool CertificatePendingPostMortem { get; init; }
}

/// <summary>
/// Implemented by the Inpatient module, which keeps the admissions and their bed history, for the documents of a stay that a
/// lower module prints (Clinical's discharge summary) and for Billing's claim documents.
/// </summary>
public interface IStayDetailsSource
{
    /// <summary>
    /// The stay of <paramref name="admissionId"/>, in any facility; null when there is none. Its days are counted to its
    /// discharge, or, while it goes on, to <paramref name="countTo"/> when given (the discharge a summary records, written before
    /// the patient leaves) and otherwise to now.
    /// </summary>
    Task<StayDetails?> FindAsync(Guid admissionId, DateTimeOffset? countTo, CancellationToken cancellationToken);

    /// <summary>
    /// The ward each of these patients is in, or was in last, by admission. A stay with no bed yet is left out.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> WardsAsync(IReadOnlyCollection<Guid> admissionIds, CancellationToken cancellationToken);
}

/// <summary>Fallback used until the Inpatient module registers its source: no stay is known.</summary>
internal sealed class NullStayDetailsSource : IStayDetailsSource
{
    public Task<StayDetails?> FindAsync(Guid admissionId, DateTimeOffset? countTo, CancellationToken cancellationToken) => Task.FromResult<StayDetails?>(null);

    public Task<IReadOnlyDictionary<Guid, string>> WardsAsync(IReadOnlyCollection<Guid> admissionIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
}

/// <summary>An implant put in during an operation, with what a recall and an insurer trace it by.</summary>
public sealed record StayImplant(
    string Name,
    string? Brand,
    string? Manufacturer,
    string? Specification,
    string? LotNumber,
    string? SerialNumber,
    decimal Quantity);

/// <summary>
/// An operation of a stay as the theatre recorded it: the procedure (by the hospital's service code), the side, the team,
/// the anaesthesia and the times; from the signed operation note, what was found and done; and the implants. The procedure,
/// the side and the anaesthesia print as the theatre recorded them, in English, as clinical text does.
/// </summary>
/// <param name="Side">"Left", "Right" or "Bilateral"; null where a side does not apply.</param>
/// <param name="Anaesthesia">The technique as the OT register names it: "GA", "Spinal", "Local" and so on.</param>
/// <param name="NoteSignedAt">When the surgeon signed the operation note; the note's fields are null until then.</param>
public sealed record StayOperation(
    Guid BookingId,
    string BookingNumber,
    string Procedure,
    string? ServiceCode,
    string? Side,
    string? SiteLevel,
    string? Surgeon,
    IReadOnlyList<string> Assistants,
    string? Anaesthetist,
    string Anaesthesia,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? NoteSignedAt,
    string? Findings,
    int? BloodLossMl,
    string? Drains,
    IReadOnlyList<string> Specimens,
    string? Complications,
    IReadOnlyList<StayImplant> Implants);

/// <summary>
/// Implemented by the SpecialtyCare module, which keeps the theatre's records, for the documents of a stay: the operations
/// done in it, in the order they were done.
/// </summary>
public interface IStayOperationsSource
{
    /// <summary>The completed operations of <paramref name="admissionId"/>, oldest first; empty when there are none.</summary>
    Task<IReadOnlyList<StayOperation>> CompletedAsync(Guid admissionId, CancellationToken cancellationToken);
}

/// <summary>Fallback used until the SpecialtyCare module registers its source: no operation is known.</summary>
internal sealed class NullStayOperationsSource : IStayOperationsSource
{
    public Task<IReadOnlyList<StayOperation>> CompletedAsync(Guid admissionId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StayOperation>>([]);
}

/// <summary>
/// Who pays for a stay other than the patient, as the documents of the stay name it: the insurer, corporate or scheme, the
/// TPA, the policy (its number masked) and the member, and the pre-authorisation with its approval reference.
/// </summary>
public sealed record StayCover(
    string Payer,
    string? Tpa,
    string? PolicyNumberMasked,
    string? MemberId,
    string? PreAuthorizationNumber,
    string? ApprovalReference);

/// <summary>Implemented by the Billing module, which keeps the payers, policies and pre-authorisations.</summary>
public interface IStayCoverSource
{
    /// <summary>The payer of <paramref name="admissionId"/>; null for a stay the patient pays for, or one billing does not know.</summary>
    Task<StayCover?> FindAsync(Guid admissionId, CancellationToken cancellationToken);
}

/// <summary>Fallback used until the Billing module registers its source: no stay has a payer.</summary>
internal sealed class NullStayCoverSource : IStayCoverSource
{
    public Task<StayCover?> FindAsync(Guid admissionId, CancellationToken cancellationToken) => Task.FromResult<StayCover?>(null);
}
