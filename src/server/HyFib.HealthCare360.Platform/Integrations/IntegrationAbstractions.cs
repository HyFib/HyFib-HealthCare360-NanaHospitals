namespace HyFib.HealthCare360.Platform.Integrations;

// Provider-neutral contracts for every external integration (SRS §5). Implementations live in the
// Integrations project and are chosen per facility in settings; each has a Simulator provider for
// training and testing without real credentials.

public sealed record SendResult(bool Success, string? ProviderMessageId = null, string? Error = null)
{
    /// <summary>
    /// The send failed for want of an answer: the provider could not be reached, or did not answer in time. The outbox
    /// counts these towards the provider's cool-down (<see cref="Messaging.ProviderUnreachableException"/>).
    /// </summary>
    public bool ProviderUnreachable { get; init; }

    /// <summary>
    /// The provider refused this message for good (the number is not on WhatsApp, say): trying again cannot help, so the
    /// outbox ends it as failed at once (<see cref="Messaging.ProviderRejectedException"/>).
    /// </summary>
    public bool Permanent { get; init; }

    /// <summary>
    /// The provider asked for the message to wait this long before its next try (it paces itself, or a cap was reached).
    /// Waiting is not a failed try: the outbox tries the message again then, not after its usual back-off, and its
    /// attempts stay as they were (<see cref="Messaging.ProviderRetryLaterException"/>).
    /// </summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>
    /// The wait (<see cref="RetryAfter"/>) is the provider's, not only this message's: it paces itself, or its daily cap was
    /// reached. The outbox then holds all of the provider's messages until the wait is over, and this one keeps its place in
    /// the queue, so that one message is tried per turn rather than every waiting message each time.
    /// </summary>
    public bool PausesProvider { get; init; }

    public static SendResult Ok(string? providerMessageId = null) => new(true, providerMessageId);

    public static SendResult Fail(string error) => new(false, null, error);

    /// <summary>A failure for want of an answer (<see cref="ProviderUnreachable"/>).</summary>
    public static SendResult Unreachable(string error) => new(false, null, error) { ProviderUnreachable = true };

    /// <summary>A refusal that trying again cannot change (<see cref="Permanent"/>).</summary>
    public static SendResult Rejected(string error) => new(false, null, error) { Permanent = true };

    /// <summary>
    /// Not now: try again after <paramref name="retryAfter"/> (<see cref="RetryAfter"/>); with <paramref name="pausesProvider"/>,
    /// the provider's other messages wait as long (<see cref="PausesProvider"/>).
    /// </summary>
    public static SendResult Later(string error, TimeSpan retryAfter, bool unreachable = false, bool pausesProvider = false) =>
        new(false, null, error) { RetryAfter = retryAfter, ProviderUnreachable = unreachable, PausesProvider = pausesProvider };
}

// ---------- SMS ----------
/// <param name="FacilityId">Facility whose SMS settings apply (null: the signed-in facility, then the all-facility settings).</param>
public sealed record SmsMessage(string To, string Text, string? DltTemplateId = null, string? SenderId = null, string? Reference = null, Guid? FacilityId = null);

public interface ISmsSender
{
    string Provider { get; }

    Task<SendResult> SendAsync(SmsMessage message, CancellationToken cancellationToken);
}

// ---------- WhatsApp ----------
/// <param name="BodyParameters">
/// The template's body parameters, in order. A message rendered from an HC360 template sends its whole text as the one
/// parameter, unless the hospital registered its templates with the placeholders as parameters
/// (<paramref name="Placeholders"/>).
/// </param>
/// <param name="HeaderDocument">
/// For a template approved with a document header (a report's PDF, say): the file sent at the top of the message.
/// Unlike a free-form document, it reaches the person outside the 24-hour customer-service window.
/// </param>
/// <param name="Placeholders">
/// For a message rendered from an HC360 template: each placeholder of the template's body with the value it was filled
/// with, in the order they occur (a placeholder used twice is listed twice). They are the body parameters instead of
/// <paramref name="BodyParameters"/> where the hospital registered its templates with them as parameters
/// (<c>integrations.whatsapp</c> <c>parameters</c>, positional or named). Null for any other message.
/// </param>
public sealed record WhatsAppTemplateMessage(
    string To,
    string TemplateName,
    string Language,
    IReadOnlyList<string> BodyParameters,
    string? Reference = null,
    Guid? FacilityId = null,
    WhatsAppHeaderDocument? HeaderDocument = null,
    IReadOnlyList<TemplatePlaceholder>? Placeholders = null);

/// <summary>
/// A placeholder of an HC360 notification template (<c>{{billNumber}}</c> is named <c>billNumber</c>) and the value a
/// message filled it with.
/// </summary>
public sealed record TemplatePlaceholder(string Name, string Value);

public sealed record WhatsAppHeaderDocument(string FileName, byte[] Content, string ContentType);

public sealed record WhatsAppDocumentMessage(string To, string FileName, byte[] Content, string ContentType, string? Caption = null, string? Reference = null, Guid? FacilityId = null);

/// <summary>
/// Free-form text. WhatsApp accepts it only within 24 hours of the person's last message to the hospital (the
/// customer-service window), so it suits replies; everything else must be an approved template.
/// </summary>
public sealed record WhatsAppTextMessage(string To, string Text, string? Reference = null, Guid? FacilityId = null);

public interface IWhatsAppSender
{
    string Provider { get; }

    Task<SendResult> SendTemplateAsync(WhatsAppTemplateMessage message, CancellationToken cancellationToken);

