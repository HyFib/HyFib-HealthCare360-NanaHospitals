using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;

namespace HyFib.HealthCare360.Modules.SupportServices.Features.Canteen;

// ---------------------------------------------------------------- the room's menu (public, from the QR code)

/// <summary>Why a room's menu takes no orders now: <c>noPatient</c>, nobody is admitted in the bed.</summary>
public static class RoomMenuClosed
{
    public const string NoPatient = "noPatient";
}

/// <summary>
/// The menu a bed's QR code opens (CAN-05): the hospital, where the bed is, and what can be ordered. Nothing about the
/// patient: whoever holds the card sees only the bed.
/// </summary>
/// <param name="Closed">Why no order can be placed now (<see cref="RoomMenuClosed"/>); null while ordering is open.</param>
/// <param name="DailyLimit">The most a stay's room orders may come to in a day, GST included; null for no limit.</param>
public sealed record PublicRoomMenuDto(
    string Hospital,
    string Ward,
    string? Room,
    string Bed,
    string? Closed,
    decimal? DailyLimit,
    int MaxLines,
    int MaxQuantity,
    IReadOnlyList<PublicMenuItemDto> Items);

/// <param name="Price">The menu price of one, with or without GST as <paramref name="PriceIncludesGst"/> says.</param>
/// <param name="SoldOut">A packaged item the canteen has run out of.</param>
public sealed record PublicMenuItemDto(
    Guid Id,
    string Name,
    MenuCategory Category,
    decimal Price,
    decimal GstRate,
    bool PriceIncludesGst,
    bool IsVeg,
    string? Description,
    bool SoldOut);

public sealed record RoomOrderLineRequest(Guid MenuItemId, int Quantity);

/// <param name="For">Who the food is for: the patient, or the attendant staying with them.</param>
public sealed record PlaceRoomOrderRequest(RoomOrderFor For, IReadOnlyList<RoomOrderLineRequest> Lines, string? Notes);

/// <summary>An order as the room sees it: what was ordered and where it has got to. Nothing about the patient.</summary>
/// <param name="CanCancel">The orderer may still cancel it: the kitchen has not taken it on yet.</param>
public sealed record PublicRoomOrderDto(
    Guid Id,
    string OrderNumber,
    RoomOrderStatus Status,
    RoomOrderFor For,
    DateTimeOffset PlacedAt,
    DateTimeOffset? DeliveredAt,
    RoomOrderCancellation? CancelledAs,
    string? Notes,
    decimal Amount,
    decimal? ChargedAmount,
    bool CanCancel,
    IReadOnlyList<PublicRoomOrderLineDto> Lines);

public sealed record PublicRoomOrderLineDto(string Name, int Quantity, decimal Amount);

// ---------------------------------------------------------------- the QR codes (administrators)

/// <summary>The beds and their food-ordering QR codes.</summary>
/// <param name="PortalReady">
/// Whether the patient portal's address is set (Administration, Settings, <c>portal.baseUrl</c>): without it a code has no
/// address to print.
/// </param>
public sealed record RoomQrListDto(bool PortalReady, IReadOnlyList<RoomQrBedDto> Beds);

/// <param name="IsCriticalCare">An ICU, HDU or neonatal bed, where food is not usually ordered to the bed.</param>
/// <param name="Code">The bed's QR code; null until one is made.</param>
public sealed record RoomQrBedDto(
    Guid BedId,
    string BedLabel,
    Guid WardId,
    string WardName,
    string? RoomNumber,
    bool IsCriticalCare,
    bool IsIsolation,
    RoomQrCodeDto? Code);

/// <param name="Url">What the QR code holds: the portal's page for the bed; null while the portal's address is not set.</param>
public sealed record RoomQrCodeDto(Guid Id, string? Url, bool IsActive, DateTimeOffset IssuedAt, uint Version);

/// <summary>Make the QR codes of these beds; a bed that has one keeps it.</summary>
public sealed record GenerateRoomQrRequest(IReadOnlyList<Guid> BedIds);

public sealed record RoomQrChangeRequest(uint Version);

// ---------------------------------------------------------------- the orders (kitchen)

/// <summary>Where an order goes: the patient's ward, room and bed.</summary>
public sealed record RoomOrderPlace(Guid? WardId, string? WardName, string? RoomNumber, string? BedLabel, bool IsIsolation);

/// <summary>
/// The diet the patient's doctor or dietitian ordered, on an order for the patient, so the canteen checks before serving
/// what it does not allow.
/// </summary>
/// <param name="Check">Not a regular diet: check the food against it with the ward before serving it.</param>
public sealed record RoomOrderDietDto(string DietName, DietCategory Category, FoodPreference Preference, IReadOnlyList<string> Restrictions, string? AllergyNotes, bool Check);

