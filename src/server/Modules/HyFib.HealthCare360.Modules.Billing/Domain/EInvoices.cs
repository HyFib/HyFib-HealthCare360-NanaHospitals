using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HyFib.HealthCare360.Modules.Billing.Domain;

public enum EInvoiceStatus
{
    Registered = 0,
    Cancelled,
}

/// <summary>Why an IRN was cancelled on the portal, with the portal's own codes.</summary>
public enum EInvoiceCancelReason
{
    Duplicate = 1,
    DataEntryMistake = 2,
    OrderCancelled = 3,
    Other = 4,
}

/// <summary>
/// The IRN the Invoice Registration Portal gave a B2B tax invoice or credit note (GST rule 48(4)), with its
/// acknowledgement and the signed QR code the document must print. One live IRN per document; an IRN is cancelled on the
/// portal within 24 hours of its generation, and after that only a credit note undoes the invoice.
/// </summary>
public sealed class EInvoice : AuditableEntity, IFacilityScoped
{
    public static readonly TimeSpan CancelWindow = TimeSpan.FromHours(24);

    public Guid FacilityId { get; set; }

    /// <summary>The <see cref="IEInvoiceSource.Source"/> the invoice comes from: <c>bill</c> or <c>pharmacy</c>.</summary>
    public string Source { get; set; } = string.Empty;

    public Guid SourceId { get; set; }
    public string DocumentNumber { get; set; } = string.Empty;
    public DateOnly DocumentDate { get; set; }
    public string BuyerGstin { get; set; } = string.Empty;
    public decimal InvoiceValue { get; set; }

    /// <summary>The invoice reference number: 64 hexadecimal characters.</summary>
    public string Irn { get; set; } = string.Empty;

    public string AckNo { get; set; } = string.Empty;

    /// <summary>When the portal generated the IRN (its <c>IrnDt</c>), from which the 24 hours to cancel it run.</summary>
    public DateTimeOffset AckDate { get; set; }

    /// <summary>The portal's signed QR code (a JWT), printed on the invoice as a QR code.</summary>
    public string SignedQrCode { get; set; } = string.Empty;

    public string RecordedByName { get; set; } = string.Empty;

    /// <summary>For a credit note: the invoice it reduces (its source and id), whose IRN is not cancelled while this one stands.</summary>
    public string? PrecedingSource { get; set; }

    public Guid? PrecedingId { get; set; }

    /// <summary>
    /// How the IRN came: <c>manual</c> (uploaded on the portal and recorded by hand) or the portal provider that answered
    /// HC360's request (<c>nic</c>, <c>gsp</c>, or <c>simulator</c>, whose IRNs are made up and swept on a live server).
    /// </summary>
    public string Provider { get; set; } = ManualProvider;

    /// <summary>The portal's signed invoice (a JWT) when HC360 asked for the IRN itself; null when recorded by hand.</summary>
    public string? SignedInvoice { get; set; }

    /// <summary>
    /// The invoice's e-way bill (goods only): generated from this IRN, or generated elsewhere and recorded by hand
    /// (<see cref="EwayBillEntries"/>); its date, and the last moment it is valid (null while only its Part-A is filled).
    /// </summary>
    public long? EwbNo { get; private set; }

    public DateTimeOffset? EwbDate { get; private set; }
    public DateTimeOffset? EwbValidTill { get; private set; }

    public const string ManualProvider = "manual";