    Task<SendResult> SendDocumentAsync(WhatsAppDocumentMessage message, CancellationToken cancellationToken);

    Task<SendResult> SendTextAsync(WhatsAppTextMessage message, CancellationToken cancellationToken);
}

// ---------- E-mail ----------
public sealed record EmailAttachment(string FileName, byte[] Content, string ContentType);

public sealed record EmailMessage(string To, string Subject, string HtmlBody, IReadOnlyList<EmailAttachment>? Attachments = null, string? Reference = null, Guid? FacilityId = null);

public interface IEmailSender
{
    Task<SendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

// ---------- Payment gateway ----------
public sealed record CreatePaymentOrder(decimal Amount, string Currency, string Receipt, string Description, string? CustomerName, string? CustomerPhone, string? CustomerEmail, IReadOnlyDictionary<string, string>? Notes = null);

public sealed record PaymentOrder(string Provider, string OrderId, decimal Amount, string Currency, string? CheckoutKey, string? PaymentLinkUrl);

public enum GatewayPaymentStatus
{
    Created = 0,
    Pending,
    Captured,
    Failed,
    Refunded,

    /// <summary>A payment link passed its expiry unpaid.</summary>
    Expired,

    /// <summary>A payment link was cancelled at the gateway.</summary>
    Cancelled,
}

/// <param name="PaidAt">When the gateway took the payment (the receipt's time), if it says.</param>
public sealed record PaymentStatusResult(
    string OrderId, GatewayPaymentStatus Status, string? PaymentId, decimal? AmountPaid, string? Method, string? Error, DateTimeOffset? PaidAt = null);

public sealed record RefundResult(bool Success, string? RefundId, string? Error);

/// <summary>
/// A payment at the gateway that took it. Refunds, refund checks and disputes go to that gateway, with that gateway's
/// account, even after the facility has switched its new payments to another one.
/// </summary>
/// <param name="Provider">The gateway that took the payment (<c>razorpay</c>, <c>cashfree</c>, <c>simulator</c>); null for a
/// record from before the gateway was kept with it, which goes to the facility's gateway.</param>
/// <param name="PaymentId">The gateway's id of the payment.</param>
/// <param name="OrderId">HC360's gateway order (or payment link) the payment paid, which some gateways refund by.</param>
public sealed record GatewayPaymentRef(string? Provider, string PaymentId, string? OrderId);

public interface IPaymentGateway
{
    string Provider { get; }

    // Every call names the facility whose merchant account applies (null: the signed-in user's facility, then the
    // all-facility settings). Webhooks, patient checkouts and background re-checks have no signed-in facility, and a
    // facility may have its own account and webhook secret, so callers pass the facility of the order.
    //
    // New orders and links go to the facility's gateway. A call about something a gateway already holds (an order, a
    // payment, a refund, a dispute) names that gateway (`provider`), so a facility that switches gateways still checks,
    // refunds and follows what the old one took, with the old one's account (null: the facility's gateway).

