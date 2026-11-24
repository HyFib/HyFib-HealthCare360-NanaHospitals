using HyFib.HealthCare360.Modules.SupportServices.Domain.Waste;

namespace HyFib.HealthCare360.Modules.SupportServices.Features.Waste;

public sealed record WasteBagDto(
    Guid Id,
    string Barcode,
    WasteCategory Category,
    Guid? DepartmentId,
    string Source,
    decimal WeightKg,
    DateTimeOffset CollectedAt,
    string CollectedByName,
    WasteBagStatus Status,
    bool Overdue,
    Guid? HandoverId,
    string? VoidReason,
    uint Version)
{
    /// <summary>The weight on the scale at the handover, and whether it differs from the weight where the bag was filled beyond the tolerance.</summary>
    public decimal? HandoverWeightKg { get; init; }

    public bool WeightMismatch { get; init; }

    /// <summary>The Schedule I sub-category of a yellow bag; null for the other colours and for a yellow bag recorded before sub-categories were kept.</summary>
    public WasteYellowSubCategory? YellowSubCategory { get; init; }

    /// <summary>When the nodal officer was told the bag was kept beyond 48 hours, and whether the alert is still open (the bag has not been handed over).</summary>
    public DateTimeOffset? OverdueAlertedAt { get; init; }

    public bool OverdueAlertOpen { get; init; }

    /// <summary>When the bag is to be with the CBWTF by (48 hours after it was collected).</summary>
    public DateTimeOffset HandoverDueAt { get; init; }
}

public sealed record WasteHandoverDto(
    Guid Id,
    string Number,
    DateTimeOffset HandedOverAt,
    string Cbwtf,
    string VehicleNumber,
    string ReceivedBy,
    string? ReceiptNumber,
    string HandedOverByName,
    int BagCount,
    decimal TotalKg,
    int LateBags,
    IReadOnlyList<WasteCategoryTotal> ByCategory)
{
    public int MismatchedBags { get; init; }

    /// <summary>Each bag handed over, with both weights.</summary>
    public IReadOnlyList<WasteBagDto> Bags { get; init; } = [];
}

public sealed record WasteCategoryTotal(WasteCategory Category, int Bags, decimal Kg);

/// <summary>A yellow sub-category's bags and kilograms; <paramref name="SubCategory"/> is null for the yellow bags recorded before sub-categories were kept.</summary>
public sealed record WasteSubCategoryTotal(WasteYellowSubCategory? SubCategory, string Label, int Bags, decimal Kg);

/// <summary>The bags waiting in the storage area, the oldest first, with those kept beyond 48 hours.</summary>
public sealed record PendingWaste(IReadOnlyList<WasteBagDto> Bags, IReadOnlyList<WasteCategoryTotal> ByCategory, int Overdue);

public sealed record WasteDay(DateOnly Date, IReadOnlyList<WasteCategoryTotal> ByCategory, decimal TotalKg);

/// <summary>The month's register, day by day and category by category: what the hospital publishes on its website (Rule 4).</summary>
public sealed record WasteMonth(int Year, int Month, IReadOnlyList<WasteDay> Days, IReadOnlyList<WasteCategoryTotal> Totals, int Handovers, int LateBags)
{
    /// <summary>The month's yellow bags by Schedule I sub-category.</summary>
    public IReadOnlyList<WasteSubCategoryTotal> YellowBySubCategory { get; init; } = [];

    /// <summary>Bags of the month still waiting in the storage area beyond 48 hours: overdue for the CBWTF.</summary>
    public int OverdueBags { get; init; }
}

/// <summary>The year's totals for the annual report to the State Pollution Control Board (Form IV, by 30 June).</summary>
public sealed record WasteYear(
    int Year,
    string? AuthorisationNumber,
    string? Cbwtf,
    IReadOnlyList<WasteCategoryTotal> Totals,
    decimal TotalKg,
    decimal AverageKgPerDay,
    int Handovers,
    int LateBags,
    int VoidedBags)
{
    /// <summary>The year's yellow bags by Schedule I sub-category.</summary>
    public IReadOnlyList<WasteSubCategoryTotal> YellowBySubCategory { get; init; } = [];

    public int OverdueBags { get; init; }
}

/// <param name="YellowSubCategory">Schedule I's sub-category (a) to (h): required for a yellow bag, and only for a yellow bag.</param>
public sealed record RecordWasteBagRequest(
    WasteCategory Category, Guid? DepartmentId, string? Source, decimal WeightKg, DateTimeOffset? CollectedAt, WasteYellowSubCategory? YellowSubCategory = null);

public sealed record VoidWasteBagRequest(string Reason, uint Version);

/// <summary>One bag scanned at the handover and weighed on the scale before the CBWTF's driver.</summary>
public sealed record HandoverBag(string Barcode, decimal WeightKg);

public sealed record HandOverWasteRequest(IReadOnlyList<HandoverBag> Bags, string? Cbwtf, string VehicleNumber, string ReceivedBy, string? ReceiptNumber);

/// <summary>
/// What a bag's label carries (Schedule IV, as amended in 2018): the bar code, the category and its colour, the symbol,
/// where it was filled, its weight, the date, and the hospital's identity (its HCF identifier and authorisation).
/// </summary>
public sealed record WasteBagLabel(
    string Barcode, WasteCategory Category, string Colour, string Symbol, string Source, decimal WeightKg, DateOnly CollectedOn, string HcfId,
    string HcfName, string? AuthorisationNumber);

