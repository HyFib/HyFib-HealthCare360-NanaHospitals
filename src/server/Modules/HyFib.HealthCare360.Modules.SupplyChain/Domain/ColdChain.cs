using System.Globalization;

namespace HyFib.HealthCare360.Modules.SupplyChain.Domain;

public enum ColdUnitKind
{
    /// <summary>A pharmaceutical refrigerator (ice-lined or not): 2–8 °C.</summary>
    Refrigerator = 0,

    /// <summary>A deep freezer: −25 to −15 °C.</summary>
    Freezer,

    /// <summary>A walk-in cold room: 2–8 °C.</summary>
    ColdRoom,
}

public enum TemperatureSource
{
    /// <summary>Read off the unit's thermometer and entered by a member of staff.</summary>
    Manual = 0,

    /// <summary>Sent by the unit's data logger with its own key.</summary>
    Logger,
}

/// <summary>The twice-daily manual check: morning and evening.</summary>
public enum ColdChainSlot
{
    Morning = 0,
    Evening,
}

/// <summary>
/// A refrigerator, freezer or cold room of a store, where cold-chain items (insulin, vaccines, some antibiotics and
/// biologicals) are kept, with the range its readings must stay in. Its temperature is read twice a day by hand (the
/// register) and, where it has one, sent by a data logger. A reading outside the range opens an excursion and alerts the
/// store's in-charge with the cold-chain items stored there; the excursion closes at the next reading back in range, or
/// when the unit is taken out of use (a failed unit, its stock moved: <see cref="TakeOutOfUse"/>). Out of use, it still
/// takes readings: one taken before it went out of use is a reading sent late, judged against what it held then, and one
/// taken since is kept, marked so (<see cref="TemperatureReading.WhileOutOfUse"/>), and holds nothing.
/// </summary>
public sealed class ColdStorageUnit : AuditableEntity, IFacilityScoped
{
    public const decimal FridgeMin = 2m;
    public const decimal FridgeMax = 8m;
    public const decimal FreezerMin = -25m;
    public const decimal FreezerMax = -15m;

    /// <summary>The reason a unit taken out of use needs (why, and where its stock went), besides surrounding spaces.</summary>
    public const int MinOutOfUseReasonLength = 10;

    public Guid FacilityId { get; set; }
    public Guid StoreId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public ColdUnitKind Kind { get; set; }

    /// <summary>The lowest allowed reading, °C.</summary>
    public decimal MinCelsius { get; set; } = FridgeMin;

    /// <summary>The highest allowed reading, °C.</summary>
    public decimal MaxCelsius { get; set; } = FridgeMax;

    /// <summary>In use: readings are taken and its checks alerted. Changed by <see cref="TakeOutOfUse"/> and <see cref="PutBackInUse"/>.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>When the unit was last taken out of use (null if never, or not since this was kept).</summary>
    public DateTimeOffset? OutOfUseFrom { get; private set; }

    /// <summary>When it was put back in use after <see cref="OutOfUseFrom"/>; null while it is still out of use.</summary>
    public DateTimeOffset? OutOfUseUntil { get; private set; }

    /// <summary>SHA-256 of the data logger's key (<see cref="ColdChainLoggerKeys"/>); null when the unit has no logger.</summary>
    public string? LoggerKeyHash { get; private set; }

    public DateTimeOffset? LoggerKeyIssuedAt { get; private set; }

    public DateTimeOffset? LastReadingAt { get; private set; }
    public decimal? LastCelsius { get; private set; }
    public DateTimeOffset? LastLoggerReadingAt { get; private set; }

    /// <summary>The excursion open now (a reading out of range not yet followed by one back in range).</summary>
    public Guid? OpenExcursionId { get; private set; }

    /// <summary>The due time of the last twice-daily check whose miss was alerted, so each miss is alerted once.</summary>
    public DateTimeOffset? MissedAlertedThrough { get; set; }

    /// <summary>When a silent logger was last alerted, so it is alerted once until it is heard from again.</summary>
    public DateTimeOffset? LoggerSilenceAlertedAt { get; set; }

    public bool HasLogger => LoggerKeyHash is not null;

    public static (decimal Min, decimal Max) DefaultRange(ColdUnitKind kind) =>
        kind == ColdUnitKind.Freezer ? (FreezerMin, FreezerMax) : (FridgeMin, FridgeMax);

    public bool InRange(decimal celsius) => celsius >= MinCelsius && celsius <= MaxCelsius;

    public string RangeWords() => $"{Celsius(MinCelsius)} to {Celsius(MaxCelsius)}";

    public Result Validate()
    {
        if (MinCelsius >= MaxCelsius)
        {
            return Error.Field("minCelsius", "The lowest allowed temperature must be below the highest.");
        }

        return MinCelsius < -90 || MaxCelsius > 30
            ? Error.Field("maxCelsius", "Allowed temperatures are between −90 °C and 30 °C.")
            : Result.Success();
    }

