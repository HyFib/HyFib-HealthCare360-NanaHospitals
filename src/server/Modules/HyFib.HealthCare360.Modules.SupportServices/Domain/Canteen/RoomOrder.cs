using System.Globalization;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;

namespace HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;

/// <summary>
/// A bed's food-ordering QR code (CAN-05). Its token is printed on a card at the bed: whoever scans it orders from the
/// canteen menu for the patient in that bed, or for themselves as the patient's attendant, and what is delivered is charged
/// to the patient's stay. The token names the bed, never a person: an order goes to whoever is admitted in the bed when it
/// is placed, and a bed with nobody in it takes no orders. One code per bed: a new token (<see cref="Rotate"/>) retires the
/// printed card, and a code taken out of use takes no orders until it is put back.
/// </summary>
public sealed class RoomOrderPoint : AuditableEntity, IFacilityScoped
{
    /// <summary>16 random bytes, base64url: 22 characters, which keeps the QR code small enough to scan from a bedside card.</summary>
    public const int TokenBytes = 16;

    public const int TokenMaxLength = 64;

    public Guid FacilityId { get; set; }
    public Guid BedId { get; set; }

    /// <summary>
    /// Kept as it is, not hashed: the card is reprinted from it. It is a capability to order to the bed, not a secret about
    /// anyone, and orders are charged only once delivered to the bed (<see cref="RoomOrder.Deliver"/>).
    /// </summary>
    public string Token { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    /// <summary>When the token on the printed card was made: a rotation makes a new one.</summary>
    public DateTimeOffset IssuedAt { get; set; }

    public static RoomOrderPoint For(Guid facilityId, Guid bedId, DateTimeOffset now) =>
        new() { FacilityId = facilityId, BedId = bedId, Token = SecretTokens.NewOpaqueToken(TokenBytes), IssuedAt = now };

    /// <summary>A new token: the card printed with the old one no longer opens the menu, so print the new one.</summary>
    public void Rotate(DateTimeOffset now)
    {
        Token = SecretTokens.NewOpaqueToken(TokenBytes);
        IssuedAt = now;
    }

    /// <summary>The shape of a token, checked before any lookup: 16 to 64 URL-safe characters.</summary>
    public static bool IsWellFormed(string? token) =>
        token is { Length: >= 16 and <= TokenMaxLength } && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

public enum RoomOrderStatus
{
    /// <summary>Sent from the room; the orderer may still cancel it.</summary>
    Placed = 0,

    /// <summary>The kitchen has taken it on.</summary>
    Accepted,

    /// <summary>On its way to the bed.</summary>
    OnTheWay,

    /// <summary>Handed over at the bed, and charged to the stay.</summary>
    Delivered,

    Cancelled,
}

/// <summary>Who the food is for: the patient, or the attendant staying with them.</summary>
public enum RoomOrderFor
{
    Patient = 0,
    Attendant,
}

public enum RoomOrderCancellation
{
    /// <summary>Cancelled from the room before the kitchen took it on.</summary>
    Orderer = 0,

    /// <summary>The kitchen could not make it (an item ran out, the kitchen is closed).</summary>
    Kitchen,

    /// <summary>Taken to the bed and not accepted there: nobody at the bed ordered it, or it was not wanted. Nothing is charged.</summary>
    NotAccepted,

    /// <summary>The stay ended (discharge, a cancelled admission) before it was delivered.</summary>
    StayEnded,
}

/// <summary>
/// Food ordered from a bed's QR code (CAN-05). It is the patient's stay's: charged to the stay's in-patient bill when it is
/// handed over at the bed, a charge per line through Billing, and never before, so food refused at the bed, or never made,
/// costs nothing. The lines keep the menu as it was when the order was placed (name, price, GST), which is what is charged.
/// </summary>
public sealed class RoomOrder : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public Guid PointId { get; set; }

    /// <summary>The bed the order was placed from. The kitchen takes it to the bed the patient is in now, which a transfer changes.</summary>
    public Guid BedId { get; set; }

    public Guid AdmissionId { get; set; }
    public Guid PatientId { get; set; }
    public RoomOrderFor For { get; set; }

    /// <summary>What the orderer asked for ("less spicy", "no sugar in the tea").</summary>
    public string? Notes { get; set; }

    public RoomOrderStatus Status { get; set; }
    public DateTimeOffset PlacedAt { get; set; }

    /// <summary>The hospital day (India time) the order was placed on: the day its amount counts against the daily limit.</summary>
    public DateOnly BusinessDate { get; set; }

    public DateTimeOffset? AcceptedAt { get; set; }
    public DateTimeOffset? DispatchedAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public string? DeliveredByName { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public RoomOrderCancellation? CancelledAs { get; set; }
    public string? CancelReason { get; set; }
    public string? CancelledByName { get; set; }

    /// <summary>What the menu's prices make it, GST included: what the orderer was shown.</summary>
    public decimal Amount { get; set; }

    /// <summary>What was charged to the stay once it was delivered (at most <see cref="Amount"/>, <see cref="RoomOrderPricing"/>).</summary>
    public decimal? ChargedAmount { get; set; }

    public List<RoomOrderLine> Lines { get; set; } = [];

    public bool IsOpen => Status is RoomOrderStatus.Placed or RoomOrderStatus.Accepted or RoomOrderStatus.OnTheWay;

    /// <summary>The orderer may cancel it only until the kitchen takes it on.</summary>
    public bool CanCancelFromRoom => Status == RoomOrderStatus.Placed;

    public Result Accept(DateTimeOffset now)
    {
        if (Status != RoomOrderStatus.Placed)
        {
            return NotOpen("accepted");
        }

        Status = RoomOrderStatus.Accepted;
        AcceptedAt = now;
        return Result.Success();
    }

    /// <summary>On its way to the bed; an order sent straight out is accepted by it too.</summary>
    public Result Dispatch(DateTimeOffset now)
    {
        if (Status is not (RoomOrderStatus.Placed or RoomOrderStatus.Accepted))
        {
            return NotOpen("sent out");
        }

        AcceptedAt ??= now;
        Status = RoomOrderStatus.OnTheWay;
        DispatchedAt = now;
        return Result.Success();
    }

    /// <summary>
    /// Handed over at the bed. The caller charges each line to the stay in the same unit of work (<see cref="RoomOrderLine.Charged"/>),
    /// so the order is delivered and charged together, or neither.
    /// </summary>
    public Result Deliver(string? deliveredBy, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            return NotOpen("delivered");
        }

        AcceptedAt ??= now;
        DispatchedAt ??= now;
        Status = RoomOrderStatus.Delivered;
        DeliveredAt = now;
        DeliveredByName = deliveredBy;
        ChargedAmount = Lines.Sum(l => l.ChargedAmount ?? 0m);
        return Result.Success();
    }

    /// <summary>
    /// Cancelled from the bed it was ordered from, which the orderer may do until the kitchen takes it on. An order the
    /// canteen has cancelled already stays as it is. The refusal is worded for the orderer: the portal shows it.
    /// </summary>
    public Result CancelFromRoom(DateTimeOffset now)
    {
        if (Status == RoomOrderStatus.Cancelled)
        {
            return Result.Success();
        }

        if (!CanCancelFromRoom)
        {
            return RoomOrderRules.TakenOn;
        }

        Cancelled(RoomOrderCancellation.Orderer, "Cancelled from the room.", null, now);
        return Result.Success();
    }

    /// <summary>
    /// Cancelled by the canteen before it was delivered, not accepted at the bed, or ended with the stay: nothing was charged,
    /// so nothing is given back. The orderer cancels with <see cref="CancelFromRoom"/>.
    /// </summary>
    public Result Cancel(RoomOrderCancellation how, string reason, string? cancelledBy, DateTimeOffset now)
    {
        if (how == RoomOrderCancellation.Orderer)
        {
            throw new ArgumentOutOfRangeException(nameof(how), how, "The orderer cancels from the room (CancelFromRoom).");
        }

        if (!IsOpen)
        {
            return NotOpen("cancelled");
        }

        if (how == RoomOrderCancellation.NotAccepted && Status == RoomOrderStatus.Placed)
        {
            return Error.Rule("roomorder.not_sent", "This order has not gone out yet: cancel it as the kitchen's instead.");
        }

        Cancelled(how, reason, cancelledBy, now);
        return Result.Success();
    }

    private void Cancelled(RoomOrderCancellation how, string reason, string? cancelledBy, DateTimeOffset now)
    {
        Status = RoomOrderStatus.Cancelled;
        CancelledAt = now;
        CancelledAs = how;
        CancelReason = reason.Trim();
        CancelledByName = cancelledBy;
    }

    private Error NotOpen(string what) => Status switch
    {
        RoomOrderStatus.Delivered => Error.Rule("roomorder.delivered", $"Order {OrderNumber} was delivered already, so it can't be {what} now."),
        RoomOrderStatus.Cancelled => Error.Rule("roomorder.cancelled", $"Order {OrderNumber} was cancelled, so it can't be {what} now."),
        _ => Error.Rule("roomorder.moved_on", $"Order {OrderNumber} has moved on already, so it can't be {what} now. Refresh the list."),
    };
}

/// <summary>
/// A line of a <see cref="RoomOrder"/>: the menu item as it was when the order was placed, and its charge once delivered.
/// Audited with its order, so the trail shows what was ordered and what each line was charged.
/// </summary>
[AuditedWithParent]
public sealed class RoomOrderLine : Entity
{
    public Guid RoomOrderId { get; set; }
    public Guid MenuItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public int Quantity { get; set; }

