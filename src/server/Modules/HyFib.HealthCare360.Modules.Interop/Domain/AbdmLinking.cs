using HyFib.HealthCare360.Modules.Interop.Abdm;

namespace HyFib.HealthCare360.Modules.Interop.Domain;

/// <summary>Where a request to link records to a patient's ABHA has got to.</summary>
public enum AbdmLinkStatus
{
    /// <summary>The gateway was asked for a link token for the patient's ABHA address; the records go when it arrives.</summary>
    AwaitingToken,

    /// <summary>The care contexts were sent with the link token; the gateway has not said yet whether it linked them.</summary>
    Sent,

    /// <summary>The gateway linked the care contexts to the patient's ABHA.</summary>
    Linked,

    /// <summary>The gateway refused, or the request could not be sent; <see cref="AbdmLinkRequest.Error"/> says why.</summary>
    Failed,
}

/// <summary>
/// A request to link records to a patient's ABHA address (HIP-initiated linking, ABDM M2): each record a care context
/// the patient then sees in their PHR app. The gateway answers each step asynchronously, by calling HC360 back with the
/// request id it was sent under; this row is how those answers find the request again.
/// </summary>
internal sealed class AbdmLinkRequest : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }

    public Guid PatientId { get; set; }

    /// <summary>The patient's ABHA address when the request was made, for example <c>name@sbx</c>.</summary>
    public string AbhaAddress { get; set; } = string.Empty;

    public AbdmLinkStatus Status { get; set; }

    /// <summary>The care contexts sent, as the gateway expects them (JSON).</summary>
    public string CareContextsJson { get; set; } = "[]";

    /// <summary>The REQUEST-ID of the link-token request, which the gateway's <c>on-generate-token</c> answers.</summary>
    public Guid? TokenRequestId { get; set; }

    /// <summary>The REQUEST-ID the care contexts were sent under, which the gateway's <c>on_carecontext</c> answers.</summary>
    public Guid? LinkRequestId { get; set; }

    public DateTimeOffset? SentAt { get; set; }

    public DateTimeOffset? AnsweredAt { get; set; }

    /// <summary>The gateway's error code (for example <c>ABDM-1010</c>), or HC360's when the request could not be sent.</summary>
    public string? ErrorCode { get; set; }

    public string? Error { get; set; }

    public void Fail(string code, string message, DateTimeOffset at)
    {
        Status = AbdmLinkStatus.Failed;
        ErrorCode = code.Length > 64 ? code[..64] : code;
        Error = message.Length > 500 ? message[..500] : message;
        AnsweredAt = at;
    }
}

/// <summary>
/// The link token the gateway issued the hospital for one ABHA address: it lets HC360 add care contexts to that ABHA
/// without asking the patient again. Kept encrypted (it is a credential) and replaced when the gateway issues a new one.
/// </summary>
internal sealed class AbdmLinkToken : AuditableEntity
{
    public string HipId { get; set; } = string.Empty;

    /// <summary>Lower-case, as the gateway compares ABHA addresses.</summary>
    public string AbhaAddress { get; set; } = string.Empty;

    /// <summary>The token, protected with the hospital's field key.</summary>
    public string TokenCipher { get; set; } = string.Empty;

    public DateTimeOffset IssuedAt { get; set; }

    public static string Normalize(string abhaAddress) => abhaAddress.Trim().ToLowerInvariant();
}

/// <summary>How a care context came to be linked to a patient's ABHA.</summary>
public enum AbdmLinkRoute
{
    /// <summary>The hospital linked it (<see cref="AbdmLinkRequest"/>).</summary>
    HipInitiated,

    /// <summary>The patient found it from their PHR app and confirmed with the code sent to them (<see cref="AbdmDiscovery"/>).</summary>
    UserInitiated,
}