    public EInvoiceStatus Status { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public EInvoiceCancelReason? CancelReason { get; private set; }
    public string? CancelRemark { get; private set; }

    /// <summary>Records the invoice's e-way bill: the one the portal generated from this IRN, or one recorded by hand.</summary>
    public Result RecordEwayBill(long number, DateTimeOffset date, DateTimeOffset? validTill)
    {
        if (Status != EInvoiceStatus.Registered)
        {
            return Error.Rule("einvoice.not_registered", "An e-way bill is generated only from a live IRN.");
        }

        if (EwbNo is not null)
        {
            return Error.Conflict("einvoice.ewaybill_exists", $"E-way bill {EwbNo} is already generated for this invoice.");
        }

        EwbNo = number;
        EwbDate = date;
        EwbValidTill = validTill;
        return Result.Success();
    }

    public bool CanCancel(DateTimeOffset now) => Status == EInvoiceStatus.Registered && now - AckDate <= CancelWindow;

    /// <summary>Records that the IRN was cancelled on the portal, which allows it only within 24 hours.</summary>
    public Result Cancel(EInvoiceCancelReason reason, string remark, DateTimeOffset now)
    {
        if (Status == EInvoiceStatus.Cancelled)
        {
            return AlreadyCancelled();
        }

        if (!CanCancel(now))
        {
            return CancelWindowCrossed();
        }

        return Cancelled(reason, remark, now);
    }

    /// <summary>
    /// Records a cancellation the portal confirmed when asked how it holds the IRN, its answer to the cancellation itself
    /// having been lost. The portal kept its own 24 hours, so it is recorded whenever HC360 learns of it, at the time the
    /// portal gives (<paramref name="cancelledAt"/>), or the time HC360 learned of it when the portal gives none.
    /// </summary>
    public Result RecordPortalCancellation(EInvoiceCancelReason reason, string remark, DateTimeOffset? cancelledAt, DateTimeOffset learnedAt) =>
        Status == EInvoiceStatus.Cancelled ? AlreadyCancelled() : Cancelled(reason, remark, cancelledAt ?? learnedAt);

    internal static Error CancelWindowCrossed() => Error.Rule("einvoice.cancel_window",
        "The portal cancels an IRN only within 24 hours of its generation. Issue a credit note against the invoice instead.");

    private static Error AlreadyCancelled() => Error.Rule("einvoice.cancelled", "This IRN is already cancelled.");

    private Result Cancelled(EInvoiceCancelReason reason, string remark, DateTimeOffset at)
    {
        Status = EInvoiceStatus.Cancelled;
        CancelledAt = at;
        CancelReason = reason;
        CancelRemark = remark.Trim();
        return Result.Success();
    }
}

/// <summary>What a cancellation the portal did not carry out left, once the portal is asked how it holds the IRN.</summary>
public enum IrnCancelOutcome
{
    /// <summary>The portal holds the IRN as cancelled: the cancellation was made (its answer lost, or made before) and is recorded.</summary>
    Cancelled,

    /// <summary>The portal did not answer the cancellation and holds the IRN as active: nothing was cancelled, and it is asked again.</summary>
    NotCancelled,

    /// <summary>The portal did not answer the cancellation, nor say how it holds the IRN: whether it was cancelled is not known.</summary>
    Unknown,

    /// <summary>The portal refused it as past the 24 hours, and holds the IRN as active: a credit note undoes the invoice.</summary>
    WindowCrossed,

    /// <summary>
    /// The portal refused it as past the 24 hours, and did not say how it holds the IRN (it refused that too, or its answer
    /// gave no status): whether it cancelled the IRN in time is not known, and asking again may not tell.
    /// </summary>
    WindowCrossedUnconfirmed,

    /// <summary>The portal refused it for another reason, and does not hold the IRN as cancelled: its refusal stands.</summary>
    Refused,
}

/// <summary>
/// A cancellation on the portal that failed is never taken at its word. Its answer may have been lost after the IRN was
/// cancelled, and asked again the portal refuses an IRN it no longer holds as active: either way, the IRN's details
/// (<see cref="IInvoiceRegistrationPortal.GetByIrnAsync"/>) say what happened.
/// </summary>
public static class IrnCancellations
{
    /// <summary>
    /// What <paramref name="failure"/> left, given the IRN's <paramref name="details"/> asked for afterwards. Past the 24 hours
    /// here the portal is not asked to cancel at all: <paramref name="failure"/> is then its 2270, known beforehand.
    /// </summary>
    public static IrnCancelOutcome After(IrpError failure, IrpResult<IrpIrn> details) => (failure.Code, details) switch
    {
        (_, { Value.IsCancelled: true }) => IrnCancelOutcome.Cancelled,
        (IrpError.CancelWindowCrossed, { Value.IsActive: true }) => IrnCancelOutcome.WindowCrossed,
        (IrpError.CancelWindowCrossed, { Error.Code: IrpError.Unreachable }) => IrnCancelOutcome.Unknown,
        (IrpError.CancelWindowCrossed, _) => IrnCancelOutcome.WindowCrossedUnconfirmed,
        (IrpError.Unreachable, { Value.IsActive: true }) => IrnCancelOutcome.NotCancelled,
        (IrpError.Unreachable, _) => IrnCancelOutcome.Unknown,
        _ => IrnCancelOutcome.Refused,
    };
}

/// <summary>What an e-way bill request the portal did not carry out left, once the portal is asked for the IRN's e-way bill.</summary>
public enum EwayBillOutcome
{
    /// <summary>
    /// The portal holds a live e-way bill for the IRN (its answer says <c>ACT</c>): it was generated (its answer lost, or
    /// asked for before) and is recorded.
    /// </summary>
    Generated,

    /// <summary>The portal holds the IRN's e-way bill as cancelled: there is no live one to record.</summary>
    Cancelled,

    /// <summary>The portal did not answer the request and holds no e-way bill for the IRN: none was generated, and it is asked again.</summary>
    NotGenerated,

    /// <summary>The portal says the IRN already has an e-way bill (4002), yet holds none for it when asked (4005): asking again does not settle it.</summary>
    NotFound,

    /// <summary>
    /// The portal did not answer the request, or said the IRN already has an e-way bill, and then could not be asked for it
    /// or gave it without saying it is live or cancelled: whether there is a live one, or which, is not known.
    /// </summary>
    Unknown,