    /// <summary>The menu price of one, as the menu has it (with or without GST, <see cref="PriceIncludesGst"/>).</summary>
    public decimal UnitPrice { get; set; }

    public decimal GstRate { get; set; }
    public bool PriceIncludesGst { get; set; }
    public string? HsnSac { get; set; }

    /// <summary>The line's amount, GST included, worked out as a canteen bill works it out (<see cref="CanteenBillCalculator.CalculateLine"/>).</summary>
    public decimal Amount { get; set; }

    /// <summary>The stay's charge for the line, once delivered.</summary>
    public Guid? ChargeId { get; set; }

    public decimal? ChargedAmount { get; set; }

    public void Charged(Guid chargeId, decimal amount)
    {
        ChargeId = chargeId;
        ChargedAmount = amount;
    }
}

/// <summary>
/// The limits on ordering from a room, which keep a QR code from being used to run up a stay's bill: a few orders on their
/// way at once, a few lines of a few of each, and a daily amount per stay the hospital sets.
/// </summary>
public static class RoomOrderRules
{
    /// <summary>Orders not yet delivered or cancelled that one bed may have at once.</summary>
    public const int MaxOpenOrders = 3;

    public const int MaxLines = 20;
    public const int MaxQuantity = 20;
    public const int NotesMaxLength = 200;
    public const int ReasonMaxLength = 300;

