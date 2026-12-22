using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.SupplyChain.Services;

namespace HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;

/// <param name="StoreId">The pharmacy store the camp's medicines go out from.</param>
/// <param name="PeopleSeen">How many people the camp saw, when known.</param>
public sealed record SaveMedicalCampRequest(
    string Name,
    DateOnly CampDate,
    string Place,
    string? Organiser,
    string? DoctorName,
    Guid StoreId,
    int? PeopleSeen,
    string? Notes,
    uint? Version = null);

public sealed record CloseMedicalCampRequest(int? PeopleSeen, uint Version);

public sealed record CancelMedicalCampRequest(string Reason, uint Version);

/// <param name="Quantity">In base units (tablets, ml).</param>
/// <param name="BatchId">A batch scanned or chosen; without it the earliest expiry goes first.</param>
/// <param name="LaterBatchReason">Why the batch named goes while an earlier-expiring one still has stock (audited).</param>
public sealed record CampIssueLineInput(Guid ItemId, decimal Quantity, Guid? BatchId = null, string? LaterBatchReason = null);

/// <param name="StoreId">The pharmacy store; the camp's own when none is given.</param>
/// <param name="Remarks">Who the medicines were handed to, or what they are for.</param>
public sealed record CampIssueRequest(Guid? StoreId, string? Remarks, IReadOnlyList<CampIssueLineInput> Lines);

public sealed record CampReturnLineInput(Guid CampIssueLineId, decimal Quantity);

public sealed record CampReturnRequest(IReadOnlyList<CampReturnLineInput> Lines, string Reason);

/// <param name="PeopleSeen">The count staff wrote, or the people recorded by name when those are more.</param>
/// <param name="PeopleRecorded">The people recorded by name (a number only: who they are needs its own permission).</param>
public sealed record MedicalCampListItem(
    Guid Id,
    string Number,
    string Name,
    DateOnly CampDate,
    string Place,
    string? Organiser,
    string? DoctorName,
    MedicalCampStatus Status,
    int? PeopleSeen,
    int PeopleRecorded,
    int Issues,
    decimal CostValue,
    decimal MrpValue);

public sealed record CampIssueLineDto(
    Guid Id,
    Guid ItemId,
    string ItemName,
    string BatchNumber,
    DateOnly? ExpiryDate,
    decimal Quantity,
    decimal ReturnedQuantity,
    decimal OutstandingQuantity,
    decimal UnitCost,
    decimal UnitMrp,
    decimal GstRate,
    decimal CostValue,
    decimal MrpValue,
    decimal InputGst);

public sealed record CampIssueDto(
    Guid Id,
    string Number,
    Guid StoreId,
    string? StoreName,
    DateTimeOffset IssuedAt,
    string? IssuedBy,
    string? Remarks,
    string? SellerGstin,
    decimal CostValue,
    decimal MrpValue,
    IReadOnlyList<CampIssueLineDto> Lines);

/// <summary>A medicine's total at the camp, over all its issues and batches.</summary>
public sealed record CampItemTotal(Guid ItemId, string ItemName, decimal Issued, decimal Returned, decimal Given, decimal CostValue, decimal MrpValue, decimal InputGst);

/// <param name="PeopleSeen">The count staff wrote, or the people recorded by name when those are more.</param>
/// <param name="PeopleCounted">The count staff wrote, as it is edited.</param>
/// <param name="PeopleRecorded">The people recorded by name (a number only: who they are needs its own permission).</param>
public sealed record MedicalCampDetail(
    Guid Id,
    string Number,
    string Name,
    DateOnly CampDate,
    string Place,
    string? Organiser,
    string? DoctorName,
    Guid StoreId,
    string? StoreName,
    int? PeopleSeen,
    int? PeopleCounted,
    int PeopleRecorded,
    string? Notes,
    MedicalCampStatus Status,
    DateTimeOffset? ClosedAt,
    string? ClosedBy,
    string? CancelReason,
    decimal CostValue,
    decimal MrpValue,
    decimal InputGst,
    IReadOnlyList<CampItemTotal> Items,
    IReadOnlyList<CampIssueDto> Issues,
    uint Version);

public sealed record CampIssueCreated(Guid Id, string Number, decimal CostValue, IReadOnlyList<StockShortfall> Shortfalls);

public sealed class SaveMedicalCampRequestValidator : AbstractValidator<SaveMedicalCampRequest>
{
    public SaveMedicalCampRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().SafeText(200);
        RuleFor(x => x.CampDate).NotEmpty();
        RuleFor(x => x.Place).NotEmpty().SafeText(200);
        RuleFor(x => x.Organiser).SafeText(200);
        RuleFor(x => x.DoctorName).SafeText(120);
        RuleFor(x => x.StoreId).NotEmpty();
        RuleFor(x => x.PeopleSeen).InclusiveBetween(0, 1_000_000);
        RuleFor(x => x.Notes).SafeText(1000);
    }
}

public sealed class CloseMedicalCampRequestValidator : AbstractValidator<CloseMedicalCampRequest>
{
    public CloseMedicalCampRequestValidator() => RuleFor(x => x.PeopleSeen).InclusiveBetween(0, 1_000_000);
}

public sealed class CancelMedicalCampRequestValidator : AbstractValidator<CancelMedicalCampRequest>
{
    public CancelMedicalCampRequestValidator() => RuleFor(x => x.Reason).NotEmpty().SafeText(300);
}

public sealed class CampIssueRequestValidator : AbstractValidator<CampIssueRequest>
{
    public CampIssueRequestValidator()
    {
        RuleFor(x => x.Remarks).SafeText(300);
        RuleFor(x => x.Lines).NotEmpty().WithMessage("Choose what goes to the camp.").Must(l => l.Count <= 100)
            .Must(l => l.Select(x => (x.ItemId, x.BatchId)).Distinct().Count() == l.Count).WithMessage("Enter each medicine once.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.ItemId).NotEmpty();
            line.RuleFor(l => l.Quantity).GreaterThan(0).LessThanOrEqualTo(1_000_000);
            line.RuleFor(l => l.LaterBatchReason).LaterBatchReason();
        });
    }
}

public sealed class CampReturnRequestValidator : AbstractValidator<CampReturnRequest>
{
    public CampReturnRequestValidator()
    {
        RuleFor(x => x.Lines).NotEmpty().WithMessage("Choose what came back.")
            .Must(l => l.Select(x => x.CampIssueLineId).Distinct().Count() == l.Count).WithMessage("Enter each medicine once.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.CampIssueLineId).NotEmpty();
            line.RuleFor(l => l.Quantity).GreaterThan(0);
        });
        RuleFor(x => x.Reason).NotEmpty().SafeText(300);
    }
}
