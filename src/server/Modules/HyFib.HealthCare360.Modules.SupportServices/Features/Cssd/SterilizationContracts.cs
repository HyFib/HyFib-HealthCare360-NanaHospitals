using HyFib.HealthCare360.Modules.SupportServices.Domain.Cssd;

namespace HyFib.HealthCare360.Modules.SupportServices.Features.Cssd;

/// <summary>Packs of one set in a load; <paramref name="WashCycleId"/> names the passed wash cycle their trays came from.</summary>
public sealed record LoadPackInput(Guid InstrumentSetId, int Quantity, Guid? WashCycleId = null);

/// <summary>
/// A new load. <paramref name="ContainsImplants"/> is the operator's tick: an implant set in the load makes it an implant load
/// whatever it says. <paramref name="CarriesBiologicalIndicator"/>: a BI (in a process challenge device) goes into the load;
/// an implant load must carry one, and a load with no packs is a BI test cycle and must carry one.
/// </summary>
public sealed record CreateLoadRequest(
    string SterilizerName,
    SterilizationMethod Method,
    string? Program,
    bool ContainsImplants,
    string? OperatorName,
    string? Notes,
    IReadOnlyList<LoadPackInput> Packs,
    bool CarriesBiologicalIndicator = false);

/// <summary>The cycle printout; <paramref name="Class5Integrator"/> is the reading of the load's Class 5 integrator, when it had one.</summary>
public sealed record CompleteLoadRequest(
    decimal TemperatureC, decimal? PressureKpa, int ExposureMinutes, IndicatorResult ChemicalIndicator, IndicatorResult? Class5Integrator = null);

public sealed record BiologicalIndicatorRequest(IndicatorResult Result, string? Lot);

public sealed record FailLoadRequest(string Reason);

/// <summary>Releases a held load early: the clinical reason, at least 10 characters, audited at Critical.</summary>
public sealed record EarlyReleaseRequest(string Reason);

/// <summary>The last BI test cycle of a sterilizer.</summary>
public sealed record SterilizerBiTestDto(Guid LoadId, string CycleNumber, DateTimeOffset StartedAt, IndicatorResult Result);

/// <summary>
/// A sterilizer that takes nothing but empty BI test cycles: out of use since a failed BI (<paramref name="FailedLoadId"/>, with how
/// many test cycles run since it have passed in a row of those it needs), or, with no failed load, one with no passed empty BI
/// test cycle on record yet (new to HC360, a new spelling of its name, or not tested since the upgrade), until one passes.
/// </summary>
public sealed record SterilizerOutOfUseDto(Guid? FailedLoadId, string? FailedCycleNumber, DateTimeOffset? FailedAt, int Passes, int PassesNeeded, string Message);

/// <summary>
/// A sterilizer as its loads show it (CSSD-04): its last BI test cycle; whether a load without a BI of its own started now
/// would be held for want of a BI test within the facility's interval, its BI not unread past the longest incubation
/// (<paramref name="BiTestDue"/>); and whether it takes nothing but empty BI test cycles, out of use after a failed BI or not
/// yet qualified (<paramref name="OutOfUse"/>).
/// </summary>
public sealed record SterilizerStatusDto(
    string Name,
    string Key,
    SterilizationMethod Method,
    DateTimeOffset LastLoadedAt,
    SterilizerBiTestDto? LastBiTest,
    bool BiTestDue,
    SterilizerOutOfUseDto? OutOfUse,
    int BiIntervalDays,
    int RequalificationPasses,
    int BiMaxIncubationHours = SterilizerRules.DefaultBiMaxIncubationHours);

/// <summary>A load the recall of a failed BI takes in (the failed load itself, and those its look-back recalled).</summary>
public sealed record RecallLoadDto(
    Guid LoadId,
    string CycleNumber,
    DateTimeOffset? StartedAt,
    LoadStatus Status,
    DateTimeOffset? ReleasedAt,
    EarlyReleaseKind? EarlyRelease,
    int PacksRecalled,
    bool FailedItsBi);

/// <summary>A load in the list; <paramref name="CarriesBiologicalIndicator"/> is null for a load made before HC360 recorded it.</summary>
public sealed record LoadListItem(
    Guid Id,
    string CycleNumber,
    string SterilizerName,
    SterilizationMethod Method,
    LoadStatus Status,
    DateTimeOffset LoadedAt,
    DateTimeOffset? CompletedAt,
    IndicatorResult ChemicalIndicator,
    IndicatorResult BiologicalIndicator,
    DateTimeOffset? ReleasedAt,
    string? FailureReason,
    bool ContainsImplants,
    int Packs,
    bool? CarriesBiologicalIndicator = false,
    EarlyReleaseKind? EarlyRelease = null,
    Guid? RecalledByLoadId = null);

public sealed record SterilePackDto(
    Guid Id,
    string PackNumber,
    Guid LoadId,
    string? CycleNumber,
    Guid InstrumentSetId,
    string? SetName,
    PackStatus Status,
    DateOnly? SterileUntil,
    bool IsExpired,
    Guid? IssuedToDepartmentId,
    Guid? WashCycleId,
    string? WashCycleNumber,
    bool ReleasedEarly = false);

public sealed record RecallItem(
    Guid IssueId,
    string? PackNumber,
    string? SetName,
    Guid DepartmentId,
    string? DepartmentName,
    DateTimeOffset IssuedAt,
    SetIssueStatus Status,
    Guid? PatientId,
    string? PatientUhid,
    string? PatientName,
    DateTimeOffset? RecallFlaggedAt,
    DateTimeOffset? RecallAcknowledgedAt,
    string? RecallAction,
    Guid LoadId = default,
    string? CycleNumber = null,
    bool ReleasedEarly = false);