    /// <summary>Issues a new logger key (the old one stops working); the key is returned once and only its hash is kept.</summary>
    public string IssueLoggerKey(DateTimeOffset now)
    {
        var key = ColdChainLoggerKeys.Create(Id);
        LoggerKeyHash = ColdChainLoggerKeys.Hash(key);
        LoggerKeyIssuedAt = now;
        LoggerSilenceAlertedAt = null;
        return key;
    }

    public void RevokeLoggerKey()
    {
        LoggerKeyHash = null;
        LoggerKeyIssuedAt = null;
    }

    /// <summary>
    /// Whether <paramref name="key"/> is the unit's logger key: the logger proves itself by its key alone. A unit out of use
    /// keeps its key (taking it out of use does not revoke it), so what its logger kept from before, and what it reads since,
    /// still comes in (<see cref="Record"/>).
    /// </summary>
    public bool AcceptsLogger(string? key) => ColdChainLoggerKeys.Verify(key, LoggerKeyHash);

    /// <summary>
    /// Takes the unit out of use now (it failed, or is being defrosted or repaired, and its stock was moved). That needs
    /// <paramref name="reason"/>: why, and where its stock went, at least <see cref="MinOutOfUseReasonLength"/> characters,
    /// whether or not it is out of range (a unit saved again while already out of use needs none). An excursion open on it
    /// (<paramref name="open"/>) ends at this moment: the stock's exposure in it has ended, so the batches it held can be
    /// decided as for any excursion ended; the reason is kept on the excursion with who gave it. Out of use, a reading taken
    /// since is kept, marked so, and holds nothing (<see cref="WasOutOfUseAt"/>); one taken before is a reading sent late.
    /// </summary>
    /// <param name="open">The excursion open on the unit (<see cref="OpenExcursionId"/>), if any.</param>
    public Result TakeOutOfUse(ColdChainExcursion? open, string? reason, Guid? userId, string userName, DateTimeOffset now)
    {
        if (open is null && IsActive && (reason?.Trim().Length ?? 0) < MinOutOfUseReasonLength)
        {
            return Error.Field("outOfUseReason",
                $"Move its stock to a working unit first. Then say why it is taken out of use, and where its stock went, at least {MinOutOfUseReasonLength} characters.");
        }

        if (open is not null)
        {
            if (open.Id != OpenExcursionId)
            {
                throw new ArgumentException("The excursion is not the one open on this unit.", nameof(open));
            }

            var ended = open.EndOutOfUse(reason, userId, userName, now);
            if (ended.IsFailure)
            {
                return ended;
            }

            OpenExcursionId = null;
        }

        // A unit out of use since before this was kept gets its time out of use from now.
        if (IsActive || OutOfUseFrom is null)
        {
            OutOfUseFrom = now;
            OutOfUseUntil = null;
        }

        IsActive = false;
        return Result.Success();
    }

    /// <summary>
    /// Puts the unit back in use, clean: no excursion carries on (one open when it was taken out of use ended then), so its
    /// next reading out of range opens a new one; what its logger kept from before it was taken out of use is a reading sent
    /// late, and what it kept from while it was out of use is kept marked so (<see cref="Record"/>).
    /// </summary>
    public void PutBackInUse(DateTimeOffset now)
    {
        if (IsActive)
        {
            return;
        }

        IsActive = true;
        if (OutOfUseFrom is not null)
        {
            OutOfUseUntil = now;
        }
    }

    /// <summary>
    /// Whether the unit was out of use at <paramref name="at"/> (its last time out of use: <see cref="OutOfUseFrom"/> to
    /// <see cref="OutOfUseUntil"/>): a reading taken then is kept, marked so (<see cref="TemperatureReading.WhileOutOfUse"/>),
    /// also once the unit is back in use and its logger sends what it kept, but holds nothing: the unit's stock was moved,
    /// its reason said where.
    /// </summary>
    public bool WasOutOfUseAt(DateTimeOffset at) => OutOfUseFrom is { } from && at >= from && (OutOfUseUntil is not { } until || at < until);

    /// <summary>
    /// Whether the unit is not held to the twice-daily check whose window runs from <paramref name="from"/> to
    /// <paramref name="until"/>: it was out of use for most of the window, or at its end (taken out of use before the window
    /// closed, and not back in use by then). A check it was out of use for only part of, and in use at its end, is held to as
    /// any: the first after it comes back in use, or one it went out of use for a minute in.
    /// </summary>
    public bool IsExcusedFromCheck(DateTimeOffset from, DateTimeOffset until)
    {
        if (OutOfUseFrom is not { } off || off >= until || (OutOfUseUntil is { } before && before <= from))
        {
            return false;
        }

        if (OutOfUseUntil is not { } back || back >= until)
        {
            return true;
        }

        return back - (off > from ? off : from) > (until - from) / 2;
    }

