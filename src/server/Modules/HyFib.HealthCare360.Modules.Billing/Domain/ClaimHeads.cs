using HyFib.HealthCare360.Modules.Billing.Services;

namespace HyFib.HealthCare360.Modules.Billing.Domain;

/// <summary>
/// The heads of the cashless request form, in its order: a provisional bill totals a stay's charges under them for the
/// insurer, and the hospital's estimate at pre-authorisation is made under the same heads.
/// </summary>
public enum ClaimHead
{
    /// <summary>Room, nursing and diet: a bed outside critical care, its day's nursing, the patient's diet, and room GST.</summary>
    RoomNursingAndDiet = 1,

    /// <summary>A bed in intensive or critical care, and the nursing of a day spent there.</summary>
    IntensiveCare,

    /// <summary>Theatre time, and the procedure's own surgery item.</summary>
    TheatreAndProcedure,

    /// <summary>Surgeon's and anaesthetist's fees, consultant visits and consultations during the stay.</summary>
    ProfessionalFees,

    /// <summary>Laboratory, radiology and cardiology tests.</summary>
    Investigations,

    Medicines,

    Consumables,

    Implants,

    /// <summary>Bedside procedures, blood, physiotherapy, dialysis, ambulance, registration and the rest.</summary>
    OtherHospitalExpenses,

    /// <summary>A package, at the package's rate.</summary>
    Package,
}

/// <summary>
/// A line of a stay's bill as the claim heads read it: its service code and category; for a bed, whether billing charged it
/// as a critical-care room (<see cref="RoomCharge"/>, which Inpatient sets from the ward); and its service date, which ties a
/// day's nursing to that day's bed.
/// </summary>
public readonly record struct ClaimLine(string ServiceCode, ServiceCategory Category, RoomCharge? Room, DateTimeOffset ServiceDate);

/// <summary>A claim head as the provisional bill prints it: its name, and whether its charges vary with the room category.</summary>
public sealed record ClaimHeadInfo(ClaimHead Head, string Name, string RoomPricing);

/// <summary>
/// Which claim head each line of a stay's bill goes under. A line is matched by its service code first, then by its category,
/// and the first row of <see cref="Rows"/> that matches wins. This is the one table of the mapping: until the hospital has a
/// master of its own to edit (gap G7 of the insurance claim documents), the heads are fixed here.
/// </summary>
public static class ClaimHeads
{
    /// <summary>The day's nursing charge Inpatient posts for every bed day.</summary>
    public const string NursingDayCode = "NURS-DAY";