/// <summary>
/// A record linked to a patient's ABHA address as a care context, whichever way it was linked: the hospital's list of
/// what the patient's PHR app can ask for. Discovery offers only records not already in it, and the consent manager's
/// requests for health information name care contexts by its <see cref="ReferenceNumber"/>.
/// </summary>
internal sealed class AbdmLinkedCareContext : AuditableEntity
{
    public string HipId { get; set; } = string.Empty;

    public Guid PatientId { get; set; }

    /// <summary>Lower-case (<see cref="AbdmLinkToken.Normalize"/>).</summary>
    public string AbhaAddress { get; set; } = string.Empty;

    public AbdmRecordType RecordType { get; set; }

    public Guid RecordId { get; set; }

    /// <summary><c>{kind}/{record id}</c> (<see cref="Services.AbdmLinkingService.ReferenceNumber"/>).</summary>
    public string ReferenceNumber { get; set; } = string.Empty;

    public string Display { get; set; } = string.Empty;

    public AbdmLinkRoute Route { get; set; }

    public DateTimeOffset LinkedAt { get; set; }
}

/// <summary>Where a patient's search for their records from their PHR app has got to.</summary>
public enum AbdmDiscoveryStatus
{
    /// <summary>The patient was found and their records offered; the patient has not chosen yet.</summary>
    Offered,

    /// <summary>The patient chose records and a code was sent to their mobile number.</summary>
    CodeSent,

    /// <summary>The patient gave the right code and the records were linked.</summary>
    Linked,

    /// <summary>The code expired or was entered wrongly too often; the patient starts again from their app.</summary>
    Failed,
}

/// <summary>
/// User-initiated linking (ABDM M2): a patient's search for their records at the hospital from their PHR app, and the
/// steps after it. The gateway's discover call creates it under its transaction id; its link-init call names the
/// records the patient chose, and HC360 sends a code to the patient's mobile number; its link-confirm call brings the
/// code back under <see cref="LinkReference"/>.
/// </summary>
internal sealed class AbdmDiscovery : AuditableEntity
{
    /// <summary>Codes are good for ten minutes, as NHA's wrapper gives them.</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);

    /// <summary>Wrong codes allowed before the request fails.</summary>
    public const int MaxAttempts = 3;

    /// <summary>The records chosen at link-init must come within this time of the discovery.</summary>
    public static readonly TimeSpan OfferLifetime = TimeSpan.FromMinutes(30);

    /// <summary>The gateway's transaction id, which ties discovery and linking together.</summary>
    public string TransactionId { get; set; } = string.Empty;

    public string HipId { get; set; } = string.Empty;

    public Guid PatientId { get; set; }

    /// <summary>The ABHA address the search came from, lower-case.</summary>
    public string AbhaAddress { get; set; } = string.Empty;

    /// <summary>How the patient was matched: <c>ABHA_ADDRESS</c>, <c>MOBILE</c>, and <c>MR</c> when the UHID was given.</summary>
    public string MatchedBy { get; set; } = string.Empty;

    /// <summary>The records offered (<see cref="AbdmLinkedRecord"/> list, JSON).</summary>
    public string OfferedJson { get; set; } = "[]";

    /// <summary>The records the patient chose, a subset of <see cref="OfferedJson"/>.</summary>
    public string? SelectedJson { get; set; }

    public AbdmDiscoveryStatus Status { get; set; }

    public DateTimeOffset OfferedAt { get; set; }

    /// <summary>The link reference sent with the code; the gateway's confirm call names it.</summary>
    public Guid? LinkReference { get; set; }

    /// <summary>The code's hash (<see cref="SecretTokens.Hash"/> of the row id and the code), never the code.</summary>
    public string? CodeHash { get; set; }

    public DateTimeOffset? CodeSentAt { get; set; }