    /// <summary>
    /// Readings taken before this do not move the unit's state: its last reading, or, if later, when it was last taken out
    /// of use (back in use, it starts clean).
    /// </summary>
    private DateTimeOffset? StateSince => OutOfUseFrom is { } off && (LastReadingAt is not { } last || off > last) ? off : LastReadingAt;

    /// <summary>
    /// Records a reading against the unit and its excursion: one out of range with none open opens one (returned, to be
    /// alerted); one out of range while one is open extends it; one back in range closes it. Readings arrive out of order
    /// from a logger that was offline: one older than the last reading (or than the unit's last going out of use) is kept in
    /// the register and moves the unit's state on nothing, but one out of range outside the open excursion is an excursion
    /// missed while it happened (<see cref="IsMissedExcursion"/>), recorded after the fact. A reading taken while the unit was
    /// out of use (<see cref="TemperatureReading.WhileOutOfUse"/>) moves nothing either, and is no excursion, missed or not:
    /// only its logger is heard from.
    /// </summary>
    public ColdChainExcursion? Record(TemperatureReading reading, ColdChainExcursion? open)
    {
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.Source == TemperatureSource.Logger && (LastLoggerReadingAt is null || reading.TakenAt > LastLoggerReadingAt))
        {
            LastLoggerReadingAt = reading.TakenAt;
            LoggerSilenceAlertedAt = null;
        }

        if (reading.WhileOutOfUse)
        {
            return null;
        }

        if (StateSince is { } last && reading.TakenAt < last)
        {
            if (open is not null && reading.OutOfRange && reading.TakenAt >= open.StartedAt)
            {
                open.Include(reading);
            }

            return null;
        }

        LastReadingAt = reading.TakenAt;
        LastCelsius = reading.Celsius;
        if (reading.OutOfRange)
        {
            if (open is not null)
            {
                open.Include(reading);
                return null;
            }

            var excursion = ColdChainExcursion.Start(this, reading);
            OpenExcursionId = excursion.Id;
            return excursion;
        }

        if (open is not null)
        {
            open.End(reading.TakenAt);
            OpenExcursionId = null;
        }

        return null;
    }

    /// <summary>
    /// A reading older than the unit's last one, or than its last going out of use (a logger's readings buffered through an
    /// outage and sent late, a night reading entered at handover, also while the unit is out of use now), out of range, and
    /// not during the excursion open now: the unit was out of range and nobody knew. <see cref="Record"/> leaves the unit's
    /// state alone for it; the excursion is recorded after the fact over its span (<see cref="ColdChainExcursion.Missed"/>)
    /// and holds the stock as a live one does. A reading taken while the unit was out of use never is.
    /// </summary>
    public bool IsMissedExcursion(TemperatureReading reading, ColdChainExcursion? open)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return reading.OutOfRange && !reading.WhileOutOfUse && StateSince is { } last && reading.TakenAt < last
            && (open is null || reading.TakenAt < open.StartedAt);
    }

    internal static string Celsius(decimal value) => value.ToString("0.#", CultureInfo.InvariantCulture) + " °C";
}

/// <summary>One temperature reading of a unit, manual or from its logger, with the range it was judged against.</summary>
public sealed class TemperatureReading : Entity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid UnitId { get; set; }
    public DateTimeOffset TakenAt { get; set; }
    public decimal Celsius { get; set; }
    public TemperatureSource Source { get; set; }

    /// <summary>The range in force when it was taken (a range changed later does not re-judge old readings).</summary>
    public decimal MinCelsius { get; set; }

    public decimal MaxCelsius { get; set; }
    public bool OutOfRange { get; set; }

    /// <summary>
    /// Taken while the unit was out of use (<see cref="ColdStorageUnit.WasOutOfUseAt"/>): kept in the register, marked so,
    /// but it holds nothing, opens no excursion and is no twice-daily check (the unit's stock was moved). One out of range is
    /// alerted all the same: anything still in the unit is exposed.
    /// </summary>
    public bool WhileOutOfUse { get; set; }

    public Guid? RecordedByUserId { get; set; }
    public string? RecordedByName { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset RecordedAt { get; set; }

    public static TemperatureReading For(ColdStorageUnit unit, DateTimeOffset takenAt, decimal celsius, TemperatureSource source, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return new TemperatureReading
        {
            FacilityId = unit.FacilityId,
            UnitId = unit.Id,
            TakenAt = takenAt,
            Celsius = Math.Round(celsius, 1, MidpointRounding.AwayFromZero),
            Source = source,
            MinCelsius = unit.MinCelsius,
            MaxCelsius = unit.MaxCelsius,
            OutOfRange = !unit.InRange(Math.Round(celsius, 1, MidpointRounding.AwayFromZero)),
            WhileOutOfUse = unit.WasOutOfUseAt(takenAt),
            RecordedAt = now,
        };
    }
}