    /// <summary>Bed codes of intensive and neonatal intensive care, whatever room kind a charge at the desk was given.</summary>
    private static readonly IReadOnlySet<string> CriticalCareBedCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "BED-ICU", "BED-NICU" };

    private static readonly IReadOnlySet<string> TheatreTimeCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "OT-MAJOR-HR", "OT-MINOR-HR" };

    private static readonly IReadOnlySet<string> FeeCodes =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "OT-SURGEON-FEE", "OT-ANAES-FEE", "VISIT-DR", "VISIT-DR-ICU" };

    private static readonly IReadOnlySet<string> ConsumableCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "PHARM-CONS", "OT-CONSUMABLE" };

    /// <summary>The heads and how each is priced, in the cashless request form's order.</summary>
    public static IReadOnlyList<ClaimHeadInfo> All { get; } =
    [
        new(ClaimHead.RoomNursingAndDiet, "Room, nursing and diet", "Room and nursing: yes. Diet: no"),
        new(ClaimHead.IntensiveCare, "ICU", "Compared with the ICU limit"),
        new(ClaimHead.TheatreAndProcedure, "OT and procedure", "Yes"),
        new(ClaimHead.ProfessionalFees, "Professional fees", "Visits and OT fees: yes"),
        new(ClaimHead.Investigations, "Investigations", "No"),
        new(ClaimHead.Medicines, "Medicines", "No"),
        new(ClaimHead.Consumables, "Consumables", "No"),
        new(ClaimHead.Implants, "Implants", "No"),
        new(ClaimHead.OtherHospitalExpenses, "Other hospital expenses", "Bedside procedures: yes"),
        new(ClaimHead.Package, "Package", "Per package"),
    ];

    /// <summary>
    /// The mapping, first match wins: by service code, then by category; a line no row matches is an other hospital expense.
    /// The second argument says whether the line is on a day the stay's bed was in critical care.
    /// </summary>
    private static readonly IReadOnlyList<(Func<ClaimLine, bool, bool> Matches, ClaimHead Head)> Rows =
    [
        // A bed billing charged as a critical-care room, whatever its code: Inpatient sets that from the ward.
        ((l, _) => l.Room == RoomCharge.IntensiveCare, ClaimHead.IntensiveCare),

        // By service code.
        ((l, _) => CriticalCareBedCodes.Contains(l.ServiceCode), ClaimHead.IntensiveCare),
        ((l, _) => StartsWith(l, "BED-"), ClaimHead.RoomNursingAndDiet),
        ((l, criticalCareDay) => Is(l, NursingDayCode) && criticalCareDay, ClaimHead.IntensiveCare),
        ((l, _) => Is(l, NursingDayCode), ClaimHead.RoomNursingAndDiet),
        ((l, _) => StartsWith(l, "DIET-"), ClaimHead.RoomNursingAndDiet),
        ((l, _) => TheatreTimeCodes.Contains(l.ServiceCode), ClaimHead.TheatreAndProcedure),
        ((l, _) => FeeCodes.Contains(l.ServiceCode) || StartsWith(l, "CONS-"), ClaimHead.ProfessionalFees),
        ((l, _) => Is(l, "PHARM-MED"), ClaimHead.Medicines),
        ((l, _) => ConsumableCodes.Contains(l.ServiceCode), ClaimHead.Consumables),
        ((l, _) => ChargeService.ImplantServiceCodes.Contains(l.ServiceCode), ClaimHead.Implants),

        // By category.
        ((l, _) => l.Category == ServiceCategory.Package, ClaimHead.Package),
        ((l, _) => l.Category == ServiceCategory.BedCharge, ClaimHead.RoomNursingAndDiet),
        ((l, criticalCareDay) => l.Category == ServiceCategory.Nursing && criticalCareDay, ClaimHead.IntensiveCare),
        ((l, _) => l.Category is ServiceCategory.Nursing or ServiceCategory.Dietary, ClaimHead.RoomNursingAndDiet),
        ((l, _) => l.Category == ServiceCategory.Surgery, ClaimHead.TheatreAndProcedure),
        ((l, _) => l.Category is ServiceCategory.DoctorVisit or ServiceCategory.Consultation, ClaimHead.ProfessionalFees),
        ((l, _) => l.Category is ServiceCategory.Laboratory or ServiceCategory.Radiology or ServiceCategory.Cardiology, ClaimHead.Investigations),
        ((l, _) => l.Category == ServiceCategory.Consumable, ClaimHead.Consumables),
    ];

    /// <summary>The head's name and how it is priced.</summary>
    public static ClaimHeadInfo Info(ClaimHead head) => All.Single(h => h.Head == head);

    /// <summary>
    /// The head of each line, in the order given. A day's nursing goes under ICU when that day's bed on the same bill was in
    /// critical care; with no bed that day it stays under the room.
    /// </summary>
    public static IReadOnlyList<ClaimHead> Assign(IReadOnlyList<ClaimLine> lines)
    {
        var criticalCareDays = lines
            .Where(l => IsBed(l) && For(l, criticalCareDay: false) == ClaimHead.IntensiveCare)
            .Select(l => BillingTime.LocalDate(l.ServiceDate))
            .ToHashSet();
        return [.. lines.Select(l => For(l, criticalCareDays.Contains(BillingTime.LocalDate(l.ServiceDate))))];
    }

    /// <summary>The head of one line; <paramref name="criticalCareDay"/> says whether its day's bed was in critical care.</summary>
    public static ClaimHead For(ClaimLine line, bool criticalCareDay)
    {
        foreach (var (matches, head) in Rows)
        {
            if (matches(line, criticalCareDay))
            {
                return head;
            }
        }

        return ClaimHead.OtherHospitalExpenses;
    }

    private static bool IsBed(ClaimLine line) => line.Category == ServiceCategory.BedCharge || StartsWith(line, "BED-");

    private static bool Is(ClaimLine line, string code) => string.Equals(line.ServiceCode, code, StringComparison.OrdinalIgnoreCase);

    private static bool StartsWith(ClaimLine line, string prefix) => line.ServiceCode.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
}
