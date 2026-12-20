using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>
/// A billable event raised by a clinical or support module (charge capture). Posting is idempotent on
/// (<see cref="SourceModule"/>, <see cref="SourceReference"/>), so WiFi retries never double-charge.
/// </summary>
public sealed record ChargeRequest
{
    public required Guid PatientId { get; init; }
    public Guid? VisitId { get; init; }
    public Guid? AdmissionId { get; init; }

    /// <summary>
    /// The facility a charge with no stay or visit is billed at, on its tariff: the facility whose service it is (a health
    /// check-up's package is billed at the facility that booked it, whichever facility's desk checks the patient in). A
    /// stay or a visit is billed at its own facility, which decides over this one. Null for the facility the user works at,
    /// or else the patient's registration facility.
    /// </summary>
    public Guid? FacilityId { get; init; }

    public required Guid ServiceItemId { get; init; }
    public decimal Quantity { get; init; } = 1;

    /// <summary>Overrides the tariff price (for example pharmacy MRP or implant cost).</summary>
    public decimal? UnitPriceOverride { get; init; }

    public string? Description { get; init; }

    /// <summary>Module key, for example "diagnostics.lab", "pharmacy.ip", "inpatient.bed".</summary>
    public required string SourceModule { get; init; }

    /// <summary>Stable id of the originating line (order item id, dispense line id…).</summary>
    public required string SourceReference { get; init; }

    /// <summary>
    /// For a return (a negative quantity), the source line of the charge it returns a unit of (the IP pharmacy's issue
    /// line, say), as that charge was posted. Billing then knows which bill charged the returned unit, and credits the
    /// return there: a unit the patient paid on an interim bill goes back to the patient, not to the insurer's final bill.
    /// Null for a charge that is no return, or a return of a charge with no source line to name.
    /// </summary>
    public ChargeSource? ReturnOf { get; init; }

    /// <summary>Ordering/performing practitioner — drives doctor fee accounting.</summary>
    public Guid? PractitionerId { get; init; }

    public Guid? DepartmentId { get; init; }
    public DateTimeOffset? ServiceDate { get; init; }

    /// <summary>For a day of a bed (Inpatient's bed-day charge), the kind of room, which decides its GST; null otherwise.</summary>
    public RoomCharge? Room { get; init; }

    /// <summary>
    /// For an implant or another medical device from stock, what the bill must say of it (NPPA), and the most a unit
    /// may be charged; null for a service.
    /// </summary>
    public DeviceDetails? Device { get; init; }

    /// <summary>
    /// The GSTIN of the registration that supplies the line when it is not the hospital's own: the pharmacy's, for what its
    /// IP pharmacy issues to a ward once it sells under its own GSTIN (<see cref="PharmacyGstRegistration"/>). The line
    /// stays on the patient's bill, so the patient and the insurer settle the stay in one place, but it is the pharmacy's
    /// supply, on the pharmacy's own invoice: the hospital charges no GST of its own on it, leaves it out of its own GST
    /// returns, and in its accounts owes it to the pharmacy instead of taking it as income. A return of the line takes the
    /// GSTIN of the charge it returns. Null for the hospital's own services.
    /// </summary>
    public string? SupplierGstin { get; init; }

    /// <summary>
    /// A charge the module posts by itself and posts again until billing accepts it (a bed's day, a nursing day, a
    /// consultant's visit of a stay in progress). Billing keeps a refusal of one on record, cleared when it posts or its
    /// source is cancelled: System health warns while one stands, and a stay's final bill is not finalized over it. A
    /// charge its module does not post again (a diet's day, charged on the day only) is not automatic: its refusal could
    /// never clear.
    /// </summary>
    public bool Automatic { get; init; }
}

/// <summary>The source line of a charge: the module that posted it and its reference there (<see cref="ChargeRequest.SourceModule"/>, <see cref="ChargeRequest.SourceReference"/>).</summary>
public sealed record ChargeSource(string SourceModule, string SourceReference);