    /// <summary>The portal refused the request for another reason, and holds no live e-way bill for the IRN: its refusal stands.</summary>
    Refused,
}

/// <summary>
/// An e-way bill request that failed is never taken at its word. Its answer may have been lost after the e-way bill was
/// generated, and asked again the portal refuses a second e-way bill for the IRN (4002): either way, the e-way bill the
/// portal holds for the IRN (<see cref="IInvoiceRegistrationPortal.GetEwayBillAsync"/>) says what happened. A live one
/// (<c>ACT</c>) is the IRN's e-way bill whatever the request's failure said, since the portal makes one per IRN; an
/// answer that does not say <c>ACT</c> or <c>CNL</c> confirms nothing.
/// </summary>
public static class EwayBillRequests
{
    /// <summary>What <paramref name="failure"/> left, given the IRN's e-way bill <paramref name="held"/> asked for afterwards.</summary>
    public static EwayBillOutcome After(IrpError failure, IrpResult<IrpEwayBill> held) => (failure.Code, held) switch
    {
        (_, { IsSuccess: true, Value.IsActive: true }) => EwayBillOutcome.Generated,

        // Unanswered, or refused as already generated: the portal may hold an e-way bill for the IRN.
        (IrpError.Unreachable or IrpError.EwayBillExists, { IsSuccess: true, Value.IsCancelled: true }) => EwayBillOutcome.Cancelled,
        (IrpError.Unreachable, { Error.Code: IrpError.EwayBillNotFound }) => EwayBillOutcome.NotGenerated,
        (IrpError.EwayBillExists, { Error.Code: IrpError.EwayBillNotFound }) => EwayBillOutcome.NotFound,
        (IrpError.Unreachable or IrpError.EwayBillExists, _) => EwayBillOutcome.Unknown,
        _ => EwayBillOutcome.Refused,
    };
}

/// <summary>The supplier on an e-invoice: the facility, from its master.</summary>
public sealed record EInvoiceSeller(string? Gstin, string LegalName, Address Address, string? Phone, string? Email);

/// <summary>
/// A bill's lines as its e-invoice lists them. The portal takes no negative quantity or amount, and a return on the bill
/// (ward stock sent back unused, say: a line with a negative quantity) is part of what the bill supplied, so each return is
/// netted into the line that charged what came back: the line of the charge it names (<c>Charge.ReturnOfChargeId</c>,
/// <paramref name="returnOf"/>), else a line of the same service at the same price, code and GST rate with enough left to
/// take it. A line that came back whole leaves the invoice. The lines still add up to the bill. A return no line of the bill
/// charged (its sale billed elsewhere) cannot be netted: that is the problem the portal would refuse the bill for.
/// </summary>
public static class BillEInvoiceLines
{
    public static (IReadOnlyList<EInvoiceItem> Items, string? Problem) Of(IReadOnlyList<BillLine> lines, IReadOnlyDictionary<Guid, Guid> returnOf)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(returnOf);
        var ordered = lines.OrderBy(l => l.SortOrder).ToList();
        var sales = ordered.Where(l => !IsReturn(l)).Select(l => new Netted(l)).ToList();
        var problems = new List<string>();
        foreach (var line in ordered.Where(IsReturn))
        {
            var named = returnOf.TryGetValue(line.ChargeId, out var sold) ? sales.FirstOrDefault(s => s.Line.ChargeId == sold) : null;
            if (named is not null && named.Line.UnitPrice != line.UnitPrice)
            {
                // Netted at another price, the line's quantity and amount would no longer agree on the portal.
                problems.Add($"{line.Description} came back at ₹{Money.FormatInr(line.UnitPrice)} a unit, but was charged at ₹{Money.FormatInr(named.Line.UnitPrice)}: credit it with a credit note.");
                continue;
            }

            var sale = named
                       ?? sales.FirstOrDefault(s => s.Line.ServiceItemId == line.ServiceItemId && s.Line.UnitPrice == line.UnitPrice
                                                    && s.Line.TaxRate == line.TaxRate && s.Line.SacCode == line.SacCode
                                                    && s.Quantity + line.Quantity >= 0m && s.Gross + line.GrossAmount >= 0m);
            if (sale is null)
            {
                problems.Add($"{line.Description} came back, and no line of this bill charged it: the portal takes no negative quantities or amounts. Credit it on the bill that charged it.");
                continue;
            }

            sale.Take(line);
        }

        foreach (var sale in sales.Where(s => s.Quantity < 0m || s.Gross < 0m || s.Taxable < 0m || s.Gross - s.Taxable < 0m))
        {
            problems.Add($"More of {sale.Line.Description} came back than this bill charged: the portal takes no negative quantities or amounts.");
        }

