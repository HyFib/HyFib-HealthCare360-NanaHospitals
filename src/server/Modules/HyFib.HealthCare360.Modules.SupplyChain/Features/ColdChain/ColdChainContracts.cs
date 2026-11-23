using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.SupplyChain.Features.ColdChain;

public enum ColdChainCheckStatus
{
    /// <summary>The check's window has not opened yet.</summary>
    Upcoming = 0,

    /// <summary>The window is open and no reading has been entered.</summary>
    Due,

    Taken,

    /// <summary>The window closed with no manual reading.</summary>
    Missed,
}

/// <param name="MinCelsius">Lowest allowed reading; null takes the kind's default (2 °C, a freezer −25 °C).</param>
/// <param name="MaxCelsius">Highest allowed reading; null takes the kind's default (8 °C, a freezer −15 °C).</param>
/// <param name="IsActive">In use. False takes the unit out of use: an excursion open on it ends at that moment.</param>
/// <param name="OutOfUseReason">
/// Why the unit is taken out of use, and where its stock went: needed, at least 10 characters, whenever a unit in use is
/// taken out of use (or one out of use still has an excursion open), audited with the change, and kept on the excursion
/// when one is open (it ends). A unit saved again while already out of use needs none.
/// </param>
public sealed record SaveColdStorageUnitRequest(
    Guid StoreId,
    string Code,
    string Name,
    ColdUnitKind Kind,
    decimal? MinCelsius,
    decimal? MaxCelsius,
    bool IsActive,
    uint? Version = null,
    string? OutOfUseReason = null);

/// <param name="OutOfUseFrom">For a unit out of use: since when (null for one in use, or out of use since before this was kept).</param>
public sealed record ColdStorageUnitDto(
    Guid Id,
    Guid StoreId,
    string StoreName,
    string Code,
    string Name,
    ColdUnitKind Kind,
    decimal MinCelsius,
    decimal MaxCelsius,
    bool IsActive,
    bool HasLogger,
    DateTimeOffset? LoggerKeyIssuedAt,
    DateTimeOffset? LastReadingAt,
    decimal? LastCelsius,
    bool LastOutOfRange,
    Guid? OpenExcursionId,
    DateTimeOffset? LastLoggerReadingAt,
    ColdChainCheckStatus MorningCheck,
    ColdChainCheckStatus EveningCheck,
    uint Version,
    DateTimeOffset? OutOfUseFrom = null);

/// <param name="TakenAt">
/// When the thermometer was read; now when omitted. Up to 12 hours back (a night reading entered at handover), on a unit out
/// of use too: taken before it went out of use, it is judged against what the unit held then; taken since, it is kept as
/// taken while out of use.
/// </param>
public sealed record RecordTemperatureRequest(decimal Celsius, DateTimeOffset? TakenAt, string? Note);

/// <param name="ExcursionId">The excursion the reading opened, was found in, or the one open on the unit; none for a reading taken while it was out of use.</param>
/// <param name="WhileOutOfUse">Taken while the unit was out of use: kept, marked so, holding nothing (one out of range is alerted).</param>
public sealed record TemperatureReadingRecorded(Guid Id, decimal Celsius, bool OutOfRange, string AllowedRange, Guid? ExcursionId, bool WhileOutOfUse = false);

/// <summary>A data logger's key, shown once, with where and how to send readings.</summary>
public sealed record ColdChainLoggerKey(Guid UnitId, string Key, string Path, string Header);

public sealed record LoggerReadingInput(DateTimeOffset TakenAt, decimal Celsius);

/// <summary>What a data logger sends: its readings, oldest or newest first, up to 500 at a time.</summary>
public sealed record LoggerUploadRequest(IReadOnlyList<LoggerReadingInput> Readings);

public sealed record LoggerUploadResult(int Accepted, int Duplicates, IReadOnlyList<string> Rejected);

public sealed record ExcursionActionRequest(string Action);

/// <param name="WhileOutOfUse">Taken while the unit was out of use: it holds nothing, and is no check nor the day's low or high.</param>
public sealed record TemperatureReadingDto(
    Guid Id,
    DateTimeOffset TakenAt,
    decimal Celsius,
    TemperatureSource Source,
    bool OutOfRange,
    decimal MinCelsius,
    decimal MaxCelsius,
    string? RecordedBy,
    string? Note,
    bool WhileOutOfUse = false);

public sealed record ColdChainCheck(ColdChainSlot Slot, ColdChainCheckStatus Status, DateTimeOffset? TakenAt, decimal? Celsius, string? RecordedBy);

/// <param name="StockMovedOut">
/// For an excursion found in readings sent late: the cold-chain stock that had already left the store since it began
/// (issued, sold, dispensed, used or transferred, by batch and where it went), which the excursion does not hold.
/// </param>
/// <param name="OutOfUseReason">
/// Set when the excursion ended because its unit was taken out of use (at <paramref name="EndedAt"/>): why, and where the
/// stock went; <paramref name="OutOfUseBy"/> is who took it out of use.
/// </param>
public sealed record ColdChainExcursionDto(
    Guid Id,
    Guid UnitId,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    decimal LowestCelsius,
    decimal HighestCelsius,
    int ReadingsOutOfRange,
    decimal MinCelsius,
    decimal MaxCelsius,
    string Extreme,
    string? ItemsAtRisk,
    string? StockMovedOut,
    string? ActionTaken,
    string? ActionBy,
    DateTimeOffset? ActionAt,
    string? OutOfUseReason,
    string? OutOfUseBy,
    int BatchesBlocked,
    int BatchesWaiting,
    IReadOnlyList<ColdChainHeldBatchDto> Batches);