    public DateTimeOffset? CodeExpiresAt { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset? LinkedAt { get; set; }

    public string? Error { get; set; }
}

/// <summary>One record as a care context, in the shape the gateway takes it (<see cref="AbdmGatewayMessages.CareContext"/>).</summary>
internal sealed record AbdmLinkedRecord(AbdmRecordType Type, Guid RecordId, string ReferenceNumber, string Display);

/// <summary>
/// A consent the patient gave through ABDM for another provider (the HIU) to see some of their records here: which care
/// contexts, for what purpose, the dates the records may come from, and until when the HIU may keep them. The consent
/// manager notifies it, and later its revocation or expiry; health-information requests are checked against it.
/// </summary>
internal sealed class AbdmConsent : AuditableEntity
{
    /// <summary>The consent artefact's id at the consent manager.</summary>
    public string ConsentId { get; set; } = string.Empty;

    public string HipId { get; set; } = string.Empty;

    public Guid PatientId { get; set; }

    /// <summary>Lower-case.</summary>
    public string AbhaAddress { get; set; } = string.Empty;

    /// <summary><c>GRANTED</c>, or <c>REVOKED</c>, <c>EXPIRED</c>, <c>DENIED</c> once the consent manager says so.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>The provider the records go to.</summary>
    public string? HiuId { get; set; }

    /// <summary>The purpose code (for example <c>CAREMGT</c>, care management) and its text.</summary>
    public string? Purpose { get; set; }

    /// <summary>The health-information types consented to, comma-separated.</summary>
    public string? HiTypes { get; set; }

    /// <summary>The records' dates the consent covers.</summary>
    public DateTimeOffset? DateFrom { get; set; }

    public DateTimeOffset? DateTo { get; set; }

    /// <summary>When the HIU must erase the records; no transfer after it.</summary>
    public DateTimeOffset? DataEraseAt { get; set; }

    /// <summary>The care contexts consented to: their references (JSON array of strings).</summary>
    public string CareContextsJson { get; set; } = "[]";

    public DateTimeOffset NotifiedAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }
}

/// <summary>Where a transfer of records to a provider under a consent has got to.</summary>
public enum AbdmTransferStatus
{
    /// <summary>The request was accepted; the documents are being made, encrypted and sent.</summary>
    Acknowledged,

    /// <summary>Every page reached the HIU.</summary>
    Transferred,

    /// <summary>The documents could not all be made or sent; <see cref="AbdmTransfer.Error"/> says why.</summary>
    Failed,

    /// <summary>
    /// Taken for sending: the records may be on their way to the HIU. One found so again was interrupted (the server stopped,
    /// or its run was cut short) and is never sent a second time; it ends as failed.
    /// </summary>
    Sending,
}

/// <summary>
/// One health-information request under a consent, and its transfer: the consented records made as ABDM documents,
/// encrypted for the HIU (Fidelius) and posted to its data-push URL, then reported to the gateway.
/// </summary>
internal sealed class AbdmTransfer : AuditableEntity
{
    /// <summary>The gateway's transaction id for this transfer.</summary>
    public string TransactionId { get; set; } = string.Empty;

    public string ConsentId { get; set; } = string.Empty;

    public string HipId { get; set; } = string.Empty;

    public Guid PatientId { get; set; }

    public string DataPushUrl { get; set; } = string.Empty;

    /// <summary>The HIU's key material as it sent it (<see cref="AbdmGatewayMessages.KeyMaterial"/>, JSON): a public key and nonce.</summary>
    public string KeyMaterialJson { get; set; } = "{}";

    /// <summary>The records' dates asked for, within the consent's.</summary>
    public DateTimeOffset? DateFrom { get; set; }

    public DateTimeOffset? DateTo { get; set; }

    public AbdmTransferStatus Status { get; set; }

    public DateTimeOffset RequestedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>What happened to each care context (<see cref="AbdmGatewayMessages.CareContextStatus"/> list, JSON).</summary>
    public string? ResultsJson { get; set; }

    public string? Error { get; set; }
}

/// <summary>Where a patient who shared their ABHA profile at a counter has got to.</summary>
public enum AbdmShareStatus
{
    /// <summary>In the counter's queue with their token number.</summary>
    Waiting,

    /// <summary>Staff registered them, or found their record, from the share.</summary>
    Registered,