        foreach (var sale in sales.Where(s => s.Quantity == 0m && (s.Gross != 0m || s.Taxable != 0m || s.Tax != 0m)))
        {
            problems.Add($"All of {sale.Line.Description} came back, but ₹{Money.FormatInr(sale.Gross)} of it is still charged: the portal takes no amount without a quantity. Credit what is left with a credit note.");
        }

        var items = sales.Where(s => s.Quantity != 0m || s.Gross != 0m || s.Taxable != 0m || s.Tax != 0m).Select(s => s.Item()).ToList();
        return (items, problems.Count == 0 ? null : string.Join(" ", problems));
    }

    private static bool IsReturn(BillLine line) => line.Quantity < 0m || line.GrossAmount < 0m;

    /// <summary>A sale line with the returns netted into it so far.</summary>
    private sealed class Netted(BillLine line)
    {
        public BillLine Line { get; } = line;

        public decimal Quantity { get; private set; } = line.Quantity;

        public decimal Gross { get; private set; } = line.GrossAmount;

        public decimal Taxable { get; private set; } = line.TaxableAmount;

        public decimal Igst { get; private set; } = line.IgstAmount;

        public decimal Cgst { get; private set; } = line.CgstAmount;

        public decimal Sgst { get; private set; } = line.SgstAmount;

        public decimal Tax => Igst + Cgst + Sgst;

        public void Take(BillLine back)
        {
            Quantity += back.Quantity;
            Gross += back.GrossAmount;
            Taxable += back.TaxableAmount;
            Igst += back.IgstAmount;
            Cgst += back.CgstAmount;
            Sgst += back.SgstAmount;
        }

        public EInvoiceItem Item() => new(
            Line.Description, IsService: true, Line.SacCode, Quantity, Line.UnitPrice, Gross, Gross - Taxable, Taxable, Line.TaxRate, Igst, Cgst, Sgst,
            Taxable + Tax);
    }
}

/// <summary>
/// The e-invoice JSON in the portal's schema (INV-01, version 1.1) for a B2B tax invoice or a credit note against one
/// (<c>CRN</c>, naming the invoice in <c>RefDtls.PrecDocDtls</c>), and the checks the portal applies before it gives an
/// IRN, so a refusal is seen here with its reason instead of on the portal.
/// </summary>
public static partial class InvoiceRegistrationPayload
{
    /// <summary>The GST rates the portal accepts.</summary>
    public static readonly IReadOnlySet<decimal> Rates = new HashSet<decimal> { 0m, 0.1m, 0.25m, 1m, 1.5m, 3m, 5m, 6m, 7.5m, 12m, 18m, 28m, 40m };