/// <param name="DeliverTo">Where the patient is now, which a transfer since the order changed.</param>
/// <param name="OrderedFrom">The bed the order came from, when the patient has moved since; null otherwise.</param>
/// <param name="PatientName">The patient's name, initials only for a restricted (VIP) patient the reader may not open.</param>
/// <param name="Diet">On an order for the patient, the diet in force today; null when none was ordered.</param>
public sealed record RoomOrderDto(
    Guid Id,
    string OrderNumber,
    RoomOrderStatus Status,
    RoomOrderFor For,
    DateTimeOffset PlacedAt,
    DateOnly BusinessDate,
    Guid AdmissionId,
    string? AdmissionNumber,
    Guid PatientId,
    string? Uhid,
    string PatientName,
    RoomOrderPlace DeliverTo,
    RoomOrderPlace? OrderedFrom,
    string? Notes,
    decimal Amount,
    decimal? ChargedAmount,
    RoomOrderDietDto? Diet,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? DispatchedAt,
    DateTimeOffset? DeliveredAt,
    string? DeliveredByName,
    DateTimeOffset? CancelledAt,
    RoomOrderCancellation? CancelledAs,
    string? CancelReason,
    string? CancelledByName,
    IReadOnlyList<RoomOrderLineDto> Lines,
    uint Version);

public sealed record RoomOrderLineDto(
    Guid Id,
    Guid MenuItemId,
    string ItemName,
    int Quantity,
    decimal UnitPrice,
    decimal GstRate,
    bool PriceIncludesGst,
    decimal Amount,
    decimal? ChargedAmount);

/// <summary>Which orders the kitchen's list shows: those still open (any day), or a day's delivered or cancelled ones.</summary>
public enum RoomOrderView
{
    Open = 0,
    Delivered,
    Cancelled,
}

public sealed record RoomOrderStepRequest(uint Version);

/// <param name="NotAccepted">Taken to the bed and not accepted there, rather than cancelled by the kitchen.</param>
public sealed record CancelRoomOrderRequest(string Reason, bool NotAccepted, uint Version);

public sealed class PlaceRoomOrderRequestValidator : AbstractValidator<PlaceRoomOrderRequest>
{
    public PlaceRoomOrderRequestValidator()
    {
        RuleFor(x => x.For).IsInEnum();
        RuleFor(x => x.Lines).NotEmpty().WithMessage("Add at least one item.");
        RuleFor(x => x.Lines).Must(lines => lines is null || lines.Count <= RoomOrderRules.MaxLines)
            .WithMessage($"An order can have at most {RoomOrderRules.MaxLines} items.");
        RuleFor(x => x.Lines).Must(lines => lines is null || lines.Select(l => l.MenuItemId).Distinct().Count() == lines.Count)
            .WithMessage("Each item once, with how many you want.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.MenuItemId).NotEmpty();
            line.RuleFor(l => l.Quantity).InclusiveBetween(1, RoomOrderRules.MaxQuantity)
                .WithMessage($"Order 1 to {RoomOrderRules.MaxQuantity} of each item.");
        });
        RuleFor(x => x.Notes).SafeText(RoomOrderRules.NotesMaxLength);
    }
}

public sealed class GenerateRoomQrRequestValidator : AbstractValidator<GenerateRoomQrRequest>
{
    /// <summary>A hospital's beds at once, with room to spare.</summary>
    public const int MaxBeds = 1000;

    public GenerateRoomQrRequestValidator()
    {
        RuleFor(x => x.BedIds).NotEmpty().WithMessage("Choose the beds to make QR codes for.");
        RuleFor(x => x.BedIds).Must(ids => ids is null || ids.Count <= MaxBeds).WithMessage($"Make at most {MaxBeds} codes at a time.");
        RuleForEach(x => x.BedIds).NotEmpty();
    }
}

public sealed class CancelRoomOrderRequestValidator : AbstractValidator<CancelRoomOrderRequest>
{
    public CancelRoomOrderRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Say why the order is cancelled.").MinimumLength(3).SafeText(RoomOrderRules.ReasonMaxLength);
        RuleFor(x => x.Version).SeenVersion();
    }
}

/// <summary>Taking an order on, sending it or handing it over says which version of it was on the board.</summary>
public sealed class RoomOrderStepRequestValidator : AbstractValidator<RoomOrderStepRequest>
{
    public RoomOrderStepRequestValidator() => RuleFor(x => x.Version).SeenVersion();
}

/// <summary>Renewing, retiring or bringing back a bed's QR code says which version of it was on screen.</summary>
public sealed class RoomQrChangeRequestValidator : AbstractValidator<RoomQrChangeRequest>
{
    public RoomQrChangeRequestValidator() => RuleFor(x => x.Version).SeenVersion();
}