/// <summary>
/// A temperature excursion: from the first reading out of range to the first back in range (or to when the unit was taken
/// out of use, its stock moved), with the extreme seen and what the store did about the stock (moved it, quarantined it,
/// asked the manufacturer), as the cold-chain register keeps.
/// </summary>
[Audited]
public sealed class ColdChainExcursion : Entity, IFacilityScoped
{
    /// <summary>The longest reason kept for a unit taken out of use.</summary>
    public const int MaxOutOfUseReasonLength = 500;

    public Guid FacilityId { get; set; }
    public Guid UnitId { get; set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }
    public decimal LowestCelsius { get; private set; }
    public decimal HighestCelsius { get; private set; }
    public int ReadingsOutOfRange { get; private set; }
    public decimal MinCelsius { get; private set; }
    public decimal MaxCelsius { get; private set; }

    /// <summary>The cold-chain items with stock in the store when it started, as alerted ("Insulin glargine 100 IU/ml: 12 PEN").</summary>
    public string? ItemsAtRisk { get; set; }

    /// <summary>
    /// For an excursion found in readings sent late (missed, or found worse than recorded after a batch was released): the
    /// cold-chain stock that had left the store between its start and then, from the stock ledger, as alerted ("Insulin
    /// glargine batch G12: 2 PEN transferred to Ward 3 store"). Stock that has left is not held by the excursion: whoever
    /// decides blocks it where it went.
    /// </summary>
    public string? StockMovedOut { get; set; }

    public string? ActionTaken { get; private set; }
    public Guid? ActionByUserId { get; private set; }
    public string? ActionByName { get; private set; }
    public DateTimeOffset? ActionAt { get; private set; }

    /// <summary>
    /// Set when the excursion ended because its unit was taken out of use (at <see cref="EndedAt"/>), not at a reading back
    /// in range: why, and where the stock went, as whoever took it out of use said (<see cref="ColdStorageUnit.TakeOutOfUse"/>).
    /// </summary>
    public string? OutOfUseReason { get; private set; }

    public Guid? OutOfUseByUserId { get; private set; }
    public string? OutOfUseByName { get; private set; }

    public bool IsOpen => EndedAt is null;

    internal static ColdChainExcursion Start(ColdStorageUnit unit, TemperatureReading reading) => new()
    {
        FacilityId = unit.FacilityId,
        UnitId = unit.Id,
        StartedAt = reading.TakenAt,
        LowestCelsius = reading.Celsius,
        HighestCelsius = reading.Celsius,
        ReadingsOutOfRange = 1,
        MinCelsius = reading.MinCelsius,
        MaxCelsius = reading.MaxCelsius,
    };

    internal void Include(TemperatureReading reading)
    {
        LowestCelsius = Math.Min(LowestCelsius, reading.Celsius);
        HighestCelsius = Math.Max(HighestCelsius, reading.Celsius);
        ReadingsOutOfRange++;
    }

    /// <summary>
    /// Whether <paramref name="reading"/> shows the excursion worse than recorded: warmer than its highest reading on the warm
    /// side of the range, or colder than its lowest on the cold side (freezing, in a fridge that ran warm, is as harmful). A
    /// reading out of range but within what was recorded is not.
    /// </summary>
    public bool IsWorsenedBy(TemperatureReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return (reading.Celsius > MaxCelsius && reading.Celsius > HighestCelsius) || (reading.Celsius < MinCelsius && reading.Celsius < LowestCelsius);
    }

    internal void End(DateTimeOffset at) => EndedAt = at;

    /// <summary>
    /// Ends the excursion now, its unit taken out of use (<see cref="ColdStorageUnit.TakeOutOfUse"/>): the stock is out of the
    /// unit, so its exposure ends here, with the reason (at least <see cref="ColdStorageUnit.MinOutOfUseReasonLength"/>
    /// characters) and who gave it.
    /// </summary>
    internal Result EndOutOfUse(string? reason, Guid? userId, string userName, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            throw new InvalidOperationException("Only an excursion still open ends when its unit is taken out of use.");
        }

        var trimmed = reason?.Trim() ?? string.Empty;
        if (trimmed.Length < ColdStorageUnit.MinOutOfUseReasonLength)
        {
            return Error.Field("outOfUseReason",
                $"The unit is out of range: taking it out of use ends its excursion now. Say why, and where its stock went, at least {ColdStorageUnit.MinOutOfUseReasonLength} characters.");
        }