    /// <summary>The payload, or the problems that stop the portal from registering it (and then no payload).</summary>
    public static (JsonObject? Payload, IReadOnlyList<string> Problems) Build(EInvoiceSeller seller, EInvoiceDocument document)
    {
        var problems = new List<string>();
        var noun = Noun(document);
        if (document.Problem is { } problem)
        {
            problems.Add(problem);
        }

        if (document.IsCancelled)
        {
            problems.Add($"The {noun} is cancelled.");
        }

        if (!DocumentNumber().IsMatch(document.Number))
        {
            problems.Add($"The portal takes {noun} numbers of up to 16 letters, digits, / and -, not starting with 0; {document.Number} is not one. Shorten the number format under Hospital setup.");
        }

        var note = document.Type is EInvoiceDocumentTypes.CreditNote or EInvoiceDocumentTypes.DebitNote;
        if (document.Type is not (EInvoiceDocumentTypes.Invoice or EInvoiceDocumentTypes.CreditNote or EInvoiceDocumentTypes.DebitNote))
        {
            problems.Add($"The portal does not take documents of type {document.Type} from HC360.");
        }
        else if (note && document.Preceding is null)
        {
            problems.Add($"A {noun} names the invoice it {(document.Type == EInvoiceDocumentTypes.CreditNote ? "reduces" : "raises")}.");
        }
        else if (note && !DocumentNumber().IsMatch(document.Preceding!.Number))
        {
            problems.Add($"The portal names the invoice a {noun} changes by a number of up to 16 letters, digits, / and -; {document.Preceding.Number} is not one.");
        }

        var sellerState = Gstin.StateCode(seller.Gstin);
        if (sellerState is null)
        {
            problems.Add("Enter the hospital's GSTIN under Hospital setup.");
        }

        var sellerLegalName = Required(seller.LegalName, 3, 100, "the hospital's legal name", problems);
        var sellerAddress = Required(seller.Address.Line1, 1, 100, "the first line of the hospital's address", problems);
        var sellerLocation = Required(seller.Address.City, 3, 50, "the hospital's city", problems);
        var sellerPin = Pin(seller.Address.PinCode, sellerState, "the hospital's", problems);

        var buyerState = Gstin.StateCode(document.Buyer.Gstin);
        if (buyerState is null)
        {
            problems.Add($"{document.Buyer.Gstin} is not a GSTIN.");
        }
        else if (Gstin.Normalize(document.Buyer.Gstin) == Gstin.Normalize(seller.Gstin))
        {
            problems.Add("The buyer's GSTIN is the hospital's own.");
        }

        var buyerLegalName = Required(document.Buyer.LegalName, 3, 100, "the buyer's legal name", problems);
        var buyerAddress = BuyerAddress.Parse(document.Buyer.Address);
        if (buyerAddress.Problem is { } addressProblem)
        {
            problems.Add(addressProblem);
        }

        var buyerPin = buyerAddress.Pin is null ? null : Pin(buyerAddress.Pin, buyerState, "the buyer's", problems);
        if (!Gstin.States.ContainsKey(document.PlaceOfSupply))
        {
            problems.Add($"{document.PlaceOfSupply} is not a GST state code for the place of supply.");
        }

        var interState = sellerState is not null && document.PlaceOfSupply != sellerState;
        if (document.Items.Count == 0)
        {
            problems.Add($"The {noun} has no lines.");
        }

        if (document.Items.Count > 1000)
        {
            problems.Add($"The portal takes at most 1000 lines on one {noun}.");
        }

        var items = new JsonArray();
        foreach (var (item, index) in document.Items.Select((item, index) => (item, index)))
        {
            problems.AddRange(Check(item, index + 1, interState));
            var line = new JsonObject
            {
                ["SlNo"] = (index + 1).ToString(CultureInfo.InvariantCulture),
                ["PrdDesc"] = Truncate(item.Description.Trim(), 300),
                ["IsServc"] = item.IsService ? "Y" : "N",
                ["HsnCd"] = item.HsnCode,
                ["Qty"] = Math.Round(item.Quantity, 3),
                ["UnitPrice"] = Math.Round(item.UnitPrice, 3),
                ["TotAmt"] = Money.Round(item.TotalAmount),
                ["Discount"] = Money.Round(item.Discount),
                ["AssAmt"] = Money.Round(item.AssessableValue),
                ["GstRt"] = item.GstRate,
                ["IgstAmt"] = Money.Round(item.Igst),
                ["CgstAmt"] = Money.Round(item.Cgst),
                ["SgstAmt"] = Money.Round(item.Sgst),
                ["TotItemVal"] = Money.Round(item.TotalItemValue),
            };
            if (!item.IsService)
            {
                // Goods need the unit quantity code; medicines are counted in numbers.
                line.Insert(6, "Unit", "NOS");
            }

            items.Add(line);
        }

        var total = document.Items.Sum(i => i.TotalItemValue) + document.RoundOff;
        if (Math.Abs(total - document.Total) > 0.01m)
        {
            problems.Add(string.Create(CultureInfo.InvariantCulture,
                $"The lines and the round-off come to {total:0.00}, not the {noun}'s {document.Total:0.00}."));
        }

        if (Math.Abs(document.RoundOff) >= 100m)
        {
            problems.Add("The portal takes a round-off of less than ₹100.");
        }

        if (problems.Count > 0)
        {
            return (null, problems);
        }

        var payload = new JsonObject
        {
            ["Version"] = "1.1",
            ["TranDtls"] = new JsonObject { ["TaxSch"] = "GST", ["SupTyp"] = "B2B", ["RegRev"] = "N", ["IgstOnIntra"] = "N" },
            ["DocDtls"] = new JsonObject { ["Typ"] = document.Type, ["No"] = document.Number, ["Dt"] = Date(document.Date) },
            ["SellerDtls"] = Party(Gstin.Normalize(seller.Gstin)!, sellerLegalName!, null, sellerAddress!, seller.Address.Line2, sellerLocation!,
                sellerPin!.Value, sellerState!, seller.Phone, seller.Email),
            ["BuyerDtls"] = Party(Gstin.Normalize(document.Buyer.Gstin)!, buyerLegalName!, document.PlaceOfSupply, buyerAddress.Line!, null,
                buyerAddress.Location!, buyerPin!.Value, buyerState!, document.Buyer.Phone, document.Buyer.Email),
            ["ItemList"] = items,
            ["ValDtls"] = new JsonObject
            {
                ["AssVal"] = Money.Round(document.Items.Sum(i => i.AssessableValue)),
                ["CgstVal"] = Money.Round(document.Items.Sum(i => i.Cgst)),
                ["SgstVal"] = Money.Round(document.Items.Sum(i => i.Sgst)),
                ["IgstVal"] = Money.Round(document.Items.Sum(i => i.Igst)),
                ["Discount"] = 0m,
                ["RndOffAmt"] = Money.Round(document.RoundOff),
                ["TotInvVal"] = Money.Round(document.Total),
            },
        };
        if (document.Preceding is { } preceding)
        {
            payload["RefDtls"] = new JsonObject
            {
                ["PrecDocDtls"] = new JsonArray(new JsonObject { ["InvNo"] = preceding.Number, ["InvDt"] = Date(preceding.Date) }),
            };
        }

        return (payload, []);
    }

