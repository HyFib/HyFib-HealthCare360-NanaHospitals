namespace HyFib.HealthCare360.Modules.SupportServices.Domain.Waste;

/// <summary>The colour-coded categories of Schedule I of the Bio-Medical Waste Management Rules 2016.</summary>
public enum WasteCategory
{
    /// <summary>Anatomical, soiled, expired or discarded medicines, chemical, microbiology and cytotoxic waste: incinerated.</summary>
    Yellow = 0,

    /// <summary>Contaminated recyclable plastics (tubing, bottles, catheters, gloves): autoclaved and recycled.</summary>
    Red,

    /// <summary>Waste sharps, metals included, in translucent puncture-proof containers.</summary>
    White,

    /// <summary>Broken or discarded glassware, and metallic body implants, in cardboard boxes with blue marking.</summary>
    Blue,
}

/// <summary>
/// The sub-categories of the yellow category in Schedule I of the Bio-Medical Waste Management Rules 2016 (as amended): (a) to (h).
/// Stored by name (as every enum is), new values only ever appended; a yellow bag recorded before the sub-categories were kept has none.
/// </summary>
public enum WasteYellowSubCategory
{
    /// <summary>(a) Human anatomical waste: human tissues, organs and body parts, and fetus below the viability period.</summary>
    HumanAnatomical = 1,

    /// <summary>(b) Animal anatomical waste: experimental animal carcasses, body parts, organs and tissues, from veterinary hospitals and research.</summary>
    AnimalAnatomical = 2,

    /// <summary>(c) Soiled waste: items contaminated with blood, body fluids, dressings, plaster casts, cotton swabs and bags containing residual or discarded blood.</summary>
    SoiledWaste = 3,

    /// <summary>(d) Expired or discarded medicines: antibiotics, cytotoxic drugs and the like, with their packaging.</summary>
    ExpiredMedicines = 4,

    /// <summary>(e) Chemical waste: chemicals used in the production of biologicals, disinfectants and insecticides.</summary>
    ChemicalWaste = 5,

    /// <summary>(f) Chemical liquid waste: the liquid from the washing, cleaning, housekeeping and disinfecting activities containing chemicals.</summary>
    ChemicalLiquidWaste = 6,

    /// <summary>(g) Discarded linen, mattresses and beddings contaminated with blood or body fluid.</summary>
    ContaminatedLinen = 7,

    /// <summary>(h) Microbiology, biotechnology and other clinical laboratory waste: cultures, stocks, live or attenuated vaccines, and the like.</summary>
    MicrobiologyWaste = 8,
}

/// <summary>The yellow sub-categories as Schedule I letters them.</summary>
public static class WasteYellow
{
    public static string Letter(WasteYellowSubCategory sub) => sub switch
    {
        WasteYellowSubCategory.HumanAnatomical => "a",
        WasteYellowSubCategory.AnimalAnatomical => "b",
        WasteYellowSubCategory.SoiledWaste => "c",
        WasteYellowSubCategory.ExpiredMedicines => "d",
        WasteYellowSubCategory.ChemicalWaste => "e",
        WasteYellowSubCategory.ChemicalLiquidWaste => "f",
        WasteYellowSubCategory.ContaminatedLinen => "g",
        _ => "h",
    };

    public static string Label(WasteYellowSubCategory sub) => sub switch
    {
        WasteYellowSubCategory.HumanAnatomical => "Human anatomical waste",
        WasteYellowSubCategory.AnimalAnatomical => "Animal anatomical waste",
        WasteYellowSubCategory.SoiledWaste => "Soiled waste",
        WasteYellowSubCategory.ExpiredMedicines => "Expired or discarded medicines",
        WasteYellowSubCategory.ChemicalWaste => "Chemical waste",
        WasteYellowSubCategory.ChemicalLiquidWaste => "Chemical liquid waste",
        WasteYellowSubCategory.ContaminatedLinen => "Discarded linen, mattresses and beddings contaminated with blood or body fluid",
        _ => "Microbiology, biotechnology and other clinical laboratory waste",
    };

    /// <summary>"(c) Soiled waste", or the words for a yellow bag recorded before the sub-categories were kept.</summary>
    public static string Words(WasteYellowSubCategory? sub) => sub is { } s ? $"({Letter(s)}) {Label(s)}" : "Sub-category not recorded";
}

public enum WasteBagStatus
{
    /// <summary>Weighed and labelled at the point of generation, in the hospital's storage area.</summary>
    Collected = 0,

    /// <summary>Handed over to the common bio-medical waste treatment facility (CBWTF).</summary>
    HandedOver,

    /// <summary>Labelled or weighed in error; kept with the reason.</summary>
    Voided,
}