        // A reading may be taken up to a few minutes ahead of the server's clock: the excursion never ends before it began.
        EndedAt = now > StartedAt ? now : StartedAt;
        OutOfUseReason = trimmed.Length <= MaxOutOfUseReasonLength ? trimmed : trimmed[..MaxOutOfUseReasonLength];
        OutOfUseByUserId = userId;
        OutOfUseByName = userName;
        return Result.Success();
    }

    /// <summary>
    /// An excursion missed while it happened, found in a reading older than the unit's last one
    /// (<see cref="ColdStorageUnit.IsMissedExcursion"/>): from that reading to <paramref name="endedAt"/>, the first reading
    /// back in range after it (or the start of the next excursion). It is never the unit's open excursion.
    /// </summary>
    internal static ColdChainExcursion Missed(ColdStorageUnit unit, TemperatureReading reading, DateTimeOffset endedAt)
    {
        var excursion = Start(unit, reading);
        excursion.EndedAt = endedAt > reading.TakenAt ? endedAt : reading.TakenAt;
        return excursion;
    }

    /// <summary>Whether <paramref name="at"/> falls within the excursion (one still open lasts until now).</summary>
    public bool Covers(DateTimeOffset at) => at >= StartedAt && (EndedAt is null || at <= EndedAt);

    /// <summary>"6 h 15 min", "40 min": how long the excursion lasted, or has lasted so far.</summary>
    public string DurationWords(DateTimeOffset now) => Words((EndedAt ?? now) - StartedAt);

    /// <summary>"6 h 15 min", "40 min", "2 h": a length of time, to the minute.</summary>
    public static string Words(TimeSpan span)
    {
        var minutes = (int)Math.Max(0, Math.Round(span.TotalMinutes, MidpointRounding.AwayFromZero));
        return minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";
    }

    /// <summary>
    /// How long the unit was out of range over these excursions (a batch's, say): their spans put together, a time two of
    /// them share counted once, and one still open lasting until <paramref name="now"/>.
    /// </summary>
    public static TimeSpan TimeOutOfRange(IEnumerable<ColdChainExcursion> excursions, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(excursions);
        var total = TimeSpan.Zero;
        (DateTimeOffset From, DateTimeOffset To)? run = null;
        foreach (var (from, to) in excursions.DistinctBy(e => e.Id).Select(e => (e.StartedAt, End: Later(e.EndedAt ?? now, e.StartedAt))).OrderBy(s => s.StartedAt))
        {
            if (run is { } current && from <= current.To)
            {
                run = (current.From, Later(current.To, to));
                continue;
            }

            total += run is { } ended ? ended.To - ended.From : TimeSpan.Zero;
            run = (from, to);
        }

        return total + (run is { } last ? last.To - last.From : TimeSpan.Zero);
    }

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    /// <summary>
    /// The words a batch it holds carries, in hospital time: "Cold-chain excursion at Pharmacy fridge from 09-Nov-2026 02:00
    /// IST"; one found in readings sent late says when it ended, and so.
    /// </summary>
    public string HoldReason(string unitName, bool foundLate = false)
    {
        var from = HospitalClock.ToLocalTime(StartedAt).ToString("dd-MMM-yyyy HH:mm", CultureInfo.InvariantCulture);
        return foundLate && EndedAt is { } ended
            ? $"Cold-chain excursion at {unitName} from {from} to {HospitalClock.ToLocalTime(ended).ToString("dd-MMM-yyyy HH:mm", CultureInfo.InvariantCulture)} IST, found in readings sent late"
            : $"Cold-chain excursion at {unitName} from {from} IST";
    }

    /// <summary>Records what was done about the stock; it may be added to while the excursion lasts, and replaced by a later entry.</summary>
    public Result RecordAction(string action, Guid? userId, string userName, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(action))
        {
            return Error.Field("action", "Say what was done about the stock.");
        }

        ActionTaken = action.Trim();
        ActionByUserId = userId;
        ActionByName = userName;
        ActionAt = now;
        return Result.Success();
    }

    /// <summary>
    /// Holds every cold-chain batch with stock among <paramref name="candidates"/> (the batches in the unit's store), whatever
    /// holds it already: a batch on a quality hold or a recall, or held by an earlier excursion still waiting for its
    /// decision, is held by this one too, its own hold left as it is (<see cref="StockBatch.HoldForColdChain"/>), so it goes
    /// back into use only once every hold on it is decided. Returns one <see cref="ColdChainBatchHold"/> for each batch held;
    /// a batch in <paramref name="alreadyHeld"/> (held by this excursion before) gets none.
    /// </summary>
    public IReadOnlyList<ColdChainBatchHold> Quarantine(
        string unitName, IEnumerable<ColdChainCandidate> candidates, IReadOnlySet<Guid>? alreadyHeld = null, bool foundLate = false)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var reason = HoldReason(unitName, foundLate);
        var holds = new List<ColdChainBatchHold>();
        foreach (var (batch, itemName, isColdChain) in candidates)
        {
            if (!isColdChain || batch.QuantityOnHand <= 0 || alreadyHeld?.Contains(batch.Id) == true || holds.Exists(h => h.BatchId == batch.Id))
            {
                continue;
            }

            batch.HoldForColdChain(reason);
            holds.Add(new ColdChainBatchHold
            {
                FacilityId = FacilityId,
                ExcursionId = Id,
                BatchId = batch.Id,
                ItemId = batch.ItemId,
                ItemName = itemName,
                BatchNumber = batch.BatchNumber,
                QuantityAtHold = batch.QuantityOnHand,
                Reason = reason,
            });
        }

        return holds;
    }

    /// <summary>The extreme in words: "up to 11.2 °C" for too warm, "down to −1 °C" for too cold (freezing is as harmful).</summary>
    public string ExtremeWords() => ExtremeWords(LowestCelsius, HighestCelsius);

    /// <summary>The extreme in words of these lowest and highest readings, judged against the excursion's range.</summary>
    public string ExtremeWords(decimal lowest, decimal highest) => ExtremeWords(lowest, highest, MinCelsius, MaxCelsius);

    /// <summary>The extreme in words of these lowest and highest readings out of range, judged against the range given.</summary>
    public static string ExtremeWords(decimal lowest, decimal highest, decimal min, decimal max) =>
        highest > max && lowest < min
            ? $"between {ColdStorageUnit.Celsius(lowest)} and {ColdStorageUnit.Celsius(highest)}"
            : highest > max ? $"up to {ColdStorageUnit.Celsius(highest)}" : $"down to {ColdStorageUnit.Celsius(lowest)}";
}