    /// <summary>Staff took them off the queue without registering them (they left, or shared by mistake).</summary>
    Dismissed,
}

/// <summary>
/// A patient's ABHA profile shared at the hospital by scanning its QR code with their PHR app (scan and share, ABDM M1):
/// the token number they were given for the counter, what their ABHA says about them, and the patient on record it
/// matches. Staff register the patient from it, or open their record, at the counter. Kept a week, then deleted.
/// </summary>
internal sealed class AbdmProfileShare : AuditableEntity
{
    /// <summary>A token holds for an hour: the same patient scanning again at the same counter gets the same one.</summary>
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(1);

    /// <summary>How long shares are kept, for the desk to look back at a busy morning.</summary>
    public const int KeptDays = 7;

    public string HipId { get; set; } = string.Empty;

    /// <summary>The counter's code in the QR the patient scanned.</summary>
    public string Context { get; set; } = string.Empty;

    /// <summary>The day the token is for, in India; numbers start again at 1 each day.</summary>
    public DateOnly TokenDate { get; set; }

    public int TokenNumber { get; set; }

    /// <summary>The ABHA address, lower-case.</summary>
    public string AbhaAddress { get; set; } = string.Empty;

    /// <summary>The 14-digit ABHA number, encrypted like other identifiers.</summary>
    public string? AbhaNumberCipher { get; set; }

    public string? AbhaNumberMasked { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>ABDM's code: <c>M</c>, <c>F</c>, <c>O</c> or <c>U</c>.</summary>
    public string? Gender { get; set; }

    public int? YearOfBirth { get; set; }

    public int? MonthOfBirth { get; set; }

    public int? DayOfBirth { get; set; }

    /// <summary>The mobile number on the ABHA, E.164.</summary>
    public string? Phone { get; set; }

    public string? AddressLine { get; set; }

    public string? District { get; set; }

    public string? State { get; set; }

    public string? Pincode { get; set; }

    public DateTimeOffset SharedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public AbdmShareStatus Status { get; set; }

    /// <summary>
    /// While waiting, the patient on record the share matches, if exactly one does (<see cref="MatchedBy"/>); once
    /// registered, the patient staff registered or chose.
    /// </summary>
    public Guid? PatientId { get; set; }

    /// <summary><c>ABHA_ADDRESS</c>, <c>ABHA_NUMBER</c> or <c>MOBILE</c>; null when nothing matched.</summary>
    public string? MatchedBy { get; set; }

    public DateTimeOffset? HandledAt { get; set; }
}

/// <summary>Where a check of a patient's ABHA with ABDM has got to.</summary>
public enum AbhaVerificationStatus
{
    /// <summary>ABDM sent the patient a code; the desk enters it.</summary>
    CodeSent,

    /// <summary>The code was right, and the ABHA is the patient on record.</summary>
    Verified,

    /// <summary>The code was right, but the ABHA differs from the record (<see cref="AbdmAbhaVerification.DifferencesJson"/>).</summary>
    Mismatch,

    /// <summary>Three wrong codes, or ABDM's answer named no single ABHA.</summary>
    Failed,

    /// <summary>The code was not entered within ten minutes.</summary>
    Expired,
}

/// <summary>
/// A check of a patient's ABHA with ABDM at the desk (ABDM M1): ABDM sends a code to the mobile number linked to the
/// ABHA number on the patient's record (or linked to the mobile number on it), the patient reads it out, and ABDM
/// answers with the ABHA it opens, which is compared with the record. Only the ABHA number masked, the ABHA address and
/// what differed are kept; the code and the token ABDM issues are not.
/// </summary>
internal sealed class AbdmAbhaVerification : AuditableEntity
{
    /// <summary>The code ABDM sends is good for ten minutes.</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);

    public const int MaxAttempts = 3;

    /// <summary>At most this many codes to one patient in a quarter of an hour.</summary>
    public const int MaxPerWindow = 3;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    public Guid PatientId { get; set; }

    public AbhaLoginHint Method { get; set; }