    Task<PaymentOrder> CreateOrderAsync(CreatePaymentOrder request, Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>A shareable link (SMS/WhatsApp) for remote payment of dues.</summary>
    Task<PaymentOrder> CreatePaymentLinkAsync(CreatePaymentOrder request, Guid? facilityId, CancellationToken cancellationToken);

    Task<PaymentStatusResult> GetStatusAsync(string orderId, string? provider, Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>Verifies a checkout signature (Razorpay: <c>order_id|payment_id</c>) with the named gateway's account (constant-time).</summary>
    bool VerifySignature(string payload, string signature, string? provider, Guid? facilityId);

    /// <summary>
    /// The gateway whose account signed a webhook (constant-time), or null when none did. A named gateway (a route of its
    /// own, such as Cashfree's) is the only one tried; a delivery to the shared route, whose format the training gateway
    /// signs the same way as Razorpay, is tried with the facility's gateway, then each other gateway still set up (a late
    /// delivery from the one it used before a switch). <paramref name="timestamp"/> is the delivery's signed time, for
    /// gateways that sign one (Cashfree); a delivery signed too long ago is refused.
    /// </summary>
    string? VerifyWebhook(string? provider, string payload, string signature, string? timestamp, Guid? facilityId);

    /// <summary>
    /// Returns money to the payment's source, through the gateway that took it. <paramref name="idempotencyKey"/> (at
    /// most 40 letters and digits) names the attempt: a repeated request with the same key gets the refund already
    /// made, so a request sent twice (a retry after a timeout, a second click) never refunds twice.
    /// </summary>
    Task<RefundResult> RefundAsync(
        GatewayPaymentRef payment, decimal amount, string reason, string? idempotencyKey, Guid? facilityId,
        CancellationToken cancellationToken);

    /// <summary>The gateways this facility has an account set up for, its gateway for new payments first.</summary>
    Task<IReadOnlyList<string>> ProvidersAsync(Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>
    /// Settlements one gateway paid to the bank on <paramref name="settledOn"/> (an Indian calendar day), with their
    /// transactions (null <paramref name="provider"/>: the facility's gateway).
    /// </summary>
    Task<PaymentSettlementReport> GetSettlementsAsync(DateOnly settledOn, string? provider, Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>Where a refund stands at the gateway that made it: pending until the bank confirms it, then processed or failed.</summary>
    Task<RefundStatusResult> GetRefundStatusAsync(string refundId, GatewayPaymentRef payment, Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>One dispute (chargeback) as the named gateway holds it now, or why it could not be read.</summary>
    Task<GatewayDisputeReport> GetDisputeAsync(string disputeId, string? provider, Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>Every dispute raised at the named gateway since <paramref name="since"/>, or why they could not all be read.</summary>
    Task<GatewayDisputeReport> GetDisputesAsync(DateTimeOffset since, string? provider, Guid? facilityId, CancellationToken cancellationToken);
}

// ---------- Card/UPI POS terminal ----------
public sealed record PosSaleRequest(string TerminalId, decimal Amount, string Reference, string? Mode = null);

public enum PosTransactionStatus
{
    Initiated = 0,
    AwaitingCustomer,
    Approved,
    Declined,
    Cancelled,
    TimedOut,

    /// <summary>
    /// The terminal's answer to the sale upload was lost (a timeout, a dropped connection, a server error): the sale may
    /// be on the terminal and the customer may still pay. It carries a generated <c>unconfirmed-…</c> id, because the
    /// provider's reference was in the lost answer, so the outcome cannot be asked for.
    /// </summary>
    Unconfirmed,

    /// <summary>An unconfirmed sale whose window on the terminal has passed: the outcome stays unknown and the accountants check it.</summary>
    Lapsed,
}

/// <param name="TerminalUnusable">
/// The sale could not be asked about because its terminal cannot be reached as configured now (taken out of the settings,
/// an unusable address, the service refusing the call): the status says nothing of the sale, which stays as it was.
/// </param>
public sealed record PosTransactionResult(
    string TransactionId, PosTransactionStatus Status, string? ApprovalCode, string? CardLast4, string? Rrn, string? Message, bool TerminalUnusable = false);

/// <summary>
/// Every call names the facility whose terminal settings apply (null: the signed-in facility), because the background
/// re-check of sales the counter left open has no signed-in facility.
/// </summary>
public interface IPosTerminal
{
    string Provider { get; }

    /// <summary>
    /// The provider the facility's POS settings name now (<c>none</c> when POS is off or the provider unknown), worked out
    /// without calling a terminal: a sale started with another one is not asked about.
    /// </summary>
    Task<string> ConfiguredProviderAsync(Guid? facilityId, CancellationToken cancellationToken);

    Task<PosTransactionResult> StartSaleAsync(PosSaleRequest request, Guid? facilityId, CancellationToken cancellationToken);

    Task<PosTransactionResult> GetStatusAsync(string transactionId, Guid? facilityId, CancellationToken cancellationToken);

    Task<PosTransactionResult> CancelAsync(string transactionId, Guid? facilityId, CancellationToken cancellationToken);
}

// ---------- Biometric attendance terminals (read by HC360) ----------
/// <summary>A terminal HC360 reads punches from, as registered in HR.</summary>
/// <param name="FacilityId">Facility whose biometric settings apply.</param>
/// <param name="SerialNumber">The registered serial number: a terminal that reports another one is not read.</param>
/// <param name="Host">The terminal's IP address or host name on the device network.</param>
public sealed record AttendanceTerminal(Guid FacilityId, string SerialNumber, string Host, int Port);

/// <summary>One attendance record as the terminal holds it, in the terminal's own clock.</summary>
/// <param name="StatusCode">Punch state: 0 check-in, 1 check-out, 2 break-out, 3 break-in, 4 overtime-in, 5 overtime-out.</param>
/// <param name="VerifyMode">How the person was verified: 0 password, 1 fingerprint, 2 card, 15 face…</param>
public sealed record TerminalPunchRecord(string Pin, DateTime LocalTime, int StatusCode, int VerifyMode, string? WorkCode);

/// <param name="Error">Why the terminal could not be read, in words for HR staff.</param>
/// <param name="TerminalTime">The terminal's clock when it was read, to show how far it has drifted.</param>
/// <param name="Records">Every attendance record the terminal holds: terminals cannot be asked for a period.</param>
/// <param name="Info">What the terminal says about itself, when it says it.</param>
public sealed record AttendanceTerminalRead(
    bool Success, string? Error, DateTime? TerminalTime, IReadOnlyList<TerminalPunchRecord> Records, TerminalInfo? Info = null)
{
    public static AttendanceTerminalRead Failed(string error) => new(false, error, null, []);
}

/// <summary>
/// What a terminal says about itself when it is read: its firmware and name, and how much of its memory is used. A
/// terminal whose attendance memory is full stops keeping punches (or overwrites the oldest, as set on it), so HR is
/// told before it is. Each value is null when the terminal does not say.
/// </summary>
/// <param name="DeviceName">The model name the terminal reports (for example <c>SpeedFace-V5L</c>).</param>
/// <param name="Users">People enrolled on the terminal.</param>
/// <param name="Records">Attendance records the terminal holds.</param>
public sealed record TerminalInfo(
    string? Firmware,
    string? DeviceName,
    int? Users,
    int? UserCapacity,
    int? Fingerprints,
    int? FingerprintCapacity,
    int? Faces,
    int? FaceCapacity,
    int? Records,
    int? RecordCapacity);

/// <summary>A person enrolled on a terminal, as the terminal lists them.</summary>
/// <param name="Pin">The number the person punches with, which the punches carry.</param>
/// <param name="Name">The name entered on the terminal, or null.</param>
/// <param name="IsAdministrator">Enrols people or manages the terminal (any role above a normal user).</param>
/// <param name="IsDisabled">Switched off on the terminal: the terminal refuses their punches.</param>
public sealed record TerminalUser(string Pin, string? Name, bool IsAdministrator, bool IsDisabled);

/// <param name="Error">Why the list could not be read, in words for HR staff.</param>
public sealed record TerminalUsersRead(bool Success, string? Error, IReadOnlyList<TerminalUser> Users)
{
    public static TerminalUsersRead Failed(string error) => new(false, error, []);
}

/// <summary>
/// Reads attendance terminals that cannot push to HC360 (INT-BIO "pull"). Read are the attendance records, the clock,
/// what the terminal says about itself and, when HR asks, the people enrolled on it (number, name and role only):
/// fingerprints and faces are never asked for, and nothing on the terminal is changed apart from its clock, when HR
/// sets it.
/// </summary>
/// <param name="Provider"><c>zkteco</c>, <c>simulator</c>, or null when terminals cannot be read.</param>
/// <param name="Problem">Why terminals cannot be read, in words for HR staff.</param>
public sealed record AttendanceTerminalReading(string? Provider, string? Problem);

public interface IAttendanceTerminalClient
{
    /// <summary>How the facility's terminals are read, so HR sees before saving a terminal whether it can be.</summary>
    Task<AttendanceTerminalReading> ReadingAsync(Guid facilityId, CancellationToken cancellationToken);

    Task<AttendanceTerminalRead> ReadAsync(AttendanceTerminal terminal, CancellationToken cancellationToken);

    /// <summary>Sets the terminal's clock. Returns why it could not, or null.</summary>
    Task<string?> SetClockAsync(AttendanceTerminal terminal, DateTime localTime, CancellationToken cancellationToken);

    /// <summary>
    /// The people enrolled on the terminal, so HR can see who can punch on it and link each number to an employee. Only
    /// the number, name and role are taken from each entry; the password and card number the terminal sends with them are
    /// skipped, and fingerprints and faces are never asked for.
    /// </summary>
    Task<TerminalUsersRead> UsersAsync(AttendanceTerminal terminal, CancellationToken cancellationToken);

    /// <summary>
    /// Training only: records a punch on the simulated terminal, as an employee would at a real one, for the next read
    /// to bring in. Returns why it could not (for example when the facility does not use the simulator), or null.
    /// </summary>
    Task<string?> PunchOnTrainingTerminalAsync(AttendanceTerminal terminal, string pin, DateTime localTime, CancellationToken cancellationToken);
}

// ---------- Aadhaar authentication with a fingerprint (INT-BIO) ----------
/// <summary>
/// How the facility's Aadhaar authentication is set up, for the workstation that captures the fingerprint: what to ask
/// the RD service for, or why fingerprints cannot be checked.
/// </summary>
/// <param name="Provider"><c>uidai</c>, <c>simulator</c>, or null when Aadhaar authentication is not available.</param>
/// <param name="Problem">Why it is not available, in words for staff.</param>
/// <param name="Environment">The UIDAI environment captures must be encrypted for: <c>P</c>, <c>PP</c> or <c>S</c>.</param>
/// <param name="FingerDataType">The RD <c>fType</c> to ask for: 0 minutiae, 1 image, 2 both.</param>
/// <param name="Training">The simulator answers: a training capture may be used where no reader is connected.</param>
public sealed record AadhaarCaptureSetup(
    string? Provider,
    string? Problem,
    string Environment = "P",
    int FingerDataType = 2,
    int FingerCount = 1,
    int TimeoutSeconds = 15,
    bool Training = false);

/// <summary>
/// A fingerprint to check against an Aadhaar number with UIDAI. The Aadhaar Act allows authentication only with the
/// holder's consent, given after being told what it is for, so there is no check without it: whoever makes one states
/// that the person agreed, as UIDAI's request does (<c>rc="Y"</c>).
/// </summary>
public sealed record AadhaarFingerprintCheck
{
    /// <param name="aadhaarNumber">The 12-digit Aadhaar number or the 16-digit Virtual ID, as given; never stored.</param>
    /// <param name="pidData">The RD service's <c>PidData</c> document, as the device returned it (encrypted for UIDAI).</param>
    /// <param name="residentConsented">The person agreed to Aadhaar authentication, after being told what it is for.</param>
    /// <param name="facilityId">Facility whose settings apply (null: the signed-in user's).</param>
    /// <exception cref="ArgumentException">The person did not agree.</exception>
    public AadhaarFingerprintCheck(string aadhaarNumber, string pidData, bool residentConsented, Guid? facilityId = null)
    {
        if (!residentConsented)
        {
            throw new ArgumentException("An Aadhaar check needs the person's consent, given after being told what it is for.", nameof(residentConsented));
        }

        AadhaarNumber = aadhaarNumber;
        PidData = pidData;
        FacilityId = facilityId;
    }

    public string AadhaarNumber { get; init; }

    public string PidData { get; init; }

    public Guid? FacilityId { get; init; }
}

public enum AadhaarCheckOutcome
{
    /// <summary>UIDAI says the fingerprint belongs to the Aadhaar number.</summary>
    Verified,

    /// <summary>UIDAI says it does not, or the number cannot be authenticated (cancelled, biometrics locked…).</summary>
    NotVerified,

    /// <summary>UIDAI could not be asked or did not answer: nothing is known about the person.</summary>
    Failed,
}

/// <summary>What UIDAI answered, without the Aadhaar number or anything biometric.</summary>
/// <param name="Message">The outcome in words for staff.</param>
/// <param name="ErrorCode">UIDAI's error code (<c>err</c>) when it refused, such as <c>300</c> for a fingerprint that did not match.</param>
/// <param name="TransactionId">The transaction id HC360 sent (<c>txn</c>).</param>
/// <param name="ResponseCode">UIDAI's code for the authentication (<c>AuthRes/@code</c>), the reference to quote to UIDAI.</param>
/// <param name="DeviceProviderId">The capturing device's provider (<c>dpId</c>), for the record.</param>
/// <param name="DeviceModelId">The capturing device's model (<c>mi</c>), for the record.</param>
public sealed record AadhaarCheckResult(
    AadhaarCheckOutcome Outcome,
    string Message,
    string Provider,
    string? ErrorCode = null,
    string? TransactionId = null,
    string? ResponseCode = null,
    string? DeviceProviderId = null,
    string? DeviceModelId = null)
{
    public static AadhaarCheckResult Fail(string provider, string message) => new(AadhaarCheckOutcome.Failed, message, provider);
}

/// <summary>
/// Checks a fingerprint captured by a UIDAI registered device against an Aadhaar number (SRS INT-BIO). A registered
/// device encrypts the fingerprint for UIDAI before it leaves the reader, so only UIDAI can match it: HC360 sends it,
/// with the number, through the authentication service agency (ASA) of the AUA licence the hospital holds. The number
/// and the capture are used for the one request and kept nowhere, and the person must have agreed first.
/// </summary>
public interface IAadhaarAuthenticator
{
    /// <summary>What the workstation should capture, or why it need not.</summary>
    Task<AadhaarCaptureSetup> SetupAsync(Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>Asks UIDAI. Never throws for an unusable request or a failed call: the result says why.</summary>
    Task<AadhaarCheckResult> AuthenticateAsync(AadhaarFingerprintCheck check, CancellationToken cancellationToken);
}

// ---------- Accounting (Tally) ----------

/// <summary>How a part of a line on a party's ledger stands against the party's bills (Tally's bill-wise details).</summary>
public enum AccountingBillType
{
    /// <summary>A new bill of the party: what is owed on it starts here (Tally's "New Ref").</summary>
    NewRef = 0,

    /// <summary>Settles or reduces a bill the party already has (Tally's "Agst Ref").</summary>
    AgainstRef,

    /// <summary>Paid before the bill it will be set against (Tally's "Advance").</summary>
    Advance,

    /// <summary>Set against no bill (Tally's "On Account"); it has no name.</summary>
    OnAccount,
}

/// <summary>
/// A part of a ledger line on a party's ledger (a payer, a supplier) set against one of the party's bills, so the party's
/// outstanding shows bill by bill (Tally's <c>BILLALLOCATIONS.LIST</c>). <paramref name="Amount"/> is positive and takes
/// the line's side; a line's allocations add up to its amount.
/// </summary>
/// <param name="Name">The bill: a bill number, a supplier's invoice number; none for <see cref="AccountingBillType.OnAccount"/>.</param>
public sealed record AccountingBillAllocation(string? Name, AccountingBillType Type, decimal Amount);

/// <summary>How money moved through the bank (Tally's <c>TRANSACTIONTYPE</c> of a bank allocation).</summary>
public enum AccountingBankTransaction
{
    /// <summary>Anything else: a card or wallet settlement, cash, a transfer HC360 has no reference for.</summary>
    Others = 0,

    Cheque,

    /// <summary>A transfer the bank identifies by its UTR: NEFT, RTGS, IMPS or UPI (Tally's "e-Fund Transfer").</summary>
    EFundTransfer,
}

/// <summary>
/// The bank details of a part of a line on a bank ledger (Tally's <c>BANKALLOCATIONS.LIST</c>), which the bank
/// reconciliation in Tally matches with the statement: the cheque's number or the transfer's UTR and the instrument's
/// date. <paramref name="Amount"/> is positive and takes the line's side; a line's bank allocations add up to its amount.
/// </summary>
/// <param name="Date">The voucher's date.</param>
/// <param name="InstrumentDate">The cheque's date; a transfer's is its day. The voucher's date when not given.</param>
/// <param name="BankName">The bank a cheque is drawn on, when known.</param>
public sealed record AccountingBankAllocation(
    DateOnly Date, AccountingBankTransaction TransactionType, decimal Amount, string? InstrumentNumber = null, DateOnly? InstrumentDate = null, string? BankName = null);

/// <param name="CostCentre">The cost centre the line is allocated to, under the configured cost category.</param>
public sealed record AccountingEntry(string LedgerName, decimal Amount, bool IsDebit, string? CostCentre = null)
{
    /// <summary>How the line stands against the party's bills; empty for a ledger without bills. The amounts add up to the line's.</summary>
    public IReadOnlyList<AccountingBillAllocation> BillAllocations { get; init; } = [];

    /// <summary>The cheques and transfers a line on a bank ledger is made of; empty for any other ledger. The amounts add up to the line's.</summary>
    public IReadOnlyList<AccountingBankAllocation> BankAllocations { get; init; } = [];

    /// <summary>Two lines are the same when everything sent for them is, their allocations compared part by part.</summary>
    public bool Equals(AccountingEntry? other) =>
        other is not null
        && LedgerName == other.LedgerName && Amount == other.Amount && IsDebit == other.IsDebit && CostCentre == other.CostCentre
        && BillAllocations.SequenceEqual(other.BillAllocations) && BankAllocations.SequenceEqual(other.BankAllocations);

    public override int GetHashCode() => HashCode.Combine(LedgerName, Amount, IsDebit, CostCentre, BillAllocations.Count, BankAllocations.Count);
}

/// <summary>
/// The other party of a voucher registered for GST (a B2B buyer, a supplier), as the accounting system's GST reports and
/// the matching with GSTR-2B need it.
/// </summary>
/// <param name="LedgerName">The party's ledger (Tally's <c>PARTYLEDGERNAME</c>); renamed by the ledger map like any other.</param>
/// <param name="Gstin">The party's GSTIN (<c>PARTYGSTIN</c>), when it has one.</param>
/// <param name="StateName">The party's state as GST names it (<c>STATENAME</c>).</param>
/// <param name="PlaceOfSupply">The state of supply as GST names it (<c>PLACEOFSUPPLY</c>).</param>
public sealed record AccountingParty(string LedgerName, string? Gstin = null, string? StateName = null, string? PlaceOfSupply = null);

/// <param name="Reference">
/// HC360's stable key for the voucher (a bill, receipt or refund number). The accounting system keeps it as the voucher's
/// remote id (<see cref="RemoteId"/>), so sending the same voucher again alters it instead of adding a copy.
/// </param>
public sealed record AccountingVoucher(string VoucherType, DateOnly Date, string Number, string Narration, IReadOnlyList<AccountingEntry> Entries, string? Reference = null)
{
    /// <summary>The party registered for GST: the buyer of a B2B sale, the supplier of a purchase.</summary>
    public AccountingParty? Party { get; init; }

    /// <summary>A purchase's bill as the supplier numbered it (Tally's <c>REFERENCE</c>, the supplier's invoice number).</summary>
    public string? SupplierInvoiceNumber { get; init; }

    /// <summary>The date of the supplier's invoice (Tally's <c>REFERENCEDATE</c>).</summary>
    public DateOnly? SupplierInvoiceDate { get; init; }

    /// <summary>
    /// The accounting company the voucher goes to when it is not the facility's own: the pharmacy's books, kept in a Tally
    /// company of their own once it supplies under its own GSTIN. Null for the facility's company.
    /// </summary>
    public string? Company { get; init; }

    /// <summary>Starts every remote id HC360 gives the accounting system, which tells HC360's vouchers from the hospital's own.</summary>
    public const string RemoteIdPrefix = "HC360-";

    /// <summary>The id the accounting system keeps for the voucher (Tally's <c>REMOTEID</c>); null without a reference.</summary>
    public string? RemoteId => string.IsNullOrWhiteSpace(Reference) ? null : RemoteIdPrefix + Reference.Trim();

    /// <summary>The key HC360 tracks the voucher by: its reference, else its number.</summary>
    public string Key => string.IsNullOrWhiteSpace(Reference) ? Number.Trim() : Reference.Trim();

    /// <summary>The voucher's value: the total of its debit lines, which equals its credit lines when it balances.</summary>
    public decimal Amount => Entries.Where(e => e.IsDebit).Sum(e => e.Amount);
}

/// <summary>What the accounting system did with one voucher it was sent.</summary>
public enum AccountingVoucherOutcome
{
    /// <summary>Not sent: the import stopped before it, because the accounting system could not be reached.</summary>
    NotSent = 0,

    Created,
    Altered,

    /// <summary>Accepted in a batch whose counts do not say whether it was created or altered.</summary>
    Accepted,

    /// <summary>Refused; the answer's message says why.</summary>
    Rejected,

    /// <summary>Sent, but the answer does not account for it (the accounting system ignored it, for example).</summary>
    Unconfirmed,
}

/// <param name="Key">The voucher's <see cref="AccountingVoucher.Key"/>.</param>
public sealed record AccountingVoucherAnswer(string Key, AccountingVoucherOutcome Outcome, string? Message = null);

public sealed record AccountingExportResult(bool Success, int Created, int Altered, int Errors, string? Message)
{
    /// <summary>The answer for each voucher, in the order sent; empty when nothing was sent.</summary>
    public IReadOnlyList<AccountingVoucherAnswer> Vouchers { get; init; } = [];

    /// <summary>No accounting system is set up for the facility, so nothing was sent and a retry would not help.</summary>
    public bool NotConfigured { get; init; }
}

public enum AccountingConnectionState
{
    /// <summary>No accounting system is set up for the facility, or it is switched off: day books are imported from a file.</summary>
    NotConfigured = 0,

    Ready,

    /// <summary>Set up, but the settings cannot be used; the message says why.</summary>
    Invalid,
}

public sealed record AccountingConnection(AccountingConnectionState State, string? Provider, string? Message);

/// <summary>How a voucher HC360 sent compares with the accounting system's copy.</summary>
public enum AccountingVoucherMatch
{
    Matched = 0,

    /// <summary>Not in the accounting system on the voucher's date: deleted there, moved to another date, or never sent.</summary>
    Missing,

    /// <summary>Present, with another amount.</summary>
    AmountDiffers,

    /// <summary>Present with the same amount, but another voucher type, date or other ledgers.</summary>
    Changed,

    /// <summary>Cancelled, or made optional, in the accounting system, so it is not in the books.</summary>
    NotInBooks,
}

/// <param name="Key">The voucher's <see cref="AccountingVoucher.Key"/>.</param>
/// <param name="FoundAmount">The amount the accounting system holds, when it holds the voucher.</param>
/// <param name="FoundNumber">The accounting system's voucher number (it may renumber vouchers it numbers itself).</param>
public sealed record AccountingVoucherCheck(string Key, AccountingVoucherMatch Match, decimal? FoundAmount, string? FoundNumber, string? Detail);

/// <summary>
/// A voucher the accounting system holds on the date with an HC360 remote id that was not among the vouchers compared:
/// left over from an earlier version of a day book, or sent for another facility.
/// </summary>
/// <param name="Key">The remote id without <see cref="AccountingVoucher.RemoteIdPrefix"/>.</param>
public sealed record AccountingVoucherFound(string Key, string? VoucherType, string? Number, DateOnly Date, decimal Amount, bool InBooks);

public sealed record AccountingReadBack(bool Success, string? Message, IReadOnlyList<AccountingVoucherCheck> Vouchers, IReadOnlyList<AccountingVoucherFound> Others)
{
    /// <summary>No accounting system is set up for the facility, so nothing could be read.</summary>
    public bool NotConfigured { get; init; }
}

public interface IAccountingExporter
{
    string Provider { get; }

    Task<bool> PingAsync(CancellationToken cancellationToken);

    /// <summary>Whether an accounting system is set up for the facility (null: the signed-in facility, then the all-facility settings).</summary>
    Task<AccountingConnection> GetConnectionAsync(Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>
    /// Sends vouchers with the facility's settings (null: the signed-in facility, then the all-facility settings). Background
    /// posting has no signed-in facility, so it names the facility whose day book it sends.
    /// </summary>
    Task<AccountingExportResult> PushVouchersAsync(IReadOnlyList<AccountingVoucher> vouchers, Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>
    /// Reads back the vouchers the accounting system holds for <paramref name="date"/> and compares each of
    /// <paramref name="expected"/> with its copy there, by remote id: present, amount, type and ledgers.
    /// </summary>
    Task<AccountingReadBack> ReadBackAsync(DateOnly date, IReadOnlyList<AccountingVoucher> expected, Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>Import file for manual loading when the accounting server is unreachable.</summary>
    string BuildImportFile(IReadOnlyList<AccountingVoucher> vouchers);
}

// ---------- PACS / DICOMweb ----------
/// <param name="StudyInstanceUid">One study by its UID (for a study whose accession number DICOM cannot carry).</param>
/// <param name="FacilityId">Facility whose PACS settings apply (null: the signed-in facility, then the all-facility settings).</param>
/// <param name="ExpectedPatientId">
/// The patient ID HC360 expects the study under. It is not a search key: a real PACS is searched without it, so a study
/// held under another patient is still found and refused. Only the training simulator uses it, answering with it as a
/// PACS holding the right study would.
/// </param>
public sealed record PacsStudyQuery(
    string? PatientId = null,
    string? AccessionNumber = null,
    DateOnly? From = null,
    DateOnly? To = null,
    string? Modality = null,
    string? StudyInstanceUid = null,
    Guid? FacilityId = null,
    string? ExpectedPatientId = null);

public sealed record ImagingStudyInfo(string StudyInstanceUid, string? AccessionNumber, string? PatientId, string? PatientName, DateTimeOffset? StudyDate, string? Modalities, string? Description, int? SeriesCount, int? InstanceCount);

/// <summary>One series of a study as the PACS reports it (QIDO-RS).</summary>
public sealed record ImagingSeriesInfo(string SeriesInstanceUid, string? Modality, int? SeriesNumber, string? Description, string? BodyPart, int? InstanceCount);

/// <summary>One object of a series (QIDO-RS). <paramref name="Frames"/> is 1 for single-frame images.</summary>
public sealed record ImagingInstanceInfo(string SopInstanceUid, string? SopClassUid, int? InstanceNumber, int Frames, int? Rows, int? Columns);

public enum PacsImageKind
{
    /// <summary>The image, rendered by the PACS as JPEG or PNG (WADO-RS rendered).</summary>
    Rendered = 0,

    /// <summary>A small picture of a series (WADO-RS thumbnail).</summary>
    Thumbnail,
}

/// <summary>
/// An image to fetch through the PACS. Without <paramref name="SopInstanceUid"/> it is the thumbnail of the series.
/// <paramref name="Frame"/> is 1-based, for multi-frame objects. <paramref name="Size"/> is the longest side wanted, in
/// pixels; the PACS fits the image inside it.
/// </summary>
/// <param name="FacilityId">Facility whose PACS settings apply (null: the signed-in facility, then the all-facility settings).</param>
public sealed record PacsImageRequest(
    string StudyInstanceUid,
    string SeriesInstanceUid,
    string? SopInstanceUid,
    int? Frame,
    PacsImageKind Kind,
    int Size,
    Guid? FacilityId = null);

public enum PacsImageStatus
{
    Ok = 0,

    /// <summary>The PACS has no such object.</summary>
    NotFound,

    /// <summary>The PACS does not offer this kind of image (many have no thumbnails).</summary>
    NotAvailable,
}

/// <summary>
/// A JPEG or PNG image (<see cref="PacsImageStatus.Ok"/>), or why there is none. <see cref="Content"/> is the part of
/// the buffer the image was read into that it fills, so it is handed on without another copy.
/// </summary>
public sealed record PacsImage(
    PacsImageStatus Status, ReadOnlyMemory<byte> Content = default, string? ContentType = null);

/// <summary>
/// The patient and study that objects sent to the PACS are filed under (STOW-RS). HC360 writes these over the values the
/// machine recorded, so the objects reach the PACS under the patient's UHID and HC360's study; the machine's values are
/// kept in each object's Original Attributes Sequence. Values are already in DICOM form: the name as PN
/// (<c>FAMILY^GIVEN</c>), the birth date as <c>yyyyMMdd</c>, the sex as <c>M</c>, <c>F</c> or <c>O</c>, and an accession
/// number of at most 16 characters (null when HC360's is longer).
/// </summary>
public sealed record PacsStudyIdentity(
    string PatientId,
    string PatientName,
    string? BirthDate,
    string? Sex,
    string StudyInstanceUid,
    string? AccessionNumber,
    string? StudyDescription);

/// <summary>A file to send. <paramref name="Reference"/> is the caller's name for it (HC360's file id), echoed in its outcome.</summary>
public sealed record PacsStoreFile(string Reference, byte[] Content);

/// <param name="FacilityId">Facility whose PACS settings apply (null: the signed-in facility, then the all-facility settings).</param>
public sealed record PacsStoreRequest(PacsStudyIdentity Study, IReadOnlyList<PacsStoreFile> Files, Guid? FacilityId = null);

public enum PacsStoreStatus
{
    /// <summary>The PACS holds the object.</summary>
    Stored = 0,

    /// <summary>The PACS answered and refused the object; the message says why.</summary>
    Refused,

    /// <summary>The object did not reach the PACS (unreachable, timed out, a server error); sending it again may work.</summary>
    Failed,

    /// <summary>Not a DICOM object HC360 can send: unreadable, or without its SOP class and instance UIDs.</summary>
    NotDicom,
}

/// <summary>
/// What became of one file sent to the PACS. <paramref name="SopInstanceUid"/> is the object's UID when HC360 could read
/// it. <paramref name="Message"/> says why it was not stored, or the PACS's warning about one it stored.
/// </summary>
public sealed record PacsStoreOutcome(string Reference, PacsStoreStatus Status, string? SopInstanceUid, string? Message);

/// <summary>
/// The PACS (INT-PACS, IMG-02). Searches and image retrieval that cannot run (PACS not configured, disabled, unreachable,
/// or an answer HC360 will not pass on) throw <see cref="HttpRequestException"/> whose message is safe to show to staff.
/// Credentials stay on the server: callers get study data and finished images, never a PACS address.
/// </summary>
public interface IPacsClient
{
    Task<bool> PingAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<ImagingStudyInfo>> FindStudiesAsync(PacsStudyQuery query, CancellationToken cancellationToken);

    /// <summary>The series of a study (QIDO-RS).</summary>
    Task<IReadOnlyList<ImagingSeriesInfo>> FindSeriesAsync(string studyInstanceUid, Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>The objects of a series, in instance-number order (QIDO-RS).</summary>
    Task<IReadOnlyList<ImagingInstanceInfo>> FindInstancesAsync(string studyInstanceUid, string seriesInstanceUid, Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>A rendered image or a thumbnail (WADO-RS): only JPEG or PNG, within a size limit.</summary>
    Task<PacsImage> RetrieveImageAsync(PacsImageRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Sends DICOM objects to the PACS (STOW-RS), one request per object, filed under <see cref="PacsStoreRequest.Study"/>.
    /// Returns one outcome per file, in order: a file that is not DICOM, or that the PACS refuses or cannot be reached
    /// for, gets its own outcome and the others are still sent. Sending an object again is safe: the PACS keeps one copy
    /// per SOP instance UID.
    /// </summary>
    /// <exception cref="HttpRequestException">PACS is not configured or disabled; the message is safe to show to staff.</exception>
    Task<IReadOnlyList<PacsStoreOutcome>> StoreAsync(PacsStoreRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// The PACS that objects sent now for the facility go to: its provider and STOW-RS address (no credentials). A
    /// caller records it with each outcome, so an object stored in another PACS (before the PACS was changed, or in the
    /// simulator while training) is not taken as being in this one.
    /// </summary>
    /// <exception cref="HttpRequestException">PACS is not configured or disabled; the message is safe to show to staff.</exception>
    Task<string> StoreDestinationAsync(Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>
    /// Viewer launch URL built from the configured template (for example OHIF/Weasis/vendor viewer). Null when no
    /// template is configured, or when it needs a value that is not given: a template with <c>{studyUid}</c> needs the
    /// study UID, one with <c>{accession}</c> the accession number.
    /// </summary>
    string? BuildViewerUrl(string? studyInstanceUid, string? accessionNumber);
}

// ---------- ICD / procedure coding ----------
public sealed record IcdSearchResult(string Code, string Title, string Release, string? Chapter = null, bool IsLeaf = true);

public interface IIcdLookup
{
    /// <summary>Online lookup (WHO ICD-API). Local catalogue search is served by the Clinical module.</summary>
    Task<IReadOnlyList<IcdSearchResult>> SearchAsync(string text, string release, int limit, CancellationToken cancellationToken);
}

// ---------- Barcode / label printing ----------
public enum LabelSymbology
{
    Code128 = 0,
    QrCode,
}

/// <param name="Dpi">The label printer's resolution: 203 or 300 dots per inch.</param>
public sealed record LabelRequest(string Value, LabelSymbology Symbology, IReadOnlyList<string> TextLines, int WidthMm = 50, int HeightMm = 25, int Copies = 1, int Dpi = 203);

public interface ILabelPrinterService
{
    /// <summary>Raw printer language (ZPL for Zebra, TSPL for TSC) that HC360 Desktop sends to the label printer.</summary>
    string Build(LabelRequest request, string language);
}

// ---------- AI ----------
public sealed record AiMessage(string Role, string Content);

public sealed record AiRequest(string Purpose, string SystemPrompt, IReadOnlyList<AiMessage> Messages, int MaxTokens = 1024, string? JsonSchema = null);

public sealed record AiCompletion(bool Success, string? Text, string? Model, int InputTokens, int OutputTokens, string? Error);

public interface IAiTextService
{
    bool IsEnabled { get; }

    Task<AiCompletion> CompleteAsync(AiRequest request, CancellationToken cancellationToken);
}

public interface ISpeechToText
{
    bool IsEnabled { get; }

    Task<string> TranscribeAsync(Stream audio, string contentType, string language, CancellationToken cancellationToken);
}