/// <summary>
/// One bag or container of bio-medical waste, bar-coded at the point of generation (BMW Rules 2016 as amended in 2018),
/// weighed and kept in the storage area until the CBWTF collects it. Untreated waste is not kept beyond 48 hours.
/// </summary>
public sealed class WasteBag : AuditableEntity, IFacilityScoped
{
    public const decimal MaxWeightKg = 50m;

    /// <summary>Untreated waste is handed over within this time of its generation (Rule 8).</summary>
    public static readonly TimeSpan MaxStorage = TimeSpan.FromHours(48);

    public Guid FacilityId { get; set; }
    public string Barcode { get; set; } = string.Empty;
    public WasteCategory Category { get; set; }

    /// <summary>Schedule I's sub-category of a yellow bag, required for a new one; null for the other colours, and for a yellow bag recorded before it was kept.</summary>
    public WasteYellowSubCategory? YellowSubCategory { get; set; }

    public Guid? DepartmentId { get; set; }
    public string Source { get; set; } = string.Empty;
    public decimal WeightKg { get; set; }
    public DateTimeOffset CollectedAt { get; set; }
    public Guid? CollectedBy { get; set; }
    public string CollectedByName { get; set; } = string.Empty;
    public WasteBagStatus Status { get; private set; }
    public Guid? HandoverId { get; private set; }

    /// <summary>The bag's weight on the scale at the handover, before the CBWTF's driver (Rule 4(e): weighed and recorded per bag).</summary>
    public decimal? HandoverWeightKg { get; private set; }

    public string? VoidReason { get; private set; }

    /// <summary>When the BMW nodal officer was told that the bag was kept beyond 48 hours (once per bag), and when handing it over closed the alert.</summary>
    public DateTimeOffset? OverdueAlertedAt { get; private set; }

    public DateTimeOffset? OverdueAlertClosedAt { get; private set; }

    /// <summary>When the bag is to be with the CBWTF by: 48 hours after it was collected.</summary>
    public DateTimeOffset HandoverDueAt => CollectedAt + MaxStorage;

    /// <summary>The bag was kept beyond 48 hours, the nodal officer was told, and it is still waiting.</summary>
    public bool OverdueAlertOpen => OverdueAlertedAt is not null && OverdueAlertClosedAt is null;

    /// <summary>The bag is past its 48 hours, still waiting, and the nodal officer has not been told.</summary>
    public bool OverdueAlertDue(DateTimeOffset now) => IsOverdue(now) && OverdueAlertedAt is null;

    public void MarkOverdueAlerted(DateTimeOffset now) => OverdueAlertedAt ??= now;

    /// <summary>A yellow bag names its Schedule I sub-category; a bag of another colour has none.</summary>
    public static Result ValidateSubCategory(WasteCategory category, WasteYellowSubCategory? subCategory)
    {
        if (category == WasteCategory.Yellow)
        {
            return subCategory is { } sub && Enum.IsDefined(sub)
                ? Result.Success()
                : Error.Field("yellowSubCategory", "Choose the yellow bag's Schedule I sub-category, (a) to (h).");
        }

        return subCategory is null ? Result.Success() : Error.Field("yellowSubCategory", "Only a yellow bag has a sub-category.");
    }

    /// <summary>How far the weight at handover may differ from the weight where the bag was filled before it is flagged.</summary>
    public static decimal Tolerance(decimal weightKg) => Math.Max(0.1m, Math.Round(weightKg * 0.05m, 3));

    /// <summary>The weight at handover less the weight where it was filled, once handed over.</summary>
    public decimal? WeightDifferenceKg => HandoverWeightKg is { } at ? at - WeightKg : null;

    /// <summary>Whether the weight at handover differs from the weight where it was filled by more than <see cref="Tolerance"/>: a bag opened, added to or swapped.</summary>
    public bool WeightMismatch => WeightDifferenceKg is { } difference && Math.Abs(difference) > Tolerance(WeightKg);

    /// <summary>The colour of the bag or container (Schedule I), as printed on the label.</summary>
    public static string Colour(WasteCategory category) => category switch
    {
        WasteCategory.Yellow => "Yellow bag",
        WasteCategory.Red => "Red bag",
        WasteCategory.White => "White translucent puncture-proof container",
        _ => "Cardboard box with blue marking",
    };

    /// <summary>The symbol the label carries (Schedule IV): cytotoxic for yellow (cytotoxic waste goes in yellow), biohazard otherwise.</summary>
    public static string Symbol(WasteCategory category) => category == WasteCategory.Yellow ? "Biohazard / Cytotoxic" : "Biohazard";

    public bool IsOverdue(DateTimeOffset now) => Status == WasteBagStatus.Collected && now - CollectedAt > MaxStorage;