    /// <summary>What the document is called in a problem: an invoice or a credit note.</summary>
    public static string Noun(EInvoiceDocument document) => document.Type switch
    {
        EInvoiceDocumentTypes.CreditNote => "credit note",
        EInvoiceDocumentTypes.DebitNote => "debit note",
        _ => "invoice",
    };

    /// <summary>The portal's date: dd/MM/yyyy.</summary>
    public static string Date(DateOnly date) => date.ToString("dd'/'MM'/'yyyy", CultureInfo.InvariantCulture);

    /// <summary>The HSN or SAC code of the line with the largest taxable value, as the signed QR code names it.</summary>
    public static string? MainHsnCode(EInvoiceDocument document) =>
        document.Items.OrderByDescending(i => i.AssessableValue).FirstOrDefault()?.HsnCode;

    private static IEnumerable<string> Check(EInvoiceItem item, int line, bool interState)
    {
        var name = $"Line {line} ({Truncate(item.Description, 40)})";
        if (item.Description.Trim().Length < 3)
        {
            yield return $"{name}: the portal needs a description of at least 3 characters.";
        }

        if (item.HsnCode is not { } hsn || !HsnCode().IsMatch(hsn))
        {
            yield return item.IsService
                ? $"{name}: enter the service's 6-digit SAC code in the service master."
                : $"{name}: enter the item's HSN code (4, 6 or 8 digits) in the item master.";
        }
        else if (item.IsService != hsn.StartsWith("99", StringComparison.Ordinal))
        {
            yield return item.IsService
                ? $"{name}: {hsn} is an HSN code for goods; a service's SAC code starts with 99."
                : $"{name}: {hsn} is a SAC code for services; an item's HSN code does not start with 99.";
        }

        if (item.Quantity < 0 || item.TotalAmount < 0 || item.Discount < 0 || item.AssessableValue < 0)
        {
            yield return $"{name}: the portal takes no negative quantities or amounts; a return goes on a credit note.";
        }

        if (!Rates.Contains(item.GstRate))
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"{name}: the portal does not take a GST rate of {item.GstRate}%.");
        }

        if (Math.Abs(item.TotalAmount - item.Discount - item.AssessableValue) > 0.01m)
        {
            yield return $"{name}: the amount less the discount is not the taxable value.";
        }

        var tax = item.Igst + item.Cgst + item.Sgst;
        if (Math.Abs(item.AssessableValue + tax - item.TotalItemValue) > 0.01m)
        {
            yield return $"{name}: the taxable value and the GST do not add up to the line's value.";
        }

        if (Math.Abs(item.AssessableValue * item.GstRate / 100m - tax) > 1m)
        {
            yield return $"{name}: the GST is not the rate on the taxable value.";
        }

        // CGST and SGST are halves of the tax; when it has an odd paisa, SGST takes it (Money.SplitGst).
        if (interState ? item.Cgst != 0 || item.Sgst != 0 : item.Igst != 0 || Math.Abs(item.Cgst - item.Sgst) > 0.01m)
        {
            yield return interState
                ? $"{name}: a supply to another state carries IGST, not CGST and SGST."
                : $"{name}: a supply within the state carries CGST and SGST in equal halves, not IGST.";
        }
    }

    /// <summary>A supplier's or buyer's details; <paramref name="placeOfSupply"/> is the buyer's alone.</summary>
    private static JsonObject Party(
        string gstin, string legalName, string? placeOfSupply, string address, string? address2, string location, int pin, string state, string? phone,
        string? email)
    {
        var party = new JsonObject { ["Gstin"] = gstin, ["LglNm"] = legalName };
        if (placeOfSupply is not null)
        {
            party["Pos"] = placeOfSupply;
        }

        party["Addr1"] = address;
        if (!string.IsNullOrWhiteSpace(address2))
        {
            party["Addr2"] = Truncate(address2.Trim(), 100);
        }

        party["Loc"] = location;
        party["Pin"] = pin;
        party["Stcd"] = state;

        var digits = phone is null ? string.Empty : new string(phone.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length is >= 6 and <= 12)
        {
            party["Ph"] = digits;
        }

        if (email?.Trim() is { Length: >= 6 and <= 100 } mail)
        {
            party["Em"] = mail;
        }

        return party;
    }

    private static string? Required(string? value, int min, int max, string what, List<string> problems)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length < min)
        {
            problems.Add($"Enter {what}{(min > 1 ? $" (at least {min} characters)" : string.Empty)}.");
            return null;
        }

        return Truncate(text, max);
    }

    private static int? Pin(string? value, string? state, string whose, List<string> problems)
    {
        var text = value?.Trim();
        if (text is null || !PinCode().IsMatch(text))
        {
            problems.Add($"Enter {whose} 6-digit PIN code.");
            return null;
        }

        if (state is not null && !PinZones.Fits(state, text))
        {
            problems.Add($"PIN code {text} is not in {Gstin.States.GetValueOrDefault(state, state)}, the state of {whose} GSTIN.");
        }

        return int.Parse(text, CultureInfo.InvariantCulture);
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    [GeneratedRegex("^[A-Z1-9][A-Z0-9/-]{0,15}$")]
    private static partial Regex DocumentNumber();

    [GeneratedRegex("^([0-9]{4}|[0-9]{6}|[0-9]{8})$")]
    private static partial Regex HsnCode();

    [GeneratedRegex("^[1-9][0-9]{5}$")]
    private static partial Regex PinCode();
}