/// <summary>
/// A batch the excursion put on hold, and its decision: waiting (Pending, with when a release was asked for, if it was),
/// Released or Discarded. <paramref name="Quantity"/> is what it had when held; <paramref name="BatchBlocked"/>,
/// <paramref name="HeldFor"/> and <paramref name="OnHand"/> are the batch now: blocked or not, why (its own quality hold or
/// recall, another excursion's hold, a discard), and what is on it.
/// </summary>
public sealed record ColdChainHeldBatchDto(
    Guid BatchId,
    string ItemName,
    string BatchNumber,
    decimal Quantity,
    ColdChainHoldStatus Status,
    bool BatchReleased,
    string? Evidence,
    string? DecidedBy,
    DateTimeOffset? DecidedAt,
    Guid? AdjustmentId,
    DateTimeOffset? ReleaseAskedAt,
    bool BatchBlocked,
    string? HeldFor,
    decimal OnHand);

/// <param name="Evidence">Why the batch is usable (the manufacturer's stability data, for example): at least 10 characters.</param>
public sealed record ColdChainUsableRequest(string Evidence);

public sealed record ColdChainDiscardRequest(string? Note);

/// <summary>A discarded batch's write-off, raised for approval; none when there was nothing free to write off.</summary>
public sealed record ColdChainDiscarded(Guid? AdjustmentId, string? AdjustmentNumber);

/// <summary>The cold-chain register for one unit and day: the two checks, every reading, the low and high, and the excursions.</summary>
public sealed record ColdChainDailyRegister(
    Guid UnitId,
    string Code,
    string Name,
    string StoreName,
    ColdUnitKind Kind,
    DateOnly Date,
    decimal MinCelsius,
    decimal MaxCelsius,
    decimal? LowestCelsius,
    decimal? HighestCelsius,
    IReadOnlyList<ColdChainCheck> Checks,
    IReadOnlyList<TemperatureReadingDto> Readings,
    IReadOnlyList<ColdChainExcursionDto> Excursions);

public sealed class SaveColdStorageUnitRequestValidator : AbstractValidator<SaveColdStorageUnitRequest>
{
    public SaveColdStorageUnitRequestValidator()
    {
        RuleFor(x => x.StoreId).NotEmpty();
        RuleFor(x => x.Code).NotEmpty().MaximumLength(24).Must(CatalogRulesProxy.ValidCode).WithMessage("Use letters, digits, '-', '_' or '/'.");
        RuleFor(x => x.Name).NotEmpty().SafeText(100);
        RuleFor(x => x.MinCelsius).InclusiveBetween(-90, 30).When(x => x.MinCelsius is not null);
        RuleFor(x => x.MaxCelsius).InclusiveBetween(-90, 30).When(x => x.MaxCelsius is not null);
        RuleFor(x => x.MaxCelsius).GreaterThan(x => x.MinCelsius).When(x => x.MinCelsius is not null && x.MaxCelsius is not null)
            .WithMessage("The highest allowed temperature must be above the lowest.");

        // Needed only when a unit in use is taken out of use (not when one out of use is saved again): the server checks that.
        RuleFor(x => x.OutOfUseReason).SafeText(ColdChainExcursion.MaxOutOfUseReasonLength);
    }
}

public sealed class RecordTemperatureRequestValidator : AbstractValidator<RecordTemperatureRequest>
{
    public RecordTemperatureRequestValidator()
    {
        RuleFor(x => x.Celsius).InclusiveBetween(-100, 100).PrecisionScale(5, 1, true).WithMessage("Enter the temperature in °C, to one decimal place.");
        RuleFor(x => x.Note).SafeText(300);
    }
}

public sealed class LoggerUploadRequestValidator : AbstractValidator<LoggerUploadRequest>
{
    public LoggerUploadRequestValidator() =>
        RuleFor(x => x.Readings).NotEmpty().Must(r => r.Count <= 500).WithMessage("Send between 1 and 500 readings at a time.");
}

public sealed class ExcursionActionRequestValidator : AbstractValidator<ExcursionActionRequest>
{
    public ExcursionActionRequestValidator() => RuleFor(x => x.Action).NotEmpty().SafeText(1000);
}

public sealed class ColdChainUsableRequestValidator : AbstractValidator<ColdChainUsableRequest>
{
    public static readonly string TooShort =
        $"Give the evidence the batch is usable (the manufacturer's stability data, for example), at least {ColdChainBatchHold.MinEvidenceLength} characters.";

    // At least 10 characters besides the spaces around them, as the server counts them again; SafeText keeps its own messages.
    public ColdChainUsableRequestValidator() =>
        RuleFor(x => x.Evidence)
            .Must(e => e is not null && e.Trim().Length >= ColdChainBatchHold.MinEvidenceLength).WithMessage(TooShort)
            .SafeText(500);
}

public sealed class ColdChainDiscardRequestValidator : AbstractValidator<ColdChainDiscardRequest>
{
    public ColdChainDiscardRequestValidator() => RuleFor(x => x.Note).SafeText(300);
}

internal static class CatalogRulesProxy
{
    public static bool ValidCode(string? code) => Items.CatalogRules.ValidCode(code);
}