    /// <summary>The orderer's cancel, once the kitchen has taken the order on (or as it does).</summary>
    public static Error TakenOn => Error.Rule("roomorder.taken_on",
        "The kitchen has already taken this order on, so it can't be cancelled here. Please tell the canteen staff.");

    /// <summary>
    /// A diet that keeps the patient from food by mouth: nil by mouth (before an operation, say) or tube feeds. Food is
    /// neither ordered for the patient from the room on it nor handed over to them; the attendant can still order.
    /// </summary>
    public static bool KeepsFromFood(DietCategory category) => category is DietCategory.NilByMouth or DietCategory.Enteral;

    /// <summary>
    /// Facility setting (decimal): the most a stay's room orders may come to in a hospital day, GST included; 0 removes the
    /// limit. Default ₹2,000.
    /// </summary>
    public const string DailyLimitSetting = "supportservices.roomOrders.dailyLimit";

    public const decimal DefaultDailyLimit = 2000m;

    /// <summary>The setting as read: 0 or less removes the limit (null).</summary>
    public static decimal? DailyLimit(decimal? setting) => (setting ?? DefaultDailyLimit) is var limit && limit > 0m ? limit : null;

    /// <summary>Whether a new order of <paramref name="amount"/> keeps the stay's day within <paramref name="limit"/>.</summary>
    public static Result WithinDailyLimit(decimal orderedToday, decimal amount, decimal? limit) =>
        limit is { } most && orderedToday + amount > most
            ? Error.Rule("roomorder.daily_limit",
                $"This order would take today's room orders past ₹{Money.FormatInr(most)}, the most the hospital allows in a day. Please ask at the nurses' station, or order at the canteen counter.")
            : Result.Success();