    /// <summary>ABDM's transaction id, which the code is checked under.</summary>
    public string TxnId { get; set; } = string.Empty;

    /// <summary>ABDM's words on where the code went ("OTP sent to mobile number ending with ******3210").</summary>
    public string? SentMessage { get; set; }

    public AbhaVerificationStatus Status { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset CodeExpiresAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public string? AbhaNumberMasked { get; set; }

    public string? AbhaAddress { get; set; }

    public string? Name { get; set; }

    public string? Gender { get; set; }

    public int? YearOfBirth { get; set; }

    public bool? KycVerified { get; set; }

    /// <summary>What the ABHA says differently from the record, in words (JSON list).</summary>
    public string DifferencesJson { get; set; } = "[]";

    public string? Error { get; set; }
}

/// <summary>Where the hospital's request for a patient's consent (as an HIU, ABDM M3) has got to.</summary>
public enum AbdmConsentRequestStatus
{
    /// <summary>Sent to the consent manager; it has not said yet that it has the request.</summary>
    Sent,

    /// <summary>The consent manager has the request; the patient decides in their ABHA app.</summary>
    Requested,

    Granted,
    Denied,
    Revoked,
    Expired,

    /// <summary>The consent manager refused the request, or could not be reached.</summary>
    Failed,
}

/// <summary>
/// The hospital asking a patient, through ABDM, to let it see their records at other providers (the hospital as HIU,
/// ABDM M3): which kinds of records, from which dates, why, until when the hospital may keep them, and the doctor who
/// asks. The patient decides in their ABHA app; a granted request brings one consent artefact per provider
/// (<see cref="AbdmConsentArtefact"/>).
/// </summary>
internal sealed class AbdmConsentRequest : AuditableEntity
{
    public Guid PatientId { get; set; }

    public string AbhaAddress { get; set; } = string.Empty;

    /// <summary>The request id sent with the request, which the consent manager's on-init names.</summary>
    public Guid GatewayRequestId { get; set; }

    /// <summary>The consent manager's id for the request (from on-init), which its notifications name.</summary>
    public string? ConsentRequestId { get; set; }

    public AbdmConsentRequestStatus Status { get; set; }

    /// <summary>The purpose of use code (<c>CAREMGT</c>, <c>BTG</c>, <c>PATRQT</c>).</summary>
    public string Purpose { get; set; } = string.Empty;

    /// <summary>The health-information types asked for, comma-separated.</summary>
    public string HiTypes { get; set; } = string.Empty;

    public DateTimeOffset DateFrom { get; set; }

    public DateTimeOffset DateTo { get; set; }

    /// <summary>When the hospital must erase what it receives.</summary>
    public DateTimeOffset DataEraseAt { get; set; }

    public Guid RequesterPractitionerId { get; set; }

    public string RequesterName { get; set; } = string.Empty;

    public DateTimeOffset? DecidedAt { get; set; }

    public string? Error { get; set; }
}

/// <summary>
/// A consent artefact the patient granted (ABDM M3): one provider (HIP) and the records (care contexts) there the
/// hospital may ask for, with the purpose, kinds, dates and erase date the patient agreed to. Fetched from the consent
/// manager after the patient grants the request; revoked or expired with the request.
/// </summary>
internal sealed class AbdmConsentArtefact : AuditableEntity
{
    public Guid ConsentRequestEntityId { get; set; }

    public Guid PatientId { get; set; }

    /// <summary>The consent manager's id for the artefact (<c>consentId</c>).</summary>
    public string ArtefactId { get; set; } = string.Empty;

    /// <summary><c>REQUESTED</c> until fetched, then the consent manager's status (<c>GRANTED</c>, <c>REVOKED</c>, <c>EXPIRED</c>).</summary>
    public string Status { get; set; } = "REQUESTED";

    public string? HipId { get; set; }

    public string? HipName { get; set; }