/// <summary>
/// The postal circles (the first two digits of the PIN code) of each state, which the portal checks against the GSTIN's
/// state. Kept generous where circles share prefixes (Uttarakhand within Uttar Pradesh's, Goa within Maharashtra's,
/// Puducherry's districts inside Tamil Nadu, Kerala and Andhra Pradesh); a state not listed fits any PIN code.
/// </summary>
public static class PinZones
{
    private static readonly IReadOnlyDictionary<string, string[]> Circles = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["01"] = ["18", "19"],
        ["02"] = ["17"],
        ["03"] = ["14", "15", "16"],
        ["04"] = ["16"],
        ["05"] = ["24", "25", "26"],
        ["06"] = ["12", "13"],
        ["07"] = ["11"],
        ["08"] = ["30", "31", "32", "33", "34"],
        ["09"] = ["20", "21", "22", "23", "24", "25", "26", "27", "28"],
        ["10"] = ["80", "81", "82", "83", "84", "85"],
        ["11"] = ["73"],
        ["12"] = ["79"],
        ["13"] = ["79"],
        ["14"] = ["79"],
        ["15"] = ["79"],
        ["16"] = ["79"],
        ["17"] = ["79"],
        ["18"] = ["78"],
        ["19"] = ["70", "71", "72", "73", "74"],
        ["20"] = ["81", "82", "83"],
        ["21"] = ["75", "76", "77"],
        ["22"] = ["49"],
        ["23"] = ["45", "46", "47", "48"],
        ["24"] = ["36", "37", "38", "39"],
        ["26"] = ["36", "39"],
        ["27"] = ["40", "41", "42", "43", "44"],
        ["29"] = ["56", "57", "58", "59"],
        ["30"] = ["40"],
        ["31"] = ["68"],
        ["32"] = ["67", "68", "69"],
        ["33"] = ["60", "61", "62", "63", "64"],
        ["34"] = ["53", "60", "67"],
        ["35"] = ["74"],
        ["36"] = ["50"],
        ["37"] = ["50", "51", "52", "53"],
        ["38"] = ["19"],
    };

    /// <summary>Whether <paramref name="pin"/> can be in <paramref name="state"/>.</summary>
    public static bool Fits(string state, string pin) => !Circles.TryGetValue(state, out var circles) || circles.Contains(pin[..2]);
}

/// <summary>
/// A buyer's address as the payer master and the pharmacy keep it, free text, split into what the e-invoice names: the
/// address line, the place (the part just before the PIN code) and the PIN code.
/// </summary>
public static partial class BuyerAddress
{
    public sealed record Parts(string? Line, string? Location, string? Pin, string? Problem);

    public static Parts Parse(string? address)
    {
        var text = address?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return new Parts(null, null, null, "Enter the buyer's address, with its PIN code.");
        }

        var pins = PinCode().Matches(text);
        if (pins.Count == 0)
        {
            return new Parts(null, null, null, "The buyer's address needs its 6-digit PIN code.");
        }

        var pin = pins[^1].Value;
        var rest = text.Remove(pins[^1].Index, pin.Length);
        var segments = Separators().Split(rest)
            .Select(s => s.Trim(' ', '-', '.'))
            .Where(s => s.Length > 0 && !Gstin.States.Values.Contains(s, StringComparer.OrdinalIgnoreCase) && !s.Equals("India", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (segments.Count == 0)
        {
            return new Parts(null, null, pin, "The buyer's address needs the street and the place, before the PIN code.");
        }

        var location = segments[^1];
        var line = segments.Count > 1 ? string.Join(", ", segments[..^1]) : segments[0];
        if (location.Length < 3)
        {
            return new Parts(line, null, pin, "The buyer's address needs the place (at least 3 letters) before the PIN code.");
        }

        return new Parts(line.Length <= 100 ? line : line[..100], location.Length <= 50 ? location : location[..50], pin, null);
    }

    [GeneratedRegex(@"(?<!\d)[1-9]\d{5}(?!\d)")]
    private static partial Regex PinCode();

    [GeneratedRegex(@"[,\n\r;]+")]
    private static partial Regex Separators();
}

/// <summary>
/// The portal's signed QR code: a JWT whose payload's <c>data</c> names the invoice. Read here to make sure the IRN being
/// recorded is this invoice's; the signature is the portal's, and is checked by whoever scans the printed code with the
/// portal's app.
/// </summary>
public static partial class SignedQrCode
{
    public sealed record Contents(
        string SellerGstin,
        string BuyerGstin,
        string DocNo,
        string DocTyp,
        string DocDt,
        decimal TotInvVal,
        int ItemCnt,
        string? MainHsnCode,
        string Irn,
        DateTimeOffset IrnDt);