/// <summary>
/// Traceability of a load: where every pack went (CSSD-05); a recall is required when a released load failed. For a load whose
/// BI failed, <paramref name="Loads"/> and <paramref name="Issues"/> take in every load its look-back recalled; a load recalled by
/// another's look-back names it (<paramref name="RecalledByLoadId"/>).
/// </summary>
public sealed record RecallReport(
    Guid LoadId,
    string CycleNumber,
    bool RecallRequired,
    int PacksOnShelfRecalled,
    int IssuesFlagged,
    int IssuesAcknowledged,
    int PatientsExposed,
    IReadOnlyList<RecallItem> Issues,
    string? SterilizerName = null,
    Guid? RecalledByLoadId = null,
    string? RecalledByCycleNumber = null,
    IReadOnlyList<RecallLoadDto>? Loads = null);

/// <summary>
/// A load with its cycle record, indicators and packs. <paramref name="CarriesBiologicalIndicator"/> is null for a load made
/// before HC360 recorded it; <paramref name="Hold"/> says why a completed load cannot be released now;
/// <paramref name="Sterilizer"/> is its sterilizer's biological monitoring; <paramref name="LoadsRecalledInLookBack"/> counts the
/// loads its failed BI failed or recalled in its look-back (a failed empty BI test cycle's included).
/// </summary>
public sealed record LoadDto(
    Guid Id,
    string CycleNumber,
    string SterilizerName,
    SterilizationMethod Method,
    string? Program,
    bool ContainsImplants,
    LoadStatus Status,
    DateTimeOffset LoadedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    decimal? TemperatureC,
    decimal? PressureKpa,
    int? ExposureMinutes,
    IndicatorResult ChemicalIndicator,
    IndicatorResult BiologicalIndicator,
    string? BiologicalIndicatorLot,
    DateTimeOffset? BiologicalReadAt,
    string? OperatorName,
    DateTimeOffset? ReleasedAt,
    string? ReleasedByName,
    string? FailureReason,
    string? Notes,
    IReadOnlyList<SterilePackDto> Packs,
    uint Version,
    bool? CarriesBiologicalIndicator = false,
    IndicatorResult? Class5Integrator = null,
    EarlyReleaseKind? EarlyRelease = null,
    string? EarlyReleaseReason = null,
    Guid? RecalledByLoadId = null,
    string? RecalledByCycleNumber = null,
    ReleaseHold? Hold = null,
    SterilizerStatusDto? Sterilizer = null,
    int LoadsRecalledInLookBack = 0);

public sealed class CreateLoadRequestValidator : AbstractValidator<CreateLoadRequest>
{
    public CreateLoadRequestValidator()
    {
        RuleFor(x => x.SterilizerName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Method).IsInEnum();
        RuleFor(x => x.Program).MaximumLength(100);
        RuleFor(x => x.OperatorName).MaximumLength(200);
        RuleFor(x => x.Notes).SafeText(500);
        RuleFor(x => x.Packs).NotNull();
        RuleFor(x => x.Packs).NotEmpty().When(x => !x.CarriesBiologicalIndicator)
            .WithMessage("Add at least one set to the load, or put a biological indicator in it to run it empty as a BI test cycle.");
        RuleForEach(x => x.Packs).ChildRules(pack =>
        {
            pack.RuleFor(p => p.InstrumentSetId).NotEmpty();
            pack.RuleFor(p => p.Quantity).InclusiveBetween(1, 50);
        });
        RuleFor(x => x.Packs).Must(packs => packs is null || packs.Sum(p => p.Quantity) <= 200).WithMessage("A load can hold at most 200 packs.");
    }
}

public sealed class CompleteLoadRequestValidator : AbstractValidator<CompleteLoadRequest>
{
    public CompleteLoadRequestValidator()
    {
        RuleFor(x => x.TemperatureC).InclusiveBetween(0m, 200m);
        RuleFor(x => x.PressureKpa).InclusiveBetween(0m, 1000m).When(x => x.PressureKpa is not null);
        RuleFor(x => x.ExposureMinutes).InclusiveBetween(0, 24 * 60);
        RuleFor(x => x.ChemicalIndicator).IsInEnum().NotEqual(IndicatorResult.Pending).WithMessage("Record the chemical indicator as passed or failed.");
        RuleFor(x => x.Class5Integrator).IsInEnum();
    }
}

public sealed class EarlyReleaseRequestValidator : AbstractValidator<EarlyReleaseRequest>
{
    public EarlyReleaseRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().SafeText(1000);
        RuleFor(x => x.Reason).Must(r => r!.Trim().Length >= SterilizationLoad.MinimumReasonLength).When(x => !string.IsNullOrWhiteSpace(x.Reason))
            .WithMessage("Give the clinical reason for releasing the load early (at least 10 characters).");
    }
}

public sealed class BiologicalIndicatorRequestValidator : AbstractValidator<BiologicalIndicatorRequest>
{
    public BiologicalIndicatorRequestValidator()
    {
        RuleFor(x => x.Result).IsInEnum().NotEqual(IndicatorResult.Pending).WithMessage("Record the biological indicator as passed or failed.");
        RuleFor(x => x.Lot).MaximumLength(64);
    }
}

public sealed class FailLoadRequestValidator : AbstractValidator<FailLoadRequest>
{
    public FailLoadRequestValidator() => RuleFor(x => x.Reason).NotEmpty().SafeText(300);
}