    /// <summary>The source module of a room order line's charge; its reference is "{orderId}:{lineId}".</summary>
    public const string ChargeSource = "supportservices.roomorder";

    public static string ChargeReference(Guid orderId, Guid lineId) => $"{orderId}:{lineId}";

    /// <summary>
    /// The service a line at <paramref name="gstRate"/> is charged under: one per GST rate (FOOD-ROOM-5), as Billing takes a
    /// charge's GST rate from its service. SupportServicesSeeder seeds one for each rate a menu item may have.
    /// </summary>
    public static string ServiceCode(decimal gstRate) => "FOOD-ROOM-" + gstRate.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The name the service of a GST rate is seeded with: "Food ordered to the room (GST 5%)".</summary>
    public static string ServiceName(decimal gstRate) => $"Food ordered to the room (GST {gstRate.ToString("0.##", CultureInfo.InvariantCulture)}%)";

    /// <summary>The GST rates a menu item may have (SaveMenuItemValidator), so the room-order services seeded.</summary>
    public static IReadOnlyList<decimal> GstRates { get; } = [0m, 5m, 12m, 18m, 28m];

    /// <summary>"Masala dosa × 2 (room order NHRO26000123)", the line as the in-patient bill prints it.</summary>
    public static string ChargeDescription(RoomOrderLine line, string orderNumber) =>
        $"{line.ItemName} × {line.Quantity} (room order {orderNumber})";
}

/// <summary>
/// How a room order line is charged to the stay so the patient pays what the menu said. Billing adds GST on top of a
/// charge's price (taxable × rate, to the paisa), while canteen prices usually include it. A line is charged as one unit
/// at its taxable value: for a price with GST added, the menu's own (quantity × price); for one that includes it, the price
/// with the GST taken out (amount × 100 ÷ (100 + rate)), a paisa lower when Billing's GST on it would come to more than
/// the menu's amount. So the charge never comes to more than the menu's amount, and is the same in all but a few cases,
/// which it is short of by a paisa.
/// </summary>
public static class RoomOrderPricing
{
    /// <summary>The line's amount as the menu works it out, GST included (a canteen bill's line total).</summary>
    public static decimal MenuAmount(int quantity, decimal unitPrice, decimal gstRate, bool priceIncludesGst) =>
        CanteenBillCalculator.CalculateLine(new BillLineInput(Guid.Empty, string.Empty, quantity, unitPrice, gstRate, priceIncludesGst, string.Empty)).LineTotal;

    /// <summary>The price the line is charged at, as one unit, before Billing adds GST at <paramref name="gstRate"/>.</summary>
    public static decimal ChargePrice(int quantity, decimal unitPrice, decimal gstRate, bool priceIncludesGst)
    {
        var line = CanteenBillCalculator.CalculateLine(new BillLineInput(Guid.Empty, string.Empty, quantity, unitPrice, gstRate, priceIncludesGst, string.Empty));
        var taxable = line.TaxableAmount;
        while (taxable > 0m && Charged(taxable, gstRate) > line.LineTotal)
        {
            taxable -= 0.01m;
        }

        return taxable;
    }

    /// <summary>What Billing charges for a unit at <paramref name="price"/> with GST at <paramref name="gstRate"/> added (ChargeAmounts).</summary>
    public static decimal Charged(decimal price, decimal gstRate) => price + (gstRate > 0m ? Money.PercentOf(price, gstRate) : 0m);
}