/// <summary>A batch an excursion may put on hold: with the item's name and whether the item is cold chain.</summary>
public readonly record struct ColdChainCandidate(StockBatch Batch, string ItemName, bool IsColdChain);

public enum ColdChainHoldStatus
{
    /// <summary>Held, waiting for a decision: usable (with a second person's approval) or discard.</summary>
    Pending = 0,

    /// <summary>Decided usable, with evidence, and a second person approved.</summary>
    Released,

    /// <summary>Decided to discard: stays held, and goes to a write-off.</summary>
    Discarded,
}

/// <summary>
/// One batch an excursion held, and the decision about it. A batch can carry several: one for each excursion it was in the
/// store for (a second excursion holds it again although the first is still undecided), apart from its own hold (a quality
/// hold, a recall: <see cref="StockBatch.BlockReason"/>). While any of them waits for its decision the batch stays blocked
/// (<see cref="StockBatch.ColdChainHoldReason"/>), and nothing else releases it. Usable (evidence of at least
/// <see cref="MinEvidenceLength"/> characters, such as the manufacturer's stability data, asked for once the excursion has
/// ended) is made only when a second person approves (<see cref="Services.ColdChainReleaseApprovals"/>); discard applies at
/// once, keeps the batch blocked and hands what is on it to a stock write-off. The batch goes back into use only when no
/// hold of any kind is left (<see cref="KeepsBlocked"/>). A decision is made again (<see cref="Reopen"/>) when a reading
/// sent late shows the excursion worse than when the batch was decided usable, or when stock comes into the batch, emptied
/// after its discard, while the excursion is still open.
/// </summary>
public sealed class ColdChainBatchHold : AuditableEntity, IFacilityScoped
{
    public const int MinEvidenceLength = 10;

    public Guid FacilityId { get; set; }
    public Guid ExcursionId { get; set; }
    public Guid BatchId { get; set; }
    public Guid ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string BatchNumber { get; set; } = string.Empty;

    /// <summary>On hand when it was held.</summary>
    public decimal QuantityAtHold { get; set; }

    /// <summary>The words the hold puts on the batch (<see cref="ColdChainExcursion.HoldReason"/>).</summary>
    public string Reason { get; set; } = string.Empty;

    public ColdChainHoldStatus Status { get; private set; }

    /// <summary>The evidence the batch is usable, as the second person saw it.</summary>
    public string? Evidence { get; private set; }

    /// <summary>Whether the decision put the batch back into use: false when another hold on it kept it blocked.</summary>
    public bool BatchReleased { get; private set; }

    /// <summary>The write-off raised for a discarded batch; none when nothing was left to write off.</summary>
    public Guid? AdjustmentId { get; private set; }

    public Guid? DecidedByUserId { get; private set; }
    public string? DecidedByName { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>
    /// When a discard was spent: the stock it discarded is gone, the batch emptied by its write-off (or another adjustment),
    /// empty already when it was discarded (written off before the decision), or the empty batch's hold lifted as stock came
    /// in. A spent discard keeps nothing blocked: stock of the same lot received into the batch later was never exposed.
    /// </summary>
    public DateTimeOffset? SpentAt { get; private set; }

    /// <summary>A release asked for, or approved, while the unit is still out of range.</summary>
    public static Error StillOutOfRange { get; } = Error.Rule("cold_chain.excursion_open",
        "The unit is still out of range. A batch is released as usable only once the excursion has ended: a reading back in range, or, for a unit that has failed, the unit taken out of use once its stock is moved. Until then it stays held. It can be discarded at any time.");

    /// <summary>
    /// Whether a batch's cold-chain holds keep it blocked: one waits for its decision, or one decided discard still has stock
    /// on the batch to write off. A discard spent (<see cref="SpentAt"/>: the batch emptied, its stock written off) keeps
    /// nothing: stock of the same lot received into the batch later, and a hold of its own placed and released on it, are
    /// not held for it.
    /// </summary>
    public static bool KeepsBlocked(StockBatch batch, IEnumerable<ColdChainBatchHold> holds)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(holds);
        var mine = holds.Where(h => h.BatchId == batch.Id).ToList();
        return mine.Exists(h => h.Status == ColdChainHoldStatus.Pending)
            || (batch.QuantityOnHand > 0 && mine.Exists(h => h.Status == ColdChainHoldStatus.Discarded && h.SpentAt is null));
    }