    public static Result Validate(decimal weightKg, DateTimeOffset collectedAt, DateTimeOffset now)
    {
        if (weightKg <= 0 || weightKg > MaxWeightKg)
        {
            return Error.Field("weightKg", $"Weigh the bag: more than 0 and at most {MaxWeightKg} kg.");
        }

        if (collectedAt > now.AddMinutes(5))
        {
            return Error.Field("collectedAt", "The bag cannot be collected in the future.");
        }

        return now - collectedAt > TimeSpan.FromDays(7)
            ? Error.Field("collectedAt", "Record the bag the day it is collected; one older than a week is entered in error.")
            : Result.Success();
    }

    /// <summary>The bag leaves with the CBWTF, weighed again on the scale at the handover.</summary>
    public Result HandOver(Guid handoverId, decimal weightKg, DateTimeOffset now)
    {
        if (Status != WasteBagStatus.Collected)
        {
            return Error.Rule("bmw.bag_not_pending", $"Bag {Barcode} is {(Status == WasteBagStatus.Voided ? "voided" : "already handed over")}.");
        }

        if (weightKg <= 0 || weightKg > MaxWeightKg)
        {
            return Error.Field("bags", $"Weigh bag {Barcode} at the handover: more than 0 and at most {MaxWeightKg} kg.");
        }

        Status = WasteBagStatus.HandedOver;
        OverdueAlertClosedAt = OverdueAlertedAt is null ? null : now;
        HandoverId = handoverId;
        HandoverWeightKg = Math.Round(weightKg, 3);
        return Result.Success();
    }

    public Result Void(string reason, DateTimeOffset now)
    {
        if (Status != WasteBagStatus.Collected)
        {
            return Error.Rule("bmw.bag_not_pending", $"Bag {Barcode} has left the hospital or is already voided.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Error.Field("reason", "Say why the bag is voided.");
        }

        Status = WasteBagStatus.Voided;
        OverdueAlertClosedAt = OverdueAlertedAt is null ? null : now;
        VoidReason = reason.Trim();
        return Result.Success();
    }
}

/// <summary>
/// Bags handed over to the CBWTF's vehicle, against the facility's receipt: the record the State Pollution Control
/// Board inspects against the CBWTF's own. Bags kept beyond 48 hours are counted, so the breach is on record.
/// </summary>
public sealed class WasteHandover : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public string Number { get; set; } = string.Empty;
    public DateTimeOffset HandedOverAt { get; set; }
    public string Cbwtf { get; set; } = string.Empty;
    public string VehicleNumber { get; set; } = string.Empty;
    public string ReceivedBy { get; set; } = string.Empty;
    public string? ReceiptNumber { get; set; }
    public Guid? HandedOverBy { get; set; }
    public string HandedOverByName { get; set; } = string.Empty;
    public int BagCount { get; set; }

    /// <summary>The bags' weights on the scale at the handover (what the CBWTF signs for).</summary>
    public decimal TotalKg { get; set; }

    /// <summary>Bags whose weight at handover differs from the weight where they were filled beyond the tolerance.</summary>
    public int MismatchedBags { get; set; }

    /// <summary>Bags kept beyond 48 hours before this handover.</summary>
    public int LateBags { get; set; }
}

/// <summary>What happened, as Form I (Rule 4(o), 5(i) and 15(2)) asks: the kind of accident.</summary>
public enum WasteAccidentKind
{
    NeedleStick = 0,
    SharpsInjury,
    Spill,
    Exposure,
    Fire,
    SegregationFailure,
    TransportAccident,
    Other,
}

/// <summary>
/// An accident in handling bio-medical waste, reported on Form I of the BMW Management Rules 2016 to the prescribed
/// authority: what happened and in what sequence, the waste involved, who was affected and how, what was done at once,
/// to lessen its effects and to keep it from happening again. The annual report (Form IV) counts them.
/// </summary>
public sealed class WasteAccident : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public WasteAccidentKind Kind { get; set; }
    public string Place { get; set; } = string.Empty;

    /// <summary>The sequence of events leading to the accident.</summary>
    public string Sequence { get; set; } = string.Empty;

    public WasteCategory? Category { get; set; }

    /// <summary>The waste involved, in words ("a used needle from the dressing trolley").</summary>
    public string WasteInvolved { get; set; } = string.Empty;

    public int PersonsAffected { get; set; }

    /// <summary>The assessment of the effects on people's health and on the environment.</summary>
    public string Effects { get; set; } = string.Empty;

    public string EmergencyMeasures { get; set; } = string.Empty;
    public string? StepsToAlleviate { get; set; }
    public string? StepsToPrevent { get; set; }

    /// <summary>When the prescribed authority (the State Pollution Control Board) was told, if it was.</summary>
    public DateTimeOffset? AuthorityInformedAt { get; set; }

    public DateTimeOffset ReportedAt { get; set; }
    public Guid? ReportedBy { get; set; }
    public string ReportedByName { get; set; } = string.Empty;
    public string? ReportedByDesignation { get; set; }
}