    private static readonly TimeSpan India = TimeSpan.FromHours(5.5);

    public static Result<Contents> Read(string? jwt)
    {
        var parts = jwt?.Trim().Split('.');
        if (parts is not { Length: 3 })
        {
            return Error.Field("signedQrCode", "Paste the signed QR code exactly as the portal gave it (three parts separated by dots).");
        }

        try
        {
            using var outer = JsonDocument.Parse(Base64Url(parts[1]));
            var data = outer.RootElement.TryGetProperty("data", out var inner) && inner.ValueKind == JsonValueKind.String
                ? inner.GetString()!
                : outer.RootElement.GetRawText();
            using var fields = JsonDocument.Parse(data);
            var root = fields.RootElement;
            var irn = Text(root, "Irn");
            if (!IrnPattern().IsMatch(irn))
            {
                return Error.Field("signedQrCode", "The signed QR code does not hold a 64-character IRN.");
            }

            if (!DateTime.TryParseExact(Text(root, "IrnDt"), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var irnDate))
            {
                return Error.Field("signedQrCode", "The signed QR code does not hold the IRN's date.");
            }

            return new Contents(
                Text(root, "SellerGstin"), Text(root, "BuyerGstin"), Text(root, "DocNo"), Text(root, "DocTyp"), Text(root, "DocDt"),
                root.TryGetProperty("TotInvVal", out var total) && total.TryGetDecimal(out var value) ? value : -1m,
                root.TryGetProperty("ItemCnt", out var count) && count.TryGetInt32(out var items) ? items : -1,
                root.TryGetProperty("MainHsnCode", out var hsn) ? hsn.ToString() : null,
                irn.ToLowerInvariant(),
                new DateTimeOffset(irnDate, India));
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException)
        {
            return Error.Field("signedQrCode", "The signed QR code cannot be read. Paste it exactly as the portal gave it.");
        }
    }

    /// <summary>What in the code does not match the document; empty when it is this document's.</summary>
    public static IReadOnlyList<string> Mismatches(Contents qr, EInvoiceDocument document, string? sellerGstin)
    {
        var problems = new List<string>();
        var noun = InvoiceRegistrationPayload.Noun(document);
        void Check(bool same, string what, string found, string expected)
        {
            if (!same)
            {
                problems.Add($"The code's {what} is {found}, the {noun}'s {expected}.");
            }
        }

        Check(string.Equals(qr.SellerGstin, Gstin.Normalize(sellerGstin), StringComparison.OrdinalIgnoreCase), "supplier GSTIN", qr.SellerGstin, sellerGstin ?? "none");
        Check(string.Equals(qr.BuyerGstin, Gstin.Normalize(document.Buyer.Gstin), StringComparison.OrdinalIgnoreCase), "buyer GSTIN", qr.BuyerGstin, document.Buyer.Gstin);
        Check(string.Equals(qr.DocNo, document.Number, StringComparison.OrdinalIgnoreCase), $"{noun} number", qr.DocNo, document.Number);
        Check(qr.DocTyp == document.Type, "document type", qr.DocTyp, document.Type);
        Check(qr.DocDt == InvoiceRegistrationPayload.Date(document.Date), $"{noun} date", qr.DocDt, InvoiceRegistrationPayload.Date(document.Date));
        Check(Math.Abs(qr.TotInvVal - document.Total) <= 0.01m, $"{noun} value",
            qr.TotInvVal.ToString("0.00", CultureInfo.InvariantCulture), document.Total.ToString("0.00", CultureInfo.InvariantCulture));
        Check(qr.ItemCnt == document.Items.Count, "number of lines",
            qr.ItemCnt.ToString(CultureInfo.InvariantCulture), document.Items.Count.ToString(CultureInfo.InvariantCulture));
        return problems;
    }

    private static string Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;

    private static string Base64Url(string part)
    {
        var padded = part.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - (padded.Length % 4)) % 4);
        return Encoding.UTF8.GetString(Convert.FromBase64String(padded));
    }

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex IrnPattern();
}