    /// <summary>
    /// The stock this discard held is gone (its batch emptied, or lifted empty as stock came in): from now on it keeps
    /// nothing blocked. False when the hold is not a discard, or is spent already.
    /// </summary>
    public bool Spend(DateTimeOffset at)
    {
        if (Status != ColdChainHoldStatus.Discarded || SpentAt is not null)
        {
            return false;
        }

        SpentAt = at;
        return true;
    }

    /// <summary>
    /// Puts a decided hold back to waiting for its decision, the batch held again under it with what is on it now: a reading
    /// sent late showed the excursion worse than when the batch was decided usable, or stock came into the batch, emptied
    /// after its discard, while the excursion is still open. The decision is cleared (the audit trail keeps it, with who made
    /// it and on what evidence); a hold still waiting only holds the batch again.
    /// </summary>
    public void Reopen(StockBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Id != BatchId)
        {
            throw new ArgumentException("The batch is not the one this hold holds.", nameof(batch));
        }

        if (Status != ColdChainHoldStatus.Pending)
        {
            Status = ColdChainHoldStatus.Pending;
            Evidence = null;
            BatchReleased = false;
            AdjustmentId = null;
            DecidedByUserId = null;
            DecidedByName = null;
            DecidedAt = null;
            SpentAt = null;
            QuantityAtHold = batch.QuantityOnHand;
        }

        batch.HoldForColdChain(Reason);
    }

    /// <summary>
    /// Decides the batch usable for this excursion, with the evidence, as a second person approved. The batch goes back into
    /// use only when nothing else holds it: another excursion's hold still waiting, a discard with stock left, or a quality
    /// hold or recall of its own each keep it blocked. Never decided while the unit is still out of range.
    /// </summary>
    /// <param name="batchHolds">Every cold-chain hold on the batch (this one may be among them).</param>
    public Result Release(
        StockBatch batch, ColdChainExcursion excursion, IReadOnlyCollection<ColdChainBatchHold> batchHolds, Guid? askedBy, Guid? approvedBy, string evidence,
        string approverName, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(excursion);
        ArgumentNullException.ThrowIfNull(batchHolds);
        if (excursion.Id != ExcursionId)
        {
            throw new ArgumentException("The excursion is not the one that made this hold.", nameof(excursion));
        }

        if (Status != ColdChainHoldStatus.Pending)
        {
            return Decided();
        }

        if (batch.Id != BatchId)
        {
            return WrongBatch();
        }

        if (excursion.IsOpen)
        {
            return StillOutOfRange;
        }

        if (approvedBy is not null && approvedBy == askedBy)
        {
            return Error.Forbidden("cold_chain.self_release", "A batch from a cold-chain excursion is released by someone other than the person who asked.");
        }

        if (string.IsNullOrWhiteSpace(evidence) || evidence.Trim().Length < MinEvidenceLength)
        {
            return Error.Field("evidence", $"Give the evidence the batch is usable (the manufacturer's stability data, for example), at least {MinEvidenceLength} characters.");
        }

        Status = ColdChainHoldStatus.Released;
        Evidence = evidence.Trim();
        DecidedByUserId = approvedBy;
        DecidedByName = approverName;
        DecidedAt = now;
        Settle(batch, batchHolds);
        BatchReleased = !batch.IsBlocked;
        return Result.Success();
    }

    /// <summary>
    /// Decides the batch is not to be used: it stays blocked (held again if anything had lifted the hold) while it has stock,
    /// and <paramref name="adjustmentId"/> is the write-off raised for what is free on it. A batch empty already (written off
    /// by an adjustment before the decision) has nothing left to discard: the discard is spent at once (<see cref="SpentAt"/>)
    /// and keeps nothing blocked, so stock of the same lot received into the batch later is not held for it. Applies at
    /// once: it only makes the control stricter.
    /// </summary>
    /// <param name="batchHolds">Every cold-chain hold on the batch (this one may be among them).</param>
    public Result Discard(StockBatch batch, IReadOnlyCollection<ColdChainBatchHold> batchHolds, Guid? adjustmentId, Guid? userId, string userName, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(batchHolds);
        if (Status != ColdChainHoldStatus.Pending)
        {
            return Decided();
        }

        if (batch.Id != BatchId)
        {
            return WrongBatch();
        }

        Status = ColdChainHoldStatus.Discarded;
        AdjustmentId = adjustmentId;
        DecidedByUserId = userId;
        DecidedByName = userName;
        DecidedAt = now;
        if (batch.QuantityOnHand <= 0)
        {
            SpentAt = now;
        }

        Settle(batch, batchHolds);
        return Result.Success();
    }

    /// <summary>
    /// Puts the batch under a hold that still keeps it (one waiting, the latest first, else a discard with stock left and not
    /// spent), or lifts its cold-chain hold when none does.
    /// </summary>
    private void Settle(StockBatch batch, IReadOnlyCollection<ColdChainBatchHold> batchHolds)
    {
        var holds = batchHolds.Where(h => h.BatchId == BatchId && h.Id != Id).Append(this).ToList();
        if (!KeepsBlocked(batch, holds))
        {
            batch.LiftColdChainHold();
            return;
        }

        var keeping = holds.Where(h => h.Status == ColdChainHoldStatus.Pending).OrderBy(h => h.CreatedAt).LastOrDefault()
            ?? holds.Where(h => h.Status == ColdChainHoldStatus.Discarded && h.SpentAt is null).OrderBy(h => h.CreatedAt).Last();
        batch.HoldForColdChain(keeping.Reason);
    }

    private Result Decided() => Error.Rule("cold_chain.hold_decided", $"Batch {BatchNumber} is already decided ({Status}).");

    private static Result WrongBatch() => Error.Rule("cold_chain.wrong_batch", "This hold decides only the batch the excursion held.");
}