public sealed record RecordWasteAccidentRequest(
    DateTimeOffset OccurredAt, WasteAccidentKind Kind, string Place, string Sequence, WasteCategory? Category, string WasteInvolved, int PersonsAffected,
    string Effects, string EmergencyMeasures, string? StepsToAlleviate, string? StepsToPrevent, DateTimeOffset? AuthorityInformedAt, string? Designation);

public sealed record WasteAccidentDto(
    Guid Id, DateTimeOffset OccurredAt, WasteAccidentKind Kind, string Place, string Sequence, WasteCategory? Category, string WasteInvolved,
    int PersonsAffected, string Effects, string EmergencyMeasures, string? StepsToAlleviate, string? StepsToPrevent, DateTimeOffset? AuthorityInformedAt,
    DateTimeOffset ReportedAt, string ReportedByName, string? ReportedByDesignation);

/// <summary>Form I, the report of an accident, filled from the record and the hospital's particulars, for signing and sending to the prescribed authority.</summary>
public sealed record FormI(
    string HcfName, string? Address, string? AuthorisationNumber, string? HcfId, WasteAccidentDto Accident, IReadOnlyList<FormLine> Lines);

/// <summary>One numbered item of a statutory form, as the form words it, and the answer.</summary>
public sealed record FormLine(string Number, string Item, string Answer);

/// <summary>
/// Form IV, the annual report to the prescribed authority (by 30 June), filled from the year's records: the hospital's
/// particulars and beds, the waste generated by category, what went to the CBWTF, the accidents reported on Form I.
/// What HC360 does not keep (training given, the CBWTF's own treatment) is left for the hospital to fill.
/// </summary>
public sealed record FormIv(int Year, string HcfName, string? Address, string? AuthorisationNumber, string? HcfId, string? Cbwtf, int Beds, IReadOnlyList<FormLine> Lines,
    IReadOnlyList<WasteCategoryTotal> Generated, IReadOnlyList<WasteCategoryTotal> HandedOver)
{
    /// <summary>The yellow bags generated, and handed over, by Schedule I sub-category.</summary>
    public IReadOnlyList<WasteSubCategoryTotal> YellowGenerated { get; init; } = [];

    public IReadOnlyList<WasteSubCategoryTotal> YellowHandedOver { get; init; } = [];
}

internal sealed class RecordWasteBagRequestValidator : AbstractValidator<RecordWasteBagRequest>
{
    public RecordWasteBagRequestValidator()
    {
        RuleFor(x => x.Category).IsInEnum();
        RuleFor(x => x.YellowSubCategory).IsInEnum().When(x => x.YellowSubCategory is not null);
        RuleFor(x => x.Source).MaximumLength(120);
        RuleFor(x => x).Must(x => x.DepartmentId is not null || !string.IsNullOrWhiteSpace(x.Source))
            .WithName("source").WithMessage("Say where the waste came from: the department or the place.");
        RuleFor(x => x.WeightKg).GreaterThan(0).LessThanOrEqualTo(WasteBag.MaxWeightKg);
    }
}

internal sealed class VoidWasteBagRequestValidator : AbstractValidator<VoidWasteBagRequest>
{
    public VoidWasteBagRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(300);
    }
}

internal sealed class HandOverWasteRequestValidator : AbstractValidator<HandOverWasteRequest>
{
    public HandOverWasteRequestValidator()
    {
        RuleFor(x => x.Bags).NotEmpty().Must(b => b is null || b.Count <= 500).WithMessage("Hand over at most 500 bags at a time.");
        RuleForEach(x => x.Bags).ChildRules(bag =>
        {
            bag.RuleFor(b => b.Barcode).NotEmpty().MaximumLength(32);
            bag.RuleFor(b => b.WeightKg).GreaterThan(0).LessThanOrEqualTo(WasteBag.MaxWeightKg).WithMessage("Weigh each bag at the handover.");
        });
        RuleFor(x => x.Cbwtf).MaximumLength(200);
        RuleFor(x => x.VehicleNumber).NotEmpty().MaximumLength(20);
        RuleFor(x => x.ReceivedBy).NotEmpty().MaximumLength(120);
        RuleFor(x => x.ReceiptNumber).MaximumLength(40);
    }
}

internal sealed class RecordWasteAccidentRequestValidator : AbstractValidator<RecordWasteAccidentRequest>
{
    public RecordWasteAccidentRequestValidator(TimeProvider time)
    {
        RuleFor(x => x.OccurredAt).Must(at => at <= time.GetUtcNow().AddMinutes(5)).WithMessage("The accident cannot be in the future.");
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.Place).NotEmpty().SafeText(200);
        RuleFor(x => x.Sequence).NotEmpty().SafeText(2000);
        RuleFor(x => x.Category).IsInEnum();
        RuleFor(x => x.WasteInvolved).NotEmpty().SafeText(500);
        RuleFor(x => x.PersonsAffected).InclusiveBetween(0, 1000);
        RuleFor(x => x.Effects).NotEmpty().SafeText(2000);
        RuleFor(x => x.EmergencyMeasures).NotEmpty().SafeText(2000);
        RuleFor(x => x.StepsToAlleviate).SafeText(2000);
        RuleFor(x => x.StepsToPrevent).SafeText(2000);
        RuleFor(x => x.AuthorityInformedAt).Must(at => at is null || at <= time.GetUtcNow().AddMinutes(5)).WithMessage("The authority cannot be told in the future.");
        RuleFor(x => x.Designation).SafeText(120);
    }
}