    /// <summary>The care contexts the artefact covers (<see cref="AbdmGatewayMessages.ConsentCareContext"/> list, JSON).</summary>
    public string CareContextsJson { get; set; } = "[]";

    public string? HiTypes { get; set; }

    public DateTimeOffset? DateFrom { get; set; }

    public DateTimeOffset? DateTo { get; set; }

    public DateTimeOffset? DataEraseAt { get; set; }

    /// <summary>The fetch's request id, which the on-fetch names.</summary>
    public Guid? FetchRequestId { get; set; }

    public DateTimeOffset? FetchedAt { get; set; }
}

/// <summary>Where a request for the records under an artefact stands (ABDM M3 data flow, the hospital as HIU).</summary>
public enum AbdmHealthInformationStatus
{
    /// <summary>Sent to the consent manager; it has not answered yet.</summary>
    Sent,

    /// <summary>The consent manager has passed it to the provider (on-request with a transaction id); pages are awaited.</summary>
    Requested,

    /// <summary>Every page the provider announced has arrived.</summary>
    Received,

    /// <summary>
    /// The gateway or consent manager refused it, it was never answered, or not every page arrived within a day
    /// (<c>AbdmHealthInformationService.TransferDeadline</c>): what did arrive is kept.
    /// </summary>
    Failed,
}

/// <summary>
/// The hospital asking, as HIU, for the records under one consent artefact: the request id the consent manager answers,
/// the transaction id the provider's pushes name, and this request's own Fidelius key pair. The private key is kept
/// encrypted (<see cref="PrivateKeyCipher"/>) only until the transfer ends; a key pair is never reused.
/// </summary>
internal sealed class AbdmHealthInformationRequest : AuditableEntity
{
    public Guid ArtefactEntityId { get; set; }

    public Guid PatientId { get; set; }

    /// <summary>The request id sent, which the on-request names.</summary>
    public Guid GatewayRequestId { get; set; }

    /// <summary>The consent manager's transaction id (from on-request), which each pushed page names.</summary>
    public string? TransactionId { get; set; }

    public AbdmHealthInformationStatus Status { get; set; }

    /// <summary>The private key for this transfer, field-encrypted; cleared when the transfer ends.</summary>
    public string? PrivateKeyCipher { get; set; }

    /// <summary>The hospital's nonce for this transfer (base64, 32 bytes).</summary>
    public string Nonce { get; set; } = string.Empty;

    /// <summary>When the public key sent stops being valid: the artefact's erase date.</summary>
    public DateTimeOffset KeyExpiresAt { get; set; }

    /// <summary>The number of pages the provider announced, from its first page.</summary>
    public int? PageCount { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public string? Error { get; set; }
}

/// <summary>
/// One document received from another provider under a consent artefact, decrypted: the FHIR bundle as it came, its
/// title and date for the list, and whether its checksum matched. Kept only until the artefact's erase date, or until
/// the patient revokes the consent, then deleted outright (<see cref="AbdmHealthInformationRequest"/>).
/// </summary>
internal sealed class AbdmReceivedRecord : AuditableEntity
{
    public Guid RequestEntityId { get; set; }

    public Guid PatientId { get; set; }

    public string CareContextReference { get; set; } = string.Empty;

    public int PageNumber { get; set; }

    /// <summary>The entry's place in its page, so a page sent twice is not kept twice.</summary>
    public int EntryIndex { get; set; }

    /// <summary>The decrypted FHIR bundle (JSON), or null when the entry could not be read (<see cref="Error"/>).</summary>
    public string? Content { get; set; }

    /// <summary>The bundle's Composition title, or its type.</summary>
    public string? Title { get; set; }

    public DateTimeOffset? RecordDate { get; set; }

    /// <summary>
    /// The checksum the provider sent is the MD5 of the document, as ABDM's data push names it. Some providers send a
    /// placeholder; a mismatch is shown, not refused, since AES-GCM's tag already proves the content intact.
    /// </summary>
    public bool ChecksumMatches { get; set; }

    public string? Error { get; set; }
}