/// <summary>
/// The twice-daily manual check (the cold-chain register): a morning reading between 06:00 and 11:00 and an evening reading
/// between 16:00 and 21:00, hospital time. A data logger does not stand in for it: the thermometer is read and entered by
/// hand twice a day whether or not a logger is fitted (it is how a failed logger is noticed). A check not taken by the end
/// of its window is missed, and alerted once. A logger not heard from for <see cref="LoggerSilence"/> is alerted too.
/// </summary>
public static class ColdChainSchedule
{
    public static readonly TimeSpan LoggerSilence = TimeSpan.FromHours(2);

    public static (TimeOnly From, TimeOnly Until) Window(ColdChainSlot slot) =>
        slot == ColdChainSlot.Morning ? (new TimeOnly(6, 0), new TimeOnly(11, 0)) : (new TimeOnly(16, 0), new TimeOnly(21, 0));

    /// <summary>The slot a manual reading taken at local time <paramref name="local"/> counts for, if any.</summary>
    public static ColdChainSlot? SlotOf(TimeOnly local)
    {
        foreach (var slot in Enum.GetValues<ColdChainSlot>())
        {
            var (from, until) = Window(slot);
            if (local >= from && local < until)
            {
                return slot;
            }
        }

        return null;
    }

    /// <summary>The UTC start and end of a slot's window on a local date.</summary>
    public static (DateTimeOffset From, DateTimeOffset Until) WindowUtc(DateOnly date, ColdChainSlot slot)
    {
        var (from, until) = Window(slot);
        var day = HospitalClock.StartOfDayUtc(date);
        return (day + from.ToTimeSpan(), day + until.ToTimeSpan());
    }

    /// <summary>The windows that ended after <paramref name="after"/> and at or before <paramref name="now"/>, oldest first.</summary>
    public static IEnumerable<(DateOnly Date, ColdChainSlot Slot, DateTimeOffset From, DateTimeOffset Until)> EndedBetween(DateTimeOffset after, DateTimeOffset now)
    {
        var first = HospitalClock.ToLocalDate(after);
        var last = HospitalClock.ToLocalDate(now);
        for (var date = first; date <= last; date = date.AddDays(1))
        {
            foreach (var slot in Enum.GetValues<ColdChainSlot>())
            {
                var (from, until) = WindowUtc(date, slot);
                if (until > after && until <= now)
                {
                    yield return (date, slot, from, until);
                }
            }
        }
    }
}

/// <summary>
/// Data logger keys: <c>ccl_{unitId:N}.{secret}</c>, sent in the <c>X-Device-Key</c> header as the patient monitors' are.
/// The unit id lets the server find the unit without searching by secret; the whole key is hashed (SHA-256) and compared in
/// constant time.
/// </summary>
public static class ColdChainLoggerKeys
{
    public const string Prefix = "ccl_";
    public const int MaxLength = 128;

    public static string Create(Guid unitId) => $"{Prefix}{unitId:N}.{SecretTokens.NewOpaqueToken(32)}";

    public static string Hash(string key) => SecretTokens.Hash(key);

    public static bool TryGetUnitId(string? key, out Guid unitId)
    {
        unitId = Guid.Empty;
        if (string.IsNullOrEmpty(key) || key.Length > MaxLength || !key.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var dot = key.IndexOf('.', StringComparison.Ordinal);
        return dot == Prefix.Length + 32 && dot < key.Length - 1 && Guid.TryParseExact(key.AsSpan(Prefix.Length, 32), "N", out unitId);
    }

    public static bool Verify(string? key, string? storedHash) =>
        !string.IsNullOrEmpty(key) && key.Length <= MaxLength && !string.IsNullOrEmpty(storedHash) && SecretTokens.FixedTimeEquals(storedHash, Hash(key));
}