/// <summary>
/// A medical device on a bill (an implant, a stent, a catheter, a consumable from stock) as NPPA asks a hospital to bill
/// a coronary stent or a knee implant: its brand, its manufacturer or importer, its specification (for a stent, its
/// category first: bare-metal or drug-eluting), the batch and serial number of the pack used, the MRP printed on that
/// pack, and for a price-controlled device the NPPA ceiling price with GST. Prices are per unit of the charge.
/// </summary>
public sealed record DeviceDetails(
    string? Brand,
    string? Manufacturer,
    string? Specification,
    string? Batch,
    string? Serial,
    decimal? Mrp,
    decimal? CeilingPrice)
{
    /// <summary>
    /// The most a unit may be charged: the lower of the pack's MRP and the NPPA ceiling price, whichever are known.
    /// A device is never sold above the price on its pack, nor a price-controlled one above its ceiling, even from a
    /// pack printed before the ceiling was cut.
    /// </summary>
    public decimal? PriceLimit() => (Mrp is > 0 ? Mrp : null, CeilingPrice is > 0 ? CeilingPrice : null) switch
    {
        ({ } mrp, { } ceiling) => Math.Min(mrp, ceiling),
        ({ } mrp, null) => mrp,
        (null, { } ceiling) => ceiling,
        _ => null,
    };

    /// <summary>True when the ceiling price, not the MRP, is what limits the price.</summary>
    public bool CeilingLimits() => CeilingPrice is > 0 && (Mrp is not > 0 || CeilingPrice < Mrp);

    /// <summary>The details, trimmed; null when there are none to print.</summary>
    public static DeviceDetails? Of(
        string? brand, string? manufacturer, string? specification, string? batch, string? serial, decimal? mrp, decimal? ceilingPrice)
    {
        var device = new DeviceDetails(
            Clean(brand), Clean(manufacturer), Clean(specification), Clean(batch), Clean(serial), mrp is > 0 ? mrp : null,
            ceilingPrice is > 0 ? ceilingPrice : null);
        return device is { Brand: null, Manufacturer: null, Specification: null, Batch: null, Serial: null, Mrp: null, CeilingPrice: null } ? null : device;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// What a day of a bed is, for GST on room rent (<c>RoomRentGst</c> in Billing): health care is exempt, but a room other
/// than an ICU, CCU, ICCU or NICU charged above ₹5,000 a day is taxed.
/// </summary>
public enum RoomCharge
{
    /// <summary>A room or bed outside intensive care.</summary>
    Room = 0,

    /// <summary>A bed in intensive or critical care (Inpatient's ICU, NICU, PICU and HDU wards): exempt whatever it costs.</summary>
    IntensiveCare,
}

public enum ChargeBillingState
{
    NotFound = 0,
    Unbilled,
    Billed,
    Paid,
    Cancelled,
}

public sealed record DischargeClearance(bool Cleared, decimal Outstanding, string? Reason);

/// <summary>
/// A patient's bill as the mortuary shows it when a body is released: what is still due on the finalized bills in every
/// facility, and whether management approved leaving with those dues (the IP account's approval on every stay that still owes).
/// </summary>
public sealed record PatientBillStanding(decimal Outstanding, bool DuesApproved);

/// <summary>
/// A class of bed a facility charges by the day, for its rate list: the bed charge, the nursing charge of each day and
/// the charge of each consultant's ward-round visit in it, whether its wards are intensive care (no GST on room rent,
/// <see cref="RoomCharge"/>), and the names of its wards.
/// </summary>
public sealed record RoomClass(
    Guid BedServiceItemId, bool IsIntensiveCare, Guid? NursingServiceItemId, Guid? VisitServiceItemId, IReadOnlyList<string> Wards);

/// <summary>Implemented by the Inpatient module, which keeps the wards and charges their days and visits.</summary>
public interface IRoomClassDirectory
{
    /// <summary>The bed classes of the facility's wards in use, in the wards' display order.</summary>
    Task<IReadOnlyList<RoomClass>> ForFacilityAsync(Guid facilityId, CancellationToken cancellationToken);
}

/// <summary>Implemented by the Billing module; other modules post charges through it.</summary>
public interface IChargePoster
{
    Task<Result<Guid>> PostAsync(ChargeRequest request, CancellationToken cancellationToken);

    Task<Result> CancelAsync(string sourceModule, string sourceReference, string reason, CancellationToken cancellationToken);
}

/// <summary>Implemented by the Billing module; read-only billing facts for lower modules.</summary>
public interface IBillingStatusProvider
{
    Task<IReadOnlyDictionary<string, ChargeBillingState>> GetStatesAsync(string sourceModule, IReadOnlyCollection<string> sourceReferences, CancellationToken cancellationToken);

    Task<decimal> GetOutstandingAsync(Guid patientId, CancellationToken cancellationToken);

    /// <summary>The patient's dues and whether management approved them, for the mortuary (a body is never held for dues).</summary>
    Task<PatientBillStanding> GetBillStandingAsync(Guid patientId, CancellationToken cancellationToken);

    Task<DischargeClearance> GetDischargeClearanceAsync(Guid admissionId, CancellationToken cancellationToken);

    /// <summary>
    /// The stays with an automatic charge of these source modules that billing refused and keeps on record
    /// (<see cref="ChargeRequest.Automatic"/>), however long ago the stay ended: their module posts those charges again
    /// until they are charged, so a refused day never holds a stay's final bill, or its discharge, for good.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetStaysWithRefusedChargesAsync(IReadOnlyCollection<string> sourceModules, CancellationToken cancellationToken);

    /// <summary>
    /// The medical devices charged to the patient (implants, stents, catheters from stock), newest first, in every facility,
    /// with what the bill says of each: brand, maker, batch, serial. Quality fills a device adverse event report (MvPI)
    /// from them. Cancelled charges and credits (a pack returned unused) are left out.
    /// </summary>
    Task<IReadOnlyList<ChargedDevice>> GetDevicesAsync(Guid patientId, CancellationToken cancellationToken);
}

/// <summary>
/// A medical device charged to a patient: the charge's description (the item's name), what the bill says of the device,
/// whether it was billed as an implant (from the surgery record or the IP pharmacy's implant issue), and the day it was
/// used, in IST.
/// </summary>
public sealed record ChargedDevice(string Description, DeviceDetails Device, bool IsImplant, DateOnly UsedOn);

/// <summary>
/// A payer's name, and the patient's policy, membership or scheme card with it, for the patient banner (UX-04). Each
/// part is null when the caller may not see it, or there is none.
/// </summary>
/// <param name="PolicyNumber">The policy number, masked as the insurance screens show it.</param>
/// <param name="ValidUntil">The last day the policy is valid.</param>
public sealed record PayerCoverageSummary(string? PayerName, string? PolicyNumber, DateOnly? ValidUntil);

/// <summary>A payer of the payer master: its name, the kind of payer its bills are billed as, and whether it is in use.</summary>
public sealed record PayerSummary(Guid Id, string Name, PayerType PayerType, bool IsActive);

/// <summary>How a patient stands with a payer on a day (<see cref="IPayerDirectory.StandingAsync"/>).</summary>
public enum PayerCover
{
    /// <summary>No policy or membership of the patient with the payer is active and in date.</summary>
    None = 0,

    /// <summary>One is active and in date, but nobody other than whoever recorded its terms has verified it.</summary>
    NotVerified,

    /// <summary>One active and in date was verified with the payer by someone other than whoever recorded its terms.</summary>
    Verified,
}

/// <summary>A payer and how the patient stands with it on a day: through which cover, valid until when.</summary>
public sealed record PayerStanding(PayerSummary Payer, PayerCover Cover, DateOnly? ValidUntil);

/// <summary>
/// The rule for putting a visit, an admission or a stay on a third party's account: the desk names the payer, and a
/// second person already stands behind it. The payer is in use and of the kind chosen, and the patient's policy or
/// membership with it is active, in date and verified with the payer by someone other than whoever recorded its terms.
/// The patient, staff and charity are chosen freely.
/// </summary>
public static class PayerChoice
{
    /// <summary>Whether a third party pays: an insurer, a company or a government scheme.</summary>
    public static bool IsThirdParty(PayerType type) => type is PayerType.Insurance or PayerType.Corporate or PayerType.GovernmentScheme;

    /// <summary>Why the payer cannot be chosen for the patient, or null when it can.</summary>
    public static Error? Refusal(PayerType type, Guid? payerId, PayerStanding? standing)
    {
        if (!IsThirdParty(type))
        {
            return null;
        }

        if (payerId is null)
        {
            return Error.Field("payerId", $"Choose the {Kind(type)} that pays.");
        }

        if (standing is null)
        {
            return Error.Field("payerId", "Choose a payer of the payer master.");
        }

        var payer = standing.Payer;
        if (!payer.IsActive)
        {
            return Error.Field("payerId", $"{payer.Name} is out of use.");
        }

        if (payer.PayerType != type)
        {
            return Error.Field("payerType", $"{payer.Name} pays as {WithArticle(payer.PayerType)}, not as {WithArticle(type)}.");
        }

        return standing.Cover switch
        {
            PayerCover.Verified => null,
            PayerCover.NotVerified => Error.Rule("payer.cover_not_verified",
                $"The patient's policy with {payer.Name} is recorded but not verified. Someone other than whoever recorded it verifies it "
                + $"with {payer.Name} (Insurance › Patient policies); until then, the patient pays."),
            _ => Error.Rule("payer.no_cover",
                $"The patient has no policy or membership with {payer.Name} valid today. Record the card (Insurance › Patient policies) "
                + "and have someone else verify it; until then, the patient pays."),
        };
    }

    private static string Kind(PayerType type) => type switch
    {
        PayerType.Insurance => "insurer",
        PayerType.Corporate => "company",
        _ => "government scheme",
    };

    private static string WithArticle(PayerType type) => type switch
    {
        PayerType.Insurance => "an insurer",
        PayerType.Corporate => "a company",
        PayerType.GovernmentScheme => "a government scheme",
        _ => "the patient",
    };
}

/// <summary>A company of the payer master (category Corporate) with its contact, as a corporate health check-up names it.</summary>
public sealed record CorporatePayer(Guid Id, string Name, string? ContactPerson, string? Phone);

/// <summary>Implemented by the Billing module, which keeps the payer master and the patients' policies.</summary>
public interface IPayerDirectory
{
    /// <summary>
    /// The payer's name, for callers who may look payers up, and the patient's policy with that payer that is active and
    /// in date today (the one valid longest, as billing picks it), for callers who may read policies.
    /// </summary>
    Task<PayerCoverageSummary> GetCoverageAsync(Guid patientId, Guid payerId, CancellationToken cancellationToken);

    /// <summary>
    /// The payer with this id, or null when there is none. Unlike <see cref="GetCoverageAsync"/> it answers whatever the
    /// caller's permissions: a module that bills its services to a payer has to know which payer that is.
    /// </summary>
    Task<PayerSummary?> FindAsync(Guid payerId, CancellationToken cancellationToken);

    /// <summary>
    /// The active corporate payers, by name, whatever the caller's permissions, like <see cref="FindAsync"/>: the
    /// check-up desk books a company's employees without reading the rest of the payer master.
    /// </summary>
    Task<IReadOnlyList<CorporatePayer>> ListCorporateAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The payer, whatever the caller's permissions (as <see cref="FindAsync"/>), and how the patient stands with it on
    /// <paramref name="day"/>, for <see cref="PayerChoice"/>; null when there is no such payer.
    /// </summary>
    Task<PayerStanding?> StandingAsync(Guid patientId, Guid payerId, DateOnly day, CancellationToken cancellationToken);
}

/// <summary>
/// Where the money for a return stands (<see cref="IReturnRefunds"/>): whether what came back was paid for, so it can be
/// handed back now, or is settled some other way.
/// </summary>
public enum ReturnRefundState
{
    /// <summary>The patient paid for what came back, on a bill no payer or package shared: it can be handed back in cash now.</summary>
    Refundable = 0,

    /// <summary>What came back is not paid for yet (not billed, on a draft, or on a bill with a balance due): it comes off what the patient owes.</summary>
    OffTheBill,

    /// <summary>An insurer, a company, a scheme or a package paid for what came back: the return is credited to it on the bill.</summary>
    ToThePayer,

    /// <summary>The billing desk has the return on a bill already, and refunds any balance there.</summary>
    AtTheBillingDesk,

    /// <summary>Handed back already (<see cref="ReturnRefundStanding.RefundNumber"/>).</summary>
    Refunded,
}

/// <summary>
/// One return's money (a charge the module posted with a negative quantity, by its source reference): its state, what it
/// would hand back or handed back, and in words why it cannot be handed back when it cannot.
/// </summary>
/// <param name="Amount">For <see cref="ReturnRefundState.Refundable"/>, the return's credit (the bill rounds the total to the rupee); for
/// <see cref="ReturnRefundState.Refunded"/>, what the refund it was handed back with paid; 0 otherwise.</param>
/// <param name="RefundNumber">For <see cref="ReturnRefundState.Refunded"/>, the refund it was handed back with, on bill <paramref name="BillNumber"/>.</param>
public sealed record ReturnRefundStanding(
    string SourceReference, ReturnRefundState State, decimal Amount, string? Reason, string? RefundNumber, string? BillNumber, DateTimeOffset? RefundedAt);

/// <summary>
/// The returns to hand back in cash at a counter outside billing (the IP pharmacy's), once a second person approved it:
/// the returns by their source, the counter that pays, why, and who asked (the approver is the signed-in user).
/// </summary>
/// <param name="Amount">The cash that was approved; when given, nothing is paid unless the bill of the returns comes to it.</param>
public sealed record ReturnRefundRequest(
    string SourceModule, IReadOnlyCollection<string> SourceReferences, string Counter, string Reason, Guid RequestedBy, string RequestedByName,
    decimal? Amount = null);

/// <summary>What a cash refund of returns made: the refund and its number, the bill of returns it refunds, and what was paid out.</summary>
public sealed record ReturnRefundReceipt(Guid RefundId, string RefundNumber, Guid BillId, string BillNumber, decimal Amount, DateTimeOffset PaidAt);

/// <summary>
/// Implemented by the Billing module: hands back in cash, at a counter outside billing, what a patient paid for something
/// that came back (an IP pharmacy ward return of medicine billed and paid on an interim or final bill). The returns go on a
/// self-pay bill of returns of their own, which is finalized, and a refund of it is paid out in cash, approved by the second
/// person who approved the request. Cash goes back only as far as cash came in for the stay.
/// </summary>
public interface IReturnRefunds
{
    /// <summary>Where the money for each of these returns stands; a reference billing has no return of is left out.</summary>
    Task<IReadOnlyDictionary<string, ReturnRefundStanding>> StandingsAsync(
        string sourceModule, IReadOnlyCollection<string> sourceReferences, CancellationToken cancellationToken);

    /// <summary>Hands the returns back in cash, in the caller's transaction (the caller saves and commits): every one must be refundable.</summary>
    Task<Result<ReturnRefundReceipt>> RefundInCashAsync(ReturnRefundRequest request, CancellationToken cancellationToken);
}

/// <summary>Fallbacks used until the Billing module registers its implementations.</summary>
internal sealed class NullChargePoster : IChargePoster
{
    public Task<Result<Guid>> PostAsync(ChargeRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<Result<Guid>>(Error.Rule("billing.unavailable", "Billing module is not installed."));

    public Task<Result> CancelAsync(string sourceModule, string sourceReference, string reason, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success());
}

internal sealed class NullRoomClassDirectory : IRoomClassDirectory
{
    public Task<IReadOnlyList<RoomClass>> ForFacilityAsync(Guid facilityId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<RoomClass>>([]);
}

internal sealed class NullPayerDirectory : IPayerDirectory
{
    public Task<PayerCoverageSummary> GetCoverageAsync(Guid patientId, Guid payerId, CancellationToken cancellationToken) =>
        Task.FromResult(new PayerCoverageSummary(null, null, null));

    public Task<PayerSummary?> FindAsync(Guid payerId, CancellationToken cancellationToken) => Task.FromResult<PayerSummary?>(null);

    public Task<IReadOnlyList<CorporatePayer>> ListCorporateAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CorporatePayer>>([]);

    public Task<PayerStanding?> StandingAsync(Guid patientId, Guid payerId, DateOnly day, CancellationToken cancellationToken) =>
        Task.FromResult<PayerStanding?>(null);
}

internal sealed class NullBillingStatusProvider : IBillingStatusProvider
{
    public Task<IReadOnlyDictionary<string, ChargeBillingState>> GetStatesAsync(string sourceModule, IReadOnlyCollection<string> sourceReferences, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, ChargeBillingState>>(sourceReferences.ToDictionary(r => r, _ => ChargeBillingState.NotFound));

    public Task<decimal> GetOutstandingAsync(Guid patientId, CancellationToken cancellationToken) => Task.FromResult(0m);

    public Task<PatientBillStanding> GetBillStandingAsync(Guid patientId, CancellationToken cancellationToken) => Task.FromResult(new PatientBillStanding(0m, false));

    public Task<DischargeClearance> GetDischargeClearanceAsync(Guid admissionId, CancellationToken cancellationToken) =>
        Task.FromResult(new DischargeClearance(true, 0m, null));

    public Task<IReadOnlyList<Guid>> GetStaysWithRefusedChargesAsync(IReadOnlyCollection<string> sourceModules, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Guid>>([]);

    public Task<IReadOnlyList<ChargedDevice>> GetDevicesAsync(Guid patientId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ChargedDevice>>([]);
}

internal sealed class NullReturnRefunds : IReturnRefunds
{
    public Task<IReadOnlyDictionary<string, ReturnRefundStanding>> StandingsAsync(
        string sourceModule, IReadOnlyCollection<string> sourceReferences, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, ReturnRefundStanding>>(new Dictionary<string, ReturnRefundStanding>());

    public Task<Result<ReturnRefundReceipt>> RefundInCashAsync(ReturnRefundRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<Result<ReturnRefundReceipt>>(Error.Rule("billing.unavailable", "Billing module is not installed."));
}
