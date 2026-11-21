using System.Globalization;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Adjustments;
using HyFib.HealthCare360.Modules.SupplyChain.Features.ColdChain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Purchase;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;

namespace HyFib.HealthCare360.Modules.SupplyChain.Services;

/// <summary>An alert about a cold-chain unit, delivered after the save to the store's in-charge (or whoever manages cold chain).</summary>
internal sealed record ColdChainAlert(Guid FacilityId, Guid? InChargeUserId, string Title, string Body, string Severity);

/// <summary>A batch an excursion held, as a decision about it needs it: the hold, the batch, the excursion, its unit's name and every cold-chain hold on the batch.</summary>
internal sealed record HeldBatch(ColdChainBatchHold Hold, StockBatch Batch, ColdChainExcursion Excursion, string UnitName, IReadOnlyList<ColdChainBatchHold> Holds);

/// <summary>
/// The cold-chain temperature log (INV, PH-04): readings entered twice a day or sent by a unit's logger, judged against the
/// unit's range; an excursion alerts the store's in-charge with the cold-chain items stored there and holds the cold-chain
/// stock in the store until each batch is decided (usable with a second person's approval, or discarded), and the daily
/// register shows each day's readings, the two checks taken or missed, and the excursions with what was done about them.
/// </summary>
public sealed class ColdChainService(
    HospitalDbContext db,
    IOutbox outbox,
    ICurrentUser current,
    IAuditLogger audit,
    TimeProvider time,
    StockService stock,
    AdjustmentService adjustments,
    ColdChainReleaseApprovals releases)
{
    internal const string AlertType = "supplychain.cold-chain-alert";

    /// <summary>A manual reading may be entered up to this long after it was taken (a night reading entered at handover).</summary>
    public static readonly TimeSpan ManualBackdateLimit = TimeSpan.FromHours(12);

    public const int MaxLoggerBatch = 500;

    // What this service did in the current transaction, kept to its end: the (store, item) locks it took (an upload that
    // starts several excursions, or finds several in readings sent late, takes each lock once), and the excursions it held
    // again (one upload holds an excursion again, and alerts it, once).
    private readonly HashSet<(Guid StoreId, Guid ItemId)> _locked = [];
    private readonly HashSet<Guid> _heldAgain = [];
    private Guid? _stateOf;

    // The advisory lock space of a unit's readings, apart from the (store, item) keys of stock movements.
    private static readonly Guid UnitLockSpace = new("c01dc4a1-7e57-4c4a-9b1e-0000000000cc");

    // ------------------------------------------------------------------ units

    /// <summary>
    /// Adds or changes a unit. Taken out of use (<c>isActive</c> false), always with why and where its stock went; while an
    /// excursion is open on it, the excursion ends at that moment (<see cref="ColdStorageUnit.TakeOutOfUse"/>): one
    /// transaction, under the unit's lock, as its readings take it, so no reading widens or ends the excursion meanwhile.
    /// </summary>
    public async Task<Result<Guid>> SaveUnitAsync(Guid? id, SaveColdStorageUnitRequest request, CancellationToken ct)
    {
        var store = await db.Set<Store>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.StoreId, ct);
        if (store is null || !store.IsActive)
        {
            return Error.Field("storeId", "Choose an active store of this facility.");
        }

        var code = request.Code.Trim().ToUpperInvariant();
        if (await db.Set<ColdStorageUnit>().AnyAsync(u => u.Code == code && u.Id != id, ct))
        {
            return Error.Conflict("cold_chain.duplicate_code", $"Unit code {code} is already used.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        ColdStorageUnit unit;
        string? rangeBefore = null;
        if (id is { } existing)
        {
            var found = await LockedUnitAsync(existing, anyFacility: false, ct);
            if (found is null)
            {
                return Error.NotFound(nameof(ColdStorageUnit), existing);
            }

            unit = found;
            rangeBefore = unit.RangeWords();
            if (request.Version is { } version)
            {
                db.SetExpectedVersion(unit, version);
            }
        }
        else
        {
            unit = new ColdStorageUnit { FacilityId = store.FacilityId };
            db.Add(unit);
        }

        var (defaultMin, defaultMax) = ColdStorageUnit.DefaultRange(request.Kind);
        unit.StoreId = store.Id;
        unit.Code = code;
        unit.Name = request.Name.Trim();
        unit.Kind = request.Kind;
        unit.MinCelsius = request.MinCelsius ?? defaultMin;
        unit.MaxCelsius = request.MaxCelsius ?? defaultMax;
        var valid = unit.Validate();
        if (valid.IsFailure)
        {
            return valid.Error!;
        }

        var inUse = await SetInUseAsync(unit, request, isNew: id is null, ct);
        if (inUse.IsFailure)
        {
            return inUse.Error!;
        }

        // A wider range lets warmer (or colder) readings pass without an alert: who changed it, and from what, is kept.
        if (rangeBefore is not null && rangeBefore != unit.RangeWords())
        {
            audit.Add(new AuditEntry(AuditCategories.Admin, "inventory.cold_chain_range_changed",
                $"{unit.Code} {unit.Name}: allowed {unit.RangeWords()} (was {rangeBefore})")
            {
                EntityType = nameof(ColdStorageUnit),
                EntityId = unit.Id.ToString(),
                Severity = AuditSeverity.Warning,
            });
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return unit.Id;
    }

    /// <summary>
    /// Puts the unit in use, or takes it out of use, as asked: taken out of use, it needs why and where its stock went
    /// (<see cref="ColdStorageUnit.TakeOutOfUse"/>). Taken out of use while an excursion is open on it (a failed unit, its stock
    /// moved), the excursion ends at that moment, with the reason and who gave it kept on it, audited at Critical: the batches
    /// it held can then be decided as for any excursion ended, and stock received into the store is no longer held under it.
    /// Taken out of use otherwise, it is audited at Warning, with the reason: its checks are no longer alerted, and what it
    /// reads meanwhile holds nothing. Back in use, it starts clean (<see cref="ColdStorageUnit.PutBackInUse"/>).
    /// </summary>
    private async Task<Result> SetInUseAsync(ColdStorageUnit unit, SaveColdStorageUnitRequest request, bool isNew, CancellationToken ct)
    {
        // To the second, as readings are kept: a reading entered now, just after the unit went out of use, is taken while it
        // is out of use, not a moment before.
        var now = ToSecond(time.GetUtcNow());
        if (request.IsActive)
        {
            unit.PutBackInUse(now);
            return Result.Success();
        }

        var wasInUse = unit.IsActive && !isNew;
        var openId = unit.OpenExcursionId;
        var open = openId is null ? null : await db.Set<ColdChainExcursion>().FirstOrDefaultAsync(e => e.Id == openId, ct);
        var reason = string.IsNullOrWhiteSpace(request.OutOfUseReason) ? null : request.OutOfUseReason.Trim();
        var taken = unit.TakeOutOfUse(open, reason, current.UserId, current.DisplayName ?? current.UserName ?? "Unknown", now);
        if (taken.IsFailure)
        {
            return taken;
        }

        if (open is not null)
        {
            var excursionId = open.Id;
            var waiting = await db.Set<ColdChainBatchHold>().CountAsync(h => h.ExcursionId == excursionId && h.Status == ColdChainHoldStatus.Pending, ct);
            var from = HospitalClock.ToLocalTime(open.StartedAt).ToString("dd-MMM HH:mm", CultureInfo.InvariantCulture);
            var to = HospitalClock.ToLocalTime(open.EndedAt ?? now).ToString("dd-MMM HH:mm", CultureInfo.InvariantCulture);
            audit.Add(new AuditEntry(AuditCategories.Clinical, "inventory.cold_chain_unit_out_of_use",
                Fit($"{unit.Code} {unit.Name} taken out of use while out of range: its excursion from {from} ({open.ExtremeWords()}) ends at {to}, "
                    + $"with {waiting} batch(es) it held waiting for a decision. Reason: {open.OutOfUseReason}", 1000))
            {
                EntityType = nameof(ColdStorageUnit),
                EntityId = unit.Id.ToString(),
                Severity = AuditSeverity.Critical,
                Details = new { excursion = open.Id, endedAt = open.EndedAt, waiting },
            });
        }
        else if (wasInUse)
        {
            audit.Add(new AuditEntry(AuditCategories.Admin, "inventory.cold_chain_unit_out_of_use",
                Fit($"{unit.Code} {unit.Name} taken out of use, no excursion open. Reason: {reason}", 1000))
            {
                EntityType = nameof(ColdStorageUnit),
                EntityId = unit.Id.ToString(),
                Severity = AuditSeverity.Warning,
            });
        }

        return Result.Success();
    }

    /// <summary>Issues a data logger key for the unit, shown once; any earlier key stops working.</summary>
    public async Task<Result<ColdChainLoggerKey>> IssueLoggerKeyAsync(Guid unitId, CancellationToken ct)
    {
        var unit = await db.Set<ColdStorageUnit>().FirstOrDefaultAsync(u => u.Id == unitId, ct);
        if (unit is null)
        {
            return Error.NotFound(nameof(ColdStorageUnit), unitId);
        }

        if (!unit.IsActive)
        {
            return Error.Rule("cold_chain.unit_inactive", $"{unit.Name} is not in use.");
        }

        var key = unit.IssueLoggerKey(time.GetUtcNow());
        audit.Add(new AuditEntry(AuditCategories.Admin, "inventory.cold_chain_logger_key", $"{unit.Code} {unit.Name}: a data logger key was issued")
        {
            EntityType = nameof(ColdStorageUnit),
            EntityId = unit.Id.ToString(),
            Severity = AuditSeverity.Warning,
        });
        await db.SaveChangesAsync(ct);
        return new ColdChainLoggerKey(unit.Id, key, ColdChainLoggerPath, ColdChainLoggerHeader);
    }

    public async Task<Result> RevokeLoggerKeyAsync(Guid unitId, CancellationToken ct)
    {
        var unit = await db.Set<ColdStorageUnit>().FirstOrDefaultAsync(u => u.Id == unitId, ct);
        if (unit is null)
        {
            return Error.NotFound(nameof(ColdStorageUnit), unitId);
        }

        unit.RevokeLoggerKey();
        audit.Add(new AuditEntry(AuditCategories.Admin, "inventory.cold_chain_logger_revoked", $"{unit.Code} {unit.Name}: the data logger key was revoked")
        {
            EntityType = nameof(ColdStorageUnit),
            EntityId = unit.Id.ToString(),
        });
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public const string ColdChainLoggerPath = "/api/v1/inventory/cold-chain/logger/readings";
    public const string ColdChainLoggerHeader = "X-Device-Key";

    // ------------------------------------------------------------------ readings

    /// <summary>
    /// A reading taken off the unit's thermometer by the signed-in user, now or up to 12 hours back (a night reading entered
    /// at handover). On a unit out of use too: one taken before it went out of use is a reading sent late, judged against what
    /// the unit held then (it may hold the stock again: <see cref="RecordMissedAsync"/>); one taken since is kept, marked so,
    /// and holds nothing, but alerts when out of range (<see cref="AlertWhileOutOfUseAsync"/>).
    /// </summary>
    public async Task<Result<TemperatureReadingRecorded>> RecordManualAsync(Guid unitId, RecordTemperatureRequest request, CancellationToken ct)
    {
        // One transaction, under the unit's lock (its readings one at a time: LockedUnitAsync); the stock an excursion holds
        // is held under the locks stock movements take (QuarantineAsync).
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var unit = await LockedUnitAsync(unitId, anyFacility: false, ct);
        if (unit is null)
        {
            return Error.NotFound(nameof(ColdStorageUnit), unitId);
        }

        var now = time.GetUtcNow();
        var takenAt = ToSecond(request.TakenAt ?? now);
        if (takenAt > now.AddMinutes(5))
        {
            return Error.Field("takenAt", "A reading can't be taken in the future.");
        }

        if (takenAt < now - ManualBackdateLimit)
        {
            return Error.Field("takenAt", "Enter a reading within 12 hours of taking it; an older one is a note in the register, not a reading.");
        }

        var reading = TemperatureReading.For(unit, takenAt, request.Celsius, TemperatureSource.Manual, now);
        reading.RecordedByUserId = current.UserId;
        reading.RecordedByName = current.DisplayName ?? current.UserName;
        reading.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        var excursion = await RecordAsync(unit, reading, [], ct);
        await AlertWhileOutOfUseAsync(unit, [reading], ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new TemperatureReadingRecorded(
            reading.Id, reading.Celsius, reading.OutOfRange, unit.RangeWords(), reading.WhileOutOfUse ? null : excursion?.Id ?? unit.OpenExcursionId, reading.WhileOutOfUse);
    }

    /// <summary>
    /// Readings sent by a unit's data logger (its own key, checked by the caller; anonymous at the HTTP level), also while the
    /// unit is out of use: those taken before it went out of use are readings sent late, each judged against what the unit
    /// held then (<see cref="RecordAsync"/>), and those taken while it was out of use are kept, marked so, holding nothing but
    /// alerted when out of range (<see cref="AlertWhileOutOfUseAsync"/>). Resent readings are skipped.
    /// </summary>
    public async Task<Result<LoggerUploadResult>> RecordFromLoggerAsync(ColdStorageUnit unit, IReadOnlyList<LoggerReadingInput> readings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(readings);

        // One transaction, under the unit's lock (LockedUnitAsync), the unit read again under it: the key was checked on the
        // unit as it was before, and it may have been taken out of use, or put back in use, since. The stock an excursion holds
        // is held under the locks stock movements take (QuarantineAsync).
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var locked = await LockedUnitAsync(unit.Id, anyFacility: true, ct);
        if (locked is null)
        {
            return Error.NotFound(nameof(ColdStorageUnit), unit.Id);
        }

        unit = locked;
        var now = time.GetUtcNow();
        var rejected = new List<string>();
        var duplicates = 0;
        // A logger reports to the second; kept so, a batch resent after a lost reply matches what was stored (the database
        // keeps microseconds, a .NET time ticks of 100 ns).
        var inputs = readings.Select(r => r with { TakenAt = ToSecond(r.TakenAt) }).ToList();
        var times = inputs.Select(r => r.TakenAt).Distinct().ToList();
        var unitId = unit.Id;
        var known = (await db.Set<TemperatureReading>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(r => r.UnitId == unitId && r.Source == TemperatureSource.Logger && times.Contains(r.TakenAt))
                .Select(r => r.TakenAt)
                .ToListAsync(ct))
            .ToHashSet();
        var accepted = new List<TemperatureReading>();
        foreach (var input in inputs.OrderBy(r => r.TakenAt))
        {
            if (input.TakenAt > now.AddMinutes(5) || input.TakenAt < now.AddDays(-7))
            {
                rejected.Add($"{input.TakenAt:O}: a reading is taken within the last 7 days, and not in the future.");
                continue;
            }

            if (input.Celsius is < -100 or > 100)
            {
                rejected.Add($"{input.TakenAt:O}: {input.Celsius} °C is not a temperature a refrigerator or freezer reads.");
                continue;
            }

            if (!known.Add(input.TakenAt))
            {
                duplicates++;
                continue;
            }

            var reading = TemperatureReading.For(unit, input.TakenAt, input.Celsius, TemperatureSource.Logger, now);
            reading.RecordedByName = "Data logger";
            accepted.Add(reading);
        }

        // In time order, each reading knowing those after it: an excursion found in readings sent late ends at the first one
        // back in range, which may come later in the same upload.
        for (var i = 0; i < accepted.Count; i++)
        {
            await RecordAsync(unit, accepted[i], accepted[(i + 1)..], ct);
        }

        await AlertWhileOutOfUseAsync(unit, accepted, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new LoggerUploadResult(accepted.Count, duplicates, rejected);
    }

    /// <summary>
    /// Readings taken while the unit was out of use (<see cref="TemperatureReading.WhileOutOfUse"/>), just recorded: kept in
    /// the register, they hold nothing and open no excursion (the unit's stock was moved, its reason said where), but one out
    /// of range says anything still in the unit is exposed: a unit taken out of use by mistake, or to quiet its alerts, with
    /// stock in it. The in-charge is alerted, critical, and it is audited, once for each run of such readings out of range:
    /// the first of the unit's time out of use, or the first after one of them back in range (a unit unplugged to defrost,
    /// its logger reporting every few minutes, alerts once, not with every reading), and once an upload.
    /// </summary>
    private async Task AlertWhileOutOfUseAsync(ColdStorageUnit unit, IReadOnlyList<TemperatureReading> recorded, CancellationToken ct)
    {
        var taken = recorded.Where(r => r.WhileOutOfUse).OrderBy(r => r.TakenAt).ToList();
        if (!taken.Exists(r => r.OutOfRange) || unit.OutOfUseFrom is not { } from)
        {
            return;
        }

        // The reading of the same time out of use stored just before these (this upload's are not saved yet): out of range,
        // the first of these out of range carries on its run, already alerted.
        var unitId = unit.Id;
        var first = taken[0].TakenAt;
        var before = await db.Set<TemperatureReading>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(r => r.UnitId == unitId && r.WhileOutOfUse && r.TakenAt >= from && r.TakenAt < first)
            .OrderByDescending(r => r.TakenAt)
            .Select(r => (bool?)r.OutOfRange)
            .FirstOrDefaultAsync(ct);
        var carriedOn = before == true;
        TemperatureReading? starts = null;
        foreach (var reading in taken)
        {
            if (reading.OutOfRange && !carriedOn)
            {
                starts ??= reading;
            }

            carriedOn = reading.OutOfRange;
        }

        if (starts is null)
        {
            return;
        }

        var outOfRange = taken.Where(r => r.OutOfRange).ToList();
        var extreme = ColdChainExcursion.ExtremeWords(outOfRange.Min(r => r.Celsius), outOfRange.Max(r => r.Celsius), unit.MinCelsius, unit.MaxCelsius);
        var store = await StoreOfAsync(unit, ct);
        var at = HospitalClock.ToLocalTime(starts.TakenAt).ToString("dd-MMM HH:mm", CultureInfo.InvariantCulture);
        var since = HospitalClock.ToLocalTime(from).ToString("dd-MMM HH:mm", CultureInfo.InvariantCulture);
        var period = unit.OutOfUseUntil is { } back
            ? $"was out of use from {since} to {HospitalClock.ToLocalTime(back).ToString("dd-MMM HH:mm", CultureInfo.InvariantCulture)}"
            : $"has been out of use since {since}";
        outbox.Enqueue(AlertType, new ColdChainAlert(unit.FacilityId, store.InChargeUserId,
            $"Temperature out of range while out of use: {unit.Name}, {store.Name}",
            Fit($"{ColdStorageUnit.Celsius(starts.Celsius)} at {at} ({starts.Source.ToString().ToLowerInvariant()}), allowed {unit.RangeWords()}"
                + (outOfRange.Count > 1 ? $"; {outOfRange.Count} readings out of range, {extreme}" : string.Empty)
                + $". {unit.Name} {period}: a reading taken while it is out of use holds nothing. If any stock is still in it, it is exposed: "
                + "move it to a working unit, put its batches on hold (Stock, the batch's Put on hold) and decide whether they can be used.", 1000),
            "critical"), unit.FacilityId);
        audit.Add(new AuditEntry(AuditCategories.Clinical, "inventory.cold_chain_out_of_use_reading",
            Fit($"{unit.Code} {unit.Name}: {ColdStorageUnit.Celsius(starts.Celsius)} at {at}, allowed {unit.RangeWords()}, taken while it {period}"
                + (outOfRange.Count > 1 ? $" ({outOfRange.Count} readings out of range, {extreme})" : string.Empty), 1000))
        {
            EntityType = nameof(ColdStorageUnit),
            EntityId = unit.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { outOfUseFrom = from, outOfUseUntil = unit.OutOfUseUntil, readings = outOfRange.Count },
        });
    }

    /// <summary>
    /// Adds a reading and moves the unit's excursion: an excursion that starts holds the cold-chain stock in the store and is
    /// alerted; a reading sent late that was out of range when nobody knew records the excursion missed, which holds and
    /// alerts as a live one does (<see cref="RecordMissedAsync"/>). Returns the excursion the reading started or was found in.
    /// </summary>
    /// <param name="later">The readings of the same upload taken after this one, in time order.</param>
    private async Task<ColdChainExcursion?> RecordAsync(ColdStorageUnit unit, TemperatureReading reading, IReadOnlyList<TemperatureReading> later, CancellationToken ct)
    {
        db.Add(reading);
        var open = unit.OpenExcursionId is { } openId
            ? db.Set<ColdChainExcursion>().Local.FirstOrDefault(e => e.Id == openId)
              ?? await db.Set<ColdChainExcursion>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(e => e.Id == openId, ct)
            : null;
        var started = unit.Record(reading, open);
        if (started is null)
        {
            return unit.IsMissedExcursion(reading, open) ? await RecordMissedAsync(unit, reading, later, ct) : null;
        }

        var store = await StoreOfAsync(unit, ct);
        var atRisk = await ItemsAtRiskAsync(unit.StoreId, null, ct);
        started.ItemsAtRisk = Fit(atRisk.Count == 0 ? "No cold-chain item with stock in the store." : string.Join("; ", atRisk), 2000);
        db.Add(started);

        // The stock is held as the excursion starts, so nothing is issued from it before a decision (every path that starts an
        // excursion, a manual reading or a logger's upload, comes through here). The alert's list of items is capped; this is not.
        var holds = await QuarantineAsync(unit, started, null, ct);
        var local = HospitalClock.ToLocalTime(reading.TakenAt);
        outbox.Enqueue(AlertType, new ColdChainAlert(unit.FacilityId, store.InChargeUserId,
            $"Temperature out of range: {unit.Name}, {store.Name}",
            Fit($"{ColdStorageUnit.Celsius(reading.Celsius)} at {local.ToString("dd-MMM HH:mm", CultureInfo.InvariantCulture)} ({reading.Source.ToString().ToLowerInvariant()}), "
                + $"allowed {unit.RangeWords()}. {holds} cold-chain batch(es) blocked from issue until each is decided: usable (with evidence and a second person's approval, once the unit is back in range) or discard. "
                + $"Cold-chain items stored there: {started.ItemsAtRisk} Check the unit, move the stock if needed, and record what was done.", 1000),
            "critical"), unit.FacilityId);
        audit.Add(new AuditEntry(AuditCategories.Clinical, "inventory.cold_chain_excursion",
            $"{unit.Code} {unit.Name}: {ColdStorageUnit.Celsius(reading.Celsius)}, allowed {unit.RangeWords()}")
        {
            EntityType = nameof(ColdStorageUnit),
            EntityId = unit.Id.ToString(),
            Severity = AuditSeverity.Warning,
        });
        return started;
    }

    /// <summary>
    /// A reading sent late (a logger's readings buffered through an outage, a night reading entered at handover) that was out
    /// of range outside the open excursion (<see cref="ColdStorageUnit.IsMissedExcursion"/>). Within an excursion already
    /// recorded it widens that one, and if it shows that excursion worse than recorded after a batch it held was decided
    /// usable (or a release waits), holds those batches again (<see cref="HoldAgainAsync"/>). Otherwise the excursion missed
    /// is recorded over its span, from this reading to the first back in range after it, and holds the cold-chain batches that
    /// were in the store then (received before it ended), with a critical alert, as a live excursion does; the alert names the
    /// extreme the upload shows within the span (its later readings are folded in next, without an alert of their own), and
    /// it and the excursion list the cold-chain stock that has left the store since it began, which it cannot hold.
    /// </summary>
    /// <param name="later">The readings of the same upload taken after this one, in time order.</param>
    private async Task<ColdChainExcursion> RecordMissedAsync(ColdStorageUnit unit, TemperatureReading reading, IReadOnlyList<TemperatureReading> later, CancellationToken ct)
    {
        var unitId = unit.Id;
        var at = reading.TakenAt;
        var covering = db.Set<ColdChainExcursion>().Local.Where(e => e.UnitId == unitId && e.Covers(at)).MaxBy(e => e.StartedAt)
            ?? await db.Set<ColdChainExcursion>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(e => e.UnitId == unitId && e.StartedAt <= at && (e.EndedAt == null || e.EndedAt >= at))
                .OrderByDescending(e => e.StartedAt)
                .FirstOrDefaultAsync(ct);
        if (covering is not null)
        {
            // Compared with what was recorded before it is folded in: worse, a decision made on the excursion as it was is not
            // a decision about what happened.
            var worsened = covering.IsWorsenedBy(reading);
            covering.Include(reading);
            if (worsened)
            {
                await HoldAgainAsync(unit, covering, reading, later, ct);
            }

            return covering;
        }

        var endedAt = await MissedEndAsync(unit, reading, later, ct);
        var missed = ColdChainExcursion.Missed(unit, reading, endedAt);
        var store = await StoreOfAsync(unit, ct);
        var atRisk = await ItemsAtRiskAsync(unit.StoreId, endedAt, ct);
        missed.ItemsAtRisk = Fit(atRisk.Count == 0 ? "No cold-chain item with stock in the store." : string.Join("; ", atRisk), 2000);
        db.Add(missed);

        var holds = await QuarantineAsync(unit, missed, endedAt, ct);
        var movedOut = await StockMovedOutAsync(unit.StoreId, missed.StartedAt, endedAt, [], ct);
        missed.StockMovedOut = movedOut.Count == 0 ? null : Fit(string.Join("; ", movedOut), 2000);
        var from = HospitalClock.ToLocalTime(missed.StartedAt).ToString("dd-MMM HH:mm", CultureInfo.InvariantCulture);
        var to = HospitalClock.ToLocalTime(endedAt).ToString("dd-MMM HH:mm", CultureInfo.InvariantCulture);
        var inSpan = later.Where(r => r.OutOfRange && missed.Covers(r.TakenAt)).Select(r => r.Celsius).ToList();
        var extreme = missed.ExtremeWords(inSpan.Append(missed.LowestCelsius).Min(), inSpan.Append(missed.HighestCelsius).Max());
        outbox.Enqueue(AlertType, new ColdChainAlert(unit.FacilityId, store.InChargeUserId,
            $"Temperature out of range (found late): {unit.Name}, {store.Name}",
            Fit($"{ColdStorageUnit.Celsius(reading.Celsius)} at {from} ({reading.Source.ToString().ToLowerInvariant()}, sent late): out of range from {from} until {to}, "
                + $"{extreme}, allowed {unit.RangeWords()}. {holds} cold-chain batch(es) that were in the store then are blocked from issue until each is decided: usable "
                + "(with evidence and a second person's approval) or discard. "
                + MovedOutWords(missed.StockMovedOut)
                + $"Cold-chain items stored there: {missed.ItemsAtRisk} Find out what happened, and record what was done.", 1000),
            "critical"), unit.FacilityId);
        audit.Add(new AuditEntry(AuditCategories.Clinical, "inventory.cold_chain_excursion",
            $"{unit.Code} {unit.Name}: {ColdStorageUnit.Celsius(reading.Celsius)} from {from} until {to}, {extreme}, allowed {unit.RangeWords()}, found in readings sent late")
        {
            EntityType = nameof(ColdStorageUnit),
            EntityId = unit.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { excursion = missed.Id, foundLate = true, movedOut = movedOut.Count },
        });
        return missed;
    }

    /// <summary>
    /// A reading sent late showed <paramref name="excursion"/>, already recorded, worse than it was recorded (it has been folded
    /// in). If a batch the excursion held was decided usable, or a release of one waits for a second person, that decision was
    /// made on less than happened: each batch decided usable that still has stock is held again for a new decision
    /// (<see cref="ColdChainBatchHold.Reopen"/>, audited at Critical), a release waiting is refused when approved (the
    /// excursion it was asked on changed: <see cref="ColdChainReleaseApprovals"/>), and the in-charge is alerted, critical, with
    /// the new extreme, the batches held again, those already used up and the cold-chain stock that has left the store since
    /// the excursion began. With every batch still waiting for its decision, or discarded, the reading only widens it.
    /// </summary>
    /// <param name="later">
    /// The readings of the same upload taken after this one: those within the excursion are folded into it next, without a
    /// second alert (once in a transaction for an excursion: a used-up batch or a release waiting would otherwise alert it
    /// again with each worse reading), so the alert names the extreme they make with this one.
    /// </param>
    private async Task HoldAgainAsync(
        ColdStorageUnit unit, ColdChainExcursion excursion, TemperatureReading reading, IReadOnlyList<TemperatureReading> later, CancellationToken ct)
    {
        InCurrentTransaction();
        if (!_heldAgain.Add(excursion.Id))
        {
            return;
        }

        // Under the locks of every batch the excursion held, taken before its holds are read: a release being approved takes the
        // batch's lock too, so it has either committed and is seen here, or waits and then finds the excursion changed.
        var excursionId = excursion.Id;
        var heldBatchIds = await db.Set<ColdChainBatchHold>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(h => h.ExcursionId == excursionId)
            .Select(h => h.BatchId)
            .ToListAsync(ct);
        if (heldBatchIds.Count == 0)
        {
            return;
        }

        var keys = await db.Set<StockBatch>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(b => heldBatchIds.Contains(b.Id))
            .Select(b => new { b.StoreId, b.ItemId })
            .ToListAsync(ct);
        await LockOnceAsync(keys.Select(k => (k.StoreId, k.ItemId)), ct);
        var holds = await db.Set<ColdChainBatchHold>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(h => h.ExcursionId == excursionId)
            .ToListAsync(ct);
        var released = holds.Where(h => h.Status == ColdChainHoldStatus.Released).ToList();
        var waiting = await releases.WaitingAsync([.. holds.Where(h => h.Status == ColdChainHoldStatus.Pending).Select(h => h.Id)], ct);
        if (released.Count == 0 && waiting.Count == 0)
        {
            return;
        }

        var inSpan = later.Where(r => r.OutOfRange && excursion.Covers(r.TakenAt)).Select(r => r.Celsius).ToList();
        var extreme = excursion.ExtremeWords(inSpan.Append(excursion.LowestCelsius).Min(), inSpan.Append(excursion.HighestCelsius).Max());
        var releasedIds = released.Select(h => h.BatchId).ToList();
        var batches = await db.Set<StockBatch>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(b => releasedIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, ct);
        var heldAgain = new List<string>();
        var usedUp = new List<string>();
        foreach (var hold in released.OrderBy(h => h.ItemName).ThenBy(h => h.BatchNumber))
        {
            var batch = batches[hold.BatchId];
            var words = $"{hold.ItemName} batch {hold.BatchNumber}";
            if (batch.QuantityOnHand <= 0)
            {
                usedUp.Add(words);
                continue;
            }

            var (decidedBy, evidence) = (hold.DecidedByName, hold.Evidence);
            hold.Reopen(batch);
            heldAgain.Add($"{words} ({StockErrors.Format(batch.QuantityOnHand)} on hand)");
            audit.Add(new AuditEntry(AuditCategories.Data, "stock_batch.cold_chain_reheld",
                Fit($"{words} ({StockErrors.Format(batch.QuantityOnHand)} on hand) held again: a reading sent late shows the excursion {extreme}, "
                    + $"worse than when {decidedBy} approved it as usable ({evidence}). {hold.Reason}", 1000))
            {
                EntityType = nameof(StockBatch),
                EntityId = batch.Id.ToString(),
                Severity = AuditSeverity.Critical,
                Details = new { excursion = excursion.Id, unit = unit.Id, reading = reading.Celsius, decidedBy, evidence },
            });
        }

        var movedOut = await StockMovedOutAsync(unit.StoreId, excursion.StartedAt, excursion.EndedAt ?? time.GetUtcNow(), heldBatchIds, ct);
        excursion.StockMovedOut = movedOut.Count == 0 ? null : Fit(string.Join("; ", movedOut), 2000);
        var store = await StoreOfAsync(unit, ct);
        var taken = HospitalClock.ToLocalTime(reading.TakenAt).ToString("dd-MMM HH:mm", CultureInfo.InvariantCulture);
        var from = HospitalClock.ToLocalTime(excursion.StartedAt).ToString("dd-MMM HH:mm", CultureInfo.InvariantCulture);
        var to = excursion.EndedAt is { } ended ? HospitalClock.ToLocalTime(ended).ToString("dd-MMM HH:mm", CultureInfo.InvariantCulture) : "now";
        outbox.Enqueue(AlertType, new ColdChainAlert(unit.FacilityId, store.InChargeUserId,
            $"Temperature out of range (found late): {unit.Name}, {store.Name}",
            Fit($"{ColdStorageUnit.Celsius(reading.Celsius)} at {taken} ({reading.Source.ToString().ToLowerInvariant()}, sent late), during the excursion from {from} to {to}: "
                + $"it was {extreme}, worse than recorded when its batches were decided. "
                + (heldAgain.Count == 0 ? string.Empty : $"Blocked from issue again until decided anew: {string.Join("; ", heldAgain)}. ")
                + (usedUp.Count == 0 ? string.Empty : $"Decided usable and already used up: {string.Join("; ", usedUp)}. ")
                + (waiting.Count == 0 ? string.Empty : $"{waiting.Count} release(s) waiting for approval will be refused: ask again. ")
                + MovedOutWords(excursion.StockMovedOut)
                + "Find out what happened, and record what was done.", 1000),
            "critical"), unit.FacilityId);
        audit.Add(new AuditEntry(AuditCategories.Clinical, "inventory.cold_chain_excursion",
            Fit($"{unit.Code} {unit.Name}: {ColdStorageUnit.Celsius(reading.Celsius)} at {taken}, sent late, within the excursion from {from} to {to}, now {extreme}: "
                + $"{heldAgain.Count} batch(es) held again, {usedUp.Count} already used up", 1000))
        {
            EntityType = nameof(ColdStorageUnit),
            EntityId = unit.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { excursion = excursion.Id, foundLate = true, worsened = true, heldAgain = heldAgain.Count, usedUp = usedUp.Count, waiting = waiting.Count, movedOut = movedOut.Count },
        });
    }

    /// <summary>The alert's words for the stock that left the store, shortened (the excursion keeps the whole list); none when none did.</summary>
    private static string MovedOutWords(string? movedOut) =>
        movedOut is null ? string.Empty : $"Already left the store, not held: {Fit(movedOut, 400)} Block it where it went. ";

    /// <summary>
    /// The cold-chain stock that left a store since <paramref name="since"/>, from the stock ledger: issued, sold, dispensed,
    /// used or transferred out, by item, batch and where it went ("Insulin glargine batch G12: 2 PEN transferred to Ward 3
    /// store (TRF-0042)"), of the batches the store had before <paramref name="receivedBefore"/> or an excursion held
    /// (<paramref name="heldBatchIds"/>). Up to 40 lines.
    /// </summary>
    internal async Task<List<string>> StockMovedOutAsync(
        Guid storeId, DateTimeOffset since, DateTimeOffset receivedBefore, IReadOnlyCollection<Guid> heldBatchIds, CancellationToken ct)
    {
        var held = heldBatchIds.ToList();
        var moves = await (
                from e in db.Set<StockLedgerEntry>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                join b in db.Set<StockBatch>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on e.BatchId equals b.Id
                join i in db.Set<Item>() on e.ItemId equals i.Id
                where e.StoreId == storeId && e.OccurredAt >= since && i.IsColdChain
                      && (e.MovementType == StockMovementType.Issue || e.MovementType == StockMovementType.Sale || e.MovementType == StockMovementType.Dispense
                          || e.MovementType == StockMovementType.Consumption || e.MovementType == StockMovementType.TransferOut)
                      && (b.CreatedAt < receivedBefore || held.Contains(b.Id))
                orderby e.OccurredAt
                select new { i.Name, i.BaseUnit, e.BatchNumber, e.MovementType, e.CounterpartStoreId, e.ReferenceNumber, e.Quantity })
            .Take(1000)
            .ToListAsync(ct);
        if (moves.Count == 0)
        {
            return [];
        }

        var storeIds = moves.Where(m => m.CounterpartStoreId is not null).Select(m => m.CounterpartStoreId!.Value).Distinct().ToList();
        var stores = storeIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Set<Store>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(s => storeIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return moves
            .GroupBy(m => (m.Name, m.BaseUnit, m.BatchNumber, m.MovementType, m.CounterpartStoreId))
            .OrderBy(g => g.Key.Name, StringComparer.Ordinal)
            .ThenBy(g => g.Key.BatchNumber, StringComparer.Ordinal)
            .Take(40)
            .Select(g =>
            {
                var verb = g.Key.MovementType switch
                {
                    StockMovementType.Sale => "sold",
                    StockMovementType.Dispense => "dispensed",
                    StockMovementType.Consumption => "used",
                    StockMovementType.TransferOut => "transferred",
                    _ => "issued",
                };
                var where = g.Key.CounterpartStoreId is { } to ? $" to {stores.GetValueOrDefault(to) ?? "another store"}" : string.Empty;
                var references = g.Select(m => m.ReferenceNumber).OfType<string>().Where(r => r.Length > 0).Distinct().ToList();
                var cited = references.Count == 0 ? string.Empty : $" ({string.Join(", ", references.Take(3))}{(references.Count > 3 ? ", …" : string.Empty)})";
                return $"{g.Key.Name} batch {g.Key.BatchNumber}: {StockErrors.Format(-g.Sum(m => m.Quantity))} {g.Key.BaseUnit} {verb}{where}{cited}";
            })
            .ToList();
    }

    /// <summary>
    /// When an excursion found late ended: at the first reading back in range after it (later in the same upload, or one
    /// stored), where the next excursion recorded begins, or when the unit was taken out of use after it (its stock moved),
    /// whichever is first.
    /// </summary>
    private async Task<DateTimeOffset> MissedEndAsync(ColdStorageUnit unit, TemperatureReading reading, IReadOnlyList<TemperatureReading> later, CancellationToken ct)
    {
        var unitId = unit.Id;
        var at = reading.TakenAt;
        var inUpload = later.Where(r => !r.OutOfRange && r.TakenAt > at).Select(r => (DateTimeOffset?)r.TakenAt).Min();
        var stored = await db.Set<TemperatureReading>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(r => r.UnitId == unitId && !r.OutOfRange && r.TakenAt > at)
            .MinAsync(r => (DateTimeOffset?)r.TakenAt, ct);
        var nextExcursion = await db.Set<ColdChainExcursion>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(e => e.UnitId == unitId && e.StartedAt > at)
            .MinAsync(e => (DateTimeOffset?)e.StartedAt, ct);
        var localNext = db.Set<ColdChainExcursion>().Local.Where(e => e.UnitId == unitId && e.StartedAt > at).Select(e => (DateTimeOffset?)e.StartedAt).Min();
        var outOfUse = unit.OutOfUseFrom is { } off && off > at ? off : (DateTimeOffset?)null;
        DateTimeOffset?[] ends = [inUpload, stored, nextExcursion, localNext, outOfUse];
        return ends.Where(e => e is not null).Min() ?? unit.LastReadingAt ?? at;
    }

    private async Task<(string Name, Guid? InChargeUserId)> StoreOfAsync(ColdStorageUnit unit, CancellationToken ct)
    {
        var store = await db.Set<Store>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(s => s.Id == unit.StoreId).Select(s => new { s.Name, s.InChargeUserId }).FirstAsync(ct);
        return (store.Name, store.InChargeUserId);
    }

    /// <summary>
    /// Holds every cold-chain batch with stock in the unit's store, whatever else holds it (no cap: the alert's list of items
    /// is shortened, what is held is not), and returns how many it held. For an excursion found late, only the batches the
    /// store had before it ended (<paramref name="receivedBefore"/>). In the reading's transaction, under the (store, item)
    /// locks stock movements take, for the cold-chain items with stock in the store, each once in the transaction: an issue
    /// or a receipt of one waits for the hold, or has committed and is seen by it, so the reading's save does not fail on a
    /// batch one of them changed, and stock received after it is held by the receipt itself (<see cref="StockService"/>).
    /// The items are read again once their locks are taken, and the locks of any new one taken in turn, until no item is new:
    /// a receipt of an item the store had none of, posted with one it had while this waited for that one's lock, has
    /// committed by then (its own look for an open excursion came before this one was saved) and is held here. The batches
    /// and their holds are saved with the reading.
    /// </summary>
    private async Task<int> QuarantineAsync(ColdStorageUnit unit, ColdChainExcursion excursion, DateTimeOffset? receivedBefore, CancellationToken ct)
    {
        var storeId = unit.StoreId;
        var stocked = new List<Guid>();
        var fresh = await StockedColdChainItemsAsync(storeId, receivedBefore, ct);
        while (fresh.Count > 0)
        {
            await LockOnceAsync(fresh.Select(itemId => (storeId, itemId)), ct);
            stocked.AddRange(fresh);
            fresh = [.. (await StockedColdChainItemsAsync(storeId, receivedBefore, ct)).Except(stocked)];
        }

        if (stocked.Count == 0)
        {
            return 0;
        }

        var rows = await (
                from b in db.Set<StockBatch>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                join i in db.Set<Item>() on b.ItemId equals i.Id
                where b.StoreId == storeId && b.QuantityOnHand > 0 && i.IsColdChain && stocked.Contains(b.ItemId)
                      && (receivedBefore == null || b.CreatedAt < receivedBefore)
                orderby i.Name, b.ExpiryDate
                select new { Batch = b, i.Name, i.IsColdChain })
            .ToListAsync(ct);
        var excursionId = excursion.Id;
        var alreadyHeld = db.Set<ColdChainBatchHold>().Local.Where(h => h.ExcursionId == excursionId).Select(h => h.BatchId).ToHashSet();
        var holds = excursion.Quarantine(unit.Name, rows.Select(r => new ColdChainCandidate(r.Batch, r.Name, r.IsColdChain)), alreadyHeld, foundLate: receivedBefore is not null);
        foreach (var hold in holds)
        {
            db.Add(hold);
            audit.Add(new AuditEntry(AuditCategories.Data, "stock_batch.cold_chain_blocked",
                Fit($"{hold.ItemName} batch {hold.BatchNumber} ({StockErrors.Format(hold.QuantityAtHold)} on hand) blocked: {hold.Reason}", 1000))
            {
                EntityType = nameof(StockBatch),
                EntityId = hold.BatchId.ToString(),
                Severity = AuditSeverity.Warning,
                Details = new { excursion = excursion.Id, unit = unit.Id },
            });
        }

        return holds.Count;
    }

    /// <summary>The cold-chain items with stock in a store (for an excursion found late, in batches it had before <paramref name="receivedBefore"/>).</summary>
    private Task<List<Guid>> StockedColdChainItemsAsync(Guid storeId, DateTimeOffset? receivedBefore, CancellationToken ct) => (
            from b in db.Set<StockBatch>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            join i in db.Set<Item>() on b.ItemId equals i.Id
            where b.StoreId == storeId && b.QuantityOnHand > 0 && i.IsColdChain && (receivedBefore == null || b.CreatedAt < receivedBefore)
            select b.ItemId)
        .Distinct()
        .ToListAsync(ct);

    /// <summary>
    /// Takes the (store, item) locks stock movements take (<see cref="StockService.LockAsync"/>), in one ordered pass, leaving
    /// out those this service already took in the current transaction.
    /// </summary>
    private async Task LockOnceAsync(IEnumerable<(Guid StoreId, Guid ItemId)> keys, CancellationToken ct)
    {
        InCurrentTransaction();
        var fresh = keys.Distinct().Where(key => !_locked.Contains(key)).ToList();
        if (fresh.Count == 0)
        {
            return;
        }

        await stock.LockAsync(fresh, ct);
        _locked.UnionWith(fresh);
    }

    /// <summary>Forgets what this service did in an earlier transaction (the locks it took, the excursions it held again).</summary>
    private void InCurrentTransaction()
    {
        var transaction = db.Database.CurrentTransaction?.TransactionId;
        if (transaction != _stateOf)
        {
            _locked.Clear();
            _heldAgain.Clear();
            _stateOf = transaction;
        }
    }

    /// <summary>
    /// The unit, under its own lock until the caller's transaction ends (<see cref="UnitLockKey"/>): a unit's readings, a
    /// manual one or a logger's upload, and its being taken out of use, are recorded one at a time, each seeing the unit and
    /// its excursions as the one before left them (two read together would each fold their reading into the excursion as
    /// they found it, and the second save would undo the first's). Read after the lock is taken, afresh: a copy tracked from
    /// before it (the logger's key check) may have changed since. Another facility's unit is not found unless
    /// <paramref name="anyFacility"/> (the anonymous logger, whose key names its unit).
    /// </summary>
    private async Task<ColdStorageUnit?> LockedUnitAsync(Guid unitId, bool anyFacility, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({UnitLockKey(unitId)})", ct);
        if (db.Set<ColdStorageUnit>().Local.FirstOrDefault(u => u.Id == unitId) is { } stale)
        {
            db.Entry(stale).State = EntityState.Detached;
        }

        var units = anyFacility ? db.Set<ColdStorageUnit>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) : db.Set<ColdStorageUnit>();
        return await units.FirstOrDefaultAsync(u => u.Id == unitId, ct);
    }

    /// <summary>The advisory lock key of a unit's readings: one of its own, apart from the (store, item) keys stock movements take.</summary>
    internal static long UnitLockKey(Guid unitId) => StockService.LockKey(UnitLockSpace, unitId);

    /// <summary>
    /// The hold an excursion put on a batch (of the signed-in user's facility: another's is not found), with the batch and every
    /// cold-chain hold on it, tracked; to change the batch, under its (store, item) lock, inside the caller's transaction.
    /// </summary>
    private async Task<Result<HeldBatch>> HoldAsync(Guid excursionId, Guid batchId, bool lockStock, CancellationToken ct)
    {
        var found = await db.Set<ColdChainBatchHold>().AsNoTracking()
            .Where(h => h.ExcursionId == excursionId && h.BatchId == batchId)
            .Join(db.Set<StockBatch>(), h => h.BatchId, b => b.Id, (h, b) => new { b.StoreId, b.ItemId })
            .FirstOrDefaultAsync(ct);
        if (found is null)
        {
            return Error.NotFound(nameof(ColdChainBatchHold), batchId);
        }

        if (lockStock)
        {
            await stock.LockAsync([(found.StoreId, found.ItemId)], ct);
        }

        var holds = await db.Set<ColdChainBatchHold>().Where(h => h.BatchId == batchId).ToListAsync(ct);
        var batch = await db.Set<StockBatch>().FirstAsync(b => b.Id == batchId, ct);
        var excursion = await db.Set<ColdChainExcursion>().AsNoTracking().FirstAsync(e => e.Id == excursionId, ct);
        var unit = await db.Set<ColdStorageUnit>().AsNoTracking().Where(u => u.Id == excursion.UnitId).Select(u => u.Name).FirstOrDefaultAsync(ct) ?? string.Empty;
        return new HeldBatch(holds.Single(h => h.ExcursionId == excursionId), batch, excursion, unit, holds);
    }

    /// <summary>
    /// Decides a held batch usable, with the evidence, once the excursion has ended: a second person is asked to approve, and
    /// only then is the batch released, if nothing else holds it (<see cref="ColdChainReleaseApprovals"/>).
    /// </summary>
    public async Task<Result<ApprovalRequestDto>> AskUsableAsync(Guid excursionId, Guid batchId, string evidence, CancellationToken ct)
    {
        var found = await HoldAsync(excursionId, batchId, lockStock: false, ct);
        return found.IsFailure ? found.Error! : await releases.AskAsync(found.Value, evidence, ct);
    }

    /// <summary>
    /// Decides a held batch is to be discarded: it stays blocked while it has stock, and what is free on it goes to a stock
    /// write-off for approval, as expired stock does (<see cref="AdjustmentService"/>). The decision and the write-off are
    /// saved together or not at all: a decision made meanwhile by someone else (a second discard, a release approved) stands,
    /// and this one is refused with nothing raised.
    /// </summary>
    public async Task<Result<ColdChainDiscarded>> DiscardAsync(Guid excursionId, Guid batchId, string? note, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var found = await HoldAsync(excursionId, batchId, lockStock: true, ct);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (hold, batch, _, _, holds) = found.Value;
        if (hold.Status != ColdChainHoldStatus.Pending)
        {
            return Error.Rule("cold_chain.hold_decided", $"Batch {hold.BatchNumber} is already decided ({hold.Status}).");
        }

        // Stock reserved for an approved indent cannot be written off until it is released: only what is free goes.
        DocumentCreated? writeOff = null;
        if (batch.QuantityAvailable > 0)
        {
            var remarks = Fit($"{hold.Reason}. Discarded.{(string.IsNullOrWhiteSpace(note) ? string.Empty : " " + note.Trim())}", 480);
            var created = await adjustments.CreateAsync(
                new CreateAdjustmentRequest(batch.StoreId, AdjustmentReason.Damage, remarks, [new AdjustmentLineInput(batch.Id, -batch.QuantityAvailable)]), ct);
            if (created.IsFailure)
            {
                return created.Error!;
            }

            writeOff = created.Value;
        }

        var decided = hold.Discard(batch, holds, writeOff?.Id, current.UserId, current.DisplayName ?? current.UserName ?? "Unknown", time.GetUtcNow());
        if (decided.IsFailure)
        {
            return decided.Error!;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, "stock_batch.cold_chain_discarded",
            Fit($"{hold.ItemName} batch {hold.BatchNumber} discarded after the cold-chain excursion{(writeOff is null ? string.Empty : ", write-off " + writeOff.Number)}"
                + (string.IsNullOrWhiteSpace(note) ? string.Empty : $": {note.Trim()}"), 1000))
        {
            EntityType = nameof(StockBatch),
            EntityId = batch.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { excursion = hold.ExcursionId, adjustment = writeOff?.Id },
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("cold_chain.hold_changed", $"Batch {hold.BatchNumber} was decided by someone else meanwhile, so nothing was changed and no write-off was raised.");
        }

        await transaction.CommitAsync(ct);
        return new ColdChainDiscarded(writeOff?.Id, writeOff?.Number);
    }

    /// <summary>
    /// The cold-chain items with stock in a store, with their batches: "Insulin glargine (batch G12, 10 PEN)"; for an
    /// excursion found late, those the store had before it ended.
    /// </summary>
    internal async Task<List<string>> ItemsAtRiskAsync(Guid storeId, DateTimeOffset? receivedBefore, CancellationToken ct)
    {
        var rows = await (
                from b in db.Set<StockBatch>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                join i in db.Set<Item>() on b.ItemId equals i.Id
                where b.StoreId == storeId && b.QuantityOnHand > 0 && i.IsColdChain && (receivedBefore == null || b.CreatedAt < receivedBefore)
                orderby i.Name, b.ExpiryDate
                select new { i.Name, i.BaseUnit, b.BatchNumber, b.QuantityOnHand })
            .Take(40)
            .ToListAsync(ct);
        return rows.Select(r => $"{r.Name} (batch {r.BatchNumber}, {StockErrors.Format(r.QuantityOnHand)} {r.BaseUnit})").ToList();
    }

    /// <summary>Records what was done about the stock during an excursion (moved, quarantined, manufacturer consulted).</summary>
    public async Task<Result> RecordActionAsync(Guid excursionId, ExcursionActionRequest request, CancellationToken ct)
    {
        var excursion = await db.Set<ColdChainExcursion>().FirstOrDefaultAsync(e => e.Id == excursionId, ct);
        if (excursion is null)
        {
            return Error.NotFound(nameof(ColdChainExcursion), excursionId);
        }

        var recorded = excursion.RecordAction(request.Action, current.UserId, current.DisplayName ?? current.UserName ?? "Unknown", time.GetUtcNow());
        if (recorded.IsFailure)
        {
            return recorded;
        }

        audit.Add(new AuditEntry(AuditCategories.Clinical, "inventory.cold_chain_excursion_action", Fit($"Excursion {excursion.ExtremeWords()}: {excursion.ActionTaken}", 1000))
        {
            EntityType = nameof(ColdChainExcursion),
            EntityId = excursion.Id.ToString(),
        });
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ------------------------------------------------------------------ views

    public async Task<IReadOnlyList<ColdStorageUnitDto>> UnitsAsync(Guid? storeId, CancellationToken ct)
    {
        var units = db.Set<ColdStorageUnit>().AsNoTracking();
        if (storeId is { } store)
        {
            units = units.Where(u => u.StoreId == store);
        }

        var rows = await (from u in units
                          join s in db.Set<Store>() on u.StoreId equals s.Id
                          orderby s.Name, u.Name
                          select new { Unit = u, StoreName = s.Name }).ToListAsync(ct);
        var today = HospitalClock.Today(time);
        var (start, end) = HospitalClock.Range(today, today);
        var ids = rows.Select(r => r.Unit.Id).ToList();
        // A reading taken while the unit was out of use is no check.
        var manualToday = await db.Set<TemperatureReading>().AsNoTracking()
            .Where(r => ids.Contains(r.UnitId) && r.Source == TemperatureSource.Manual && !r.WhileOutOfUse && r.TakenAt >= start && r.TakenAt < end)
            .Select(r => new { r.UnitId, r.TakenAt })
            .ToListAsync(ct);
        var now = time.GetUtcNow();
        return rows.Select(r =>
        {
            var u = r.Unit;
            var slots = Slots(today, manualToday.Where(m => m.UnitId == u.Id).Select(m => m.TakenAt).ToList(), now);
            return new ColdStorageUnitDto(
                u.Id, u.StoreId, r.StoreName, u.Code, u.Name, u.Kind, u.MinCelsius, u.MaxCelsius, u.IsActive, u.HasLogger, u.LoggerKeyIssuedAt,
                u.LastReadingAt, u.LastCelsius, u.LastCelsius is { } last && !u.InRange(last), u.OpenExcursionId, u.LastLoggerReadingAt,
                slots.Find(s => s.Slot == ColdChainSlot.Morning)!.Status, slots.Find(s => s.Slot == ColdChainSlot.Evening)!.Status, u.Version,
                u.IsActive ? null : u.OutOfUseFrom);
        }).ToList();
    }

    /// <summary>
    /// The day's register for a unit: every reading (those taken while it was out of use marked so), the two checks, the low
    /// and high, and the excursions that day. A reading taken while it was out of use is no check, nor the day's low or high:
    /// the unit held no stock then.
    /// </summary>
    public async Task<Result<ColdChainDailyRegister>> RegisterAsync(Guid unitId, DateOnly date, CancellationToken ct)
    {
        var unit = await db.Set<ColdStorageUnit>().AsNoTracking().FirstOrDefaultAsync(u => u.Id == unitId, ct);
        if (unit is null)
        {
            return Error.NotFound(nameof(ColdStorageUnit), unitId);
        }

        var store = await db.Set<Store>().AsNoTracking().Where(s => s.Id == unit.StoreId).Select(s => s.Name).FirstAsync(ct);
        var (start, end) = HospitalClock.Range(date, date);
        var readings = await db.Set<TemperatureReading>().AsNoTracking()
            .Where(r => r.UnitId == unitId && r.TakenAt >= start && r.TakenAt < end)
            .OrderBy(r => r.TakenAt)
            .ThenBy(r => r.RecordedAt)
            .ToListAsync(ct);
        var excursions = await db.Set<ColdChainExcursion>().AsNoTracking()
            .Where(e => e.UnitId == unitId && e.StartedAt < end && (e.EndedAt == null || e.EndedAt >= start))
            .OrderBy(e => e.StartedAt)
            .ToListAsync(ct);
        var now = time.GetUtcNow();
        var inUse = readings.Where(r => !r.WhileOutOfUse).ToList();
        var checks = inUse.Where(r => r.Source == TemperatureSource.Manual).ToList();
        var slots = Slots(date, checks.Select(r => r.TakenAt).ToList(), now);
        foreach (var slot in slots)
        {
            var taken = slot.TakenAt is { } at ? checks.FirstOrDefault(r => r.TakenAt == at) : null;
            if (taken is not null)
            {
                slot.Celsius = taken.Celsius;
                slot.RecordedBy = taken.RecordedByName;
            }
        }

        return new ColdChainDailyRegister(
            unit.Id, unit.Code, unit.Name, store, unit.Kind, date, unit.MinCelsius, unit.MaxCelsius,
            inUse.Count == 0 ? null : inUse.Min(r => r.Celsius),
            inUse.Count == 0 ? null : inUse.Max(r => r.Celsius),
            slots.Select(s => new ColdChainCheck(s.Slot, s.Status, s.TakenAt, s.Celsius, s.RecordedBy)).ToList(),
            readings.Select(r => new TemperatureReadingDto(
                r.Id, r.TakenAt, r.Celsius, r.Source, r.OutOfRange, r.MinCelsius, r.MaxCelsius, r.RecordedByName, r.Note, r.WhileOutOfUse)).ToList(),
            await ToDtosAsync(excursions, ct));
    }

    public async Task<IReadOnlyList<ColdChainExcursionDto>> ExcursionsAsync(Guid? storeId, bool openOnly, CancellationToken ct)
    {
        var excursions = db.Set<ColdChainExcursion>().AsNoTracking();
        if (openOnly)
        {
            // Still open while a batch it held waits for its decision: the quarantine outlasts the excursion.
            var held = db.Set<ColdChainBatchHold>().Where(h => h.Status == ColdChainHoldStatus.Pending).Select(h => h.ExcursionId);
            excursions = excursions.Where(e => e.EndedAt == null || e.ActionTaken == null || held.Contains(e.Id));
        }

        if (storeId is { } store)
        {
            var units = db.Set<ColdStorageUnit>().Where(u => u.StoreId == store).Select(u => u.Id);
            excursions = excursions.Where(e => units.Contains(e.UnitId));
        }

        return await ToDtosAsync(await excursions.OrderByDescending(e => e.StartedAt).Take(200).ToListAsync(ct), ct);
    }

    /// <summary>
    /// The excursions with the batches each held, what is decided about them (what is still waiting), and whether each batch is
    /// blocked now and why (its own hold, another excursion's, a discard).
    /// </summary>
    private async Task<IReadOnlyList<ColdChainExcursionDto>> ToDtosAsync(IReadOnlyList<ColdChainExcursion> excursions, CancellationToken ct)
    {
        var ids = excursions.Select(e => e.Id).ToList();
        var holds = ids.Count == 0
            ? []
            : await db.Set<ColdChainBatchHold>().AsNoTracking().Where(h => ids.Contains(h.ExcursionId)).OrderBy(h => h.ItemName).ThenBy(h => h.BatchNumber).ToListAsync(ct);
        var batchIds = holds.Select(h => h.BatchId).Distinct().ToList();
        var batches = batchIds.Count == 0
            ? new Dictionary<Guid, StockBatch>()
            : await db.Set<StockBatch>().AsNoTracking().Where(b => batchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);
        var waiting = await releases.WaitingAsync([.. holds.Where(h => h.Status == ColdChainHoldStatus.Pending).Select(h => h.Id)], ct);
        return excursions.Select(e =>
        {
            var mine = holds.Where(h => h.ExcursionId == e.Id).ToList();
            return new ColdChainExcursionDto(
                e.Id, e.UnitId, e.StartedAt, e.EndedAt, e.LowestCelsius, e.HighestCelsius, e.ReadingsOutOfRange, e.MinCelsius, e.MaxCelsius,
                e.ExtremeWords(), e.ItemsAtRisk, e.StockMovedOut, e.ActionTaken, e.ActionByName, e.ActionAt, e.OutOfUseReason, e.OutOfUseByName,
                mine.Count, mine.Count(h => h.Status == ColdChainHoldStatus.Pending),
                mine.Select(h =>
                {
                    var batch = batches.GetValueOrDefault(h.BatchId);
                    return new ColdChainHeldBatchDto(
                        h.BatchId, h.ItemName, h.BatchNumber, h.QuantityAtHold, h.Status, h.BatchReleased, h.Evidence, h.DecidedByName, h.DecidedAt, h.AdjustmentId,
                        waiting.TryGetValue(h.Id, out var since) ? since : null, batch?.IsBlocked ?? false, batch?.HoldReasons, batch?.QuantityOnHand ?? 0m);
                }).ToList());
        }).ToList();
    }

    private sealed class SlotState(ColdChainSlot slot)
    {
        public ColdChainSlot Slot { get; } = slot;
        public ColdChainCheckStatus Status { get; set; }
        public DateTimeOffset? TakenAt { get; set; }
        public decimal? Celsius { get; set; }
        public string? RecordedBy { get; set; }
    }

    private List<SlotState> Slots(DateOnly date, IReadOnlyList<DateTimeOffset> manual, DateTimeOffset now) =>
        Enum.GetValues<ColdChainSlot>().Select(slot =>
        {
            var (from, until) = ColdChainSchedule.WindowUtc(date, slot);
            var taken = manual.Where(t => t >= from && t < until).Order().Cast<DateTimeOffset?>().FirstOrDefault();
            return new SlotState(slot)
            {
                TakenAt = taken,
                Status = taken is not null ? ColdChainCheckStatus.Taken : now >= until ? ColdChainCheckStatus.Missed : now >= from ? ColdChainCheckStatus.Due : ColdChainCheckStatus.Upcoming,
            };
        }).ToList();

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    // ------------------------------------------------------------------ the job

    /// <summary>
    /// Alerts each active unit's twice-daily checks missed since the last run, once each (not one whose window it was out of
    /// use for most of, or at the end of: <see cref="ColdStorageUnit.IsExcusedFromCheck"/>; the first after it comes back in
    /// use counts as any), and loggers silent for <see cref="ColdChainSchedule.LoggerSilence"/>; run by
    /// <see cref="ColdChainJob"/> across facilities.
    /// </summary>
    internal async Task<int> AlertMissedAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var units = await db.Set<ColdStorageUnit>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(u => u.IsActive).ToListAsync(ct);
        var alerts = 0;
        foreach (var unit in units)
        {
            var store = await db.Set<Store>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(s => s.Id == unit.StoreId).Select(s => new { s.Name, s.InChargeUserId }).FirstAsync(ct);

            // From when the unit was set up, or the last check alerted; never further back than two days.
            var after = Max(unit.MissedAlertedThrough ?? unit.CreatedAt, now.AddDays(-2));
            var missed = new List<string>();
            DateTimeOffset? through = null;
            foreach (var (date, slot, from, until) in ColdChainSchedule.EndedBetween(after, now))
            {
                through = until;
                // A unit set up during a check's window is not held to that check, nor one out of use for most of it or at its
                // end; a reading taken while it was out of use is no check.
                if (from < unit.CreatedAt || unit.IsExcusedFromCheck(from, until))
                {
                    continue;
                }

                var taken = await db.Set<TemperatureReading>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                    .AnyAsync(r => r.UnitId == unit.Id && r.Source == TemperatureSource.Manual && !r.WhileOutOfUse && r.TakenAt >= from && r.TakenAt < until, ct);
                if (!taken)
                {
                    missed.Add($"{slot.ToString().ToLowerInvariant()} of {date.ToString("dd-MMM", CultureInfo.InvariantCulture)}");
                }
            }

            if (through is not null)
            {
                unit.MissedAlertedThrough = through;
            }

            if (missed.Count > 0)
            {
                outbox.Enqueue(AlertType, new ColdChainAlert(unit.FacilityId, store.InChargeUserId,
                    $"Temperature not recorded: {unit.Name}, {store.Name}",
                    $"The {string.Join(" and ", missed)} temperature check was not recorded. Read the thermometer and enter it in the cold-chain register.",
                    "warning"), unit.FacilityId);
                alerts++;
            }

            if (unit.HasLogger && unit.LoggerSilenceAlertedAt is null
                && now - (unit.LastLoggerReadingAt ?? unit.LoggerKeyIssuedAt ?? now) > ColdChainSchedule.LoggerSilence)
            {
                unit.LoggerSilenceAlertedAt = now;
                outbox.Enqueue(AlertType, new ColdChainAlert(unit.FacilityId, store.InChargeUserId,
                    $"Data logger silent: {unit.Name}, {store.Name}",
                    $"No reading from the unit's data logger for over {ColdChainSchedule.LoggerSilence.TotalHours:0} hours. Check the logger, its battery and network, and read the thermometer by hand meanwhile.",
                    "warning"), unit.FacilityId);
                alerts++;
            }
        }

        await db.SaveChangesAsync(ct);
        return alerts;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    internal static DateTimeOffset ToSecond(DateTimeOffset at)
    {
        var utc = at.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
    }
}

/// <summary>
/// Delivers a cold-chain alert: to the store's in-charge, or with none set, to everyone who manages cold chain in the
/// facility. In the app only, so on the local lane: a fridge's alert never waits behind the internet.
/// </summary>
internal sealed class ColdChainAlertOutboxHandler(INotificationService notifications) : IOutboxHandler
{
    public string Type => ColdChainService.AlertType;

    public OutboxLane Lane => OutboxLane.Local;

    public Task HandleAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var alert = message.Read<ColdChainAlert>();
        return alert.InChargeUserId is { } inCharge
            ? notifications.NotifyUsersAsync([inCharge], alert.Title, alert.Body, "/inventory/cold-chain", "inventory", alert.Severity, cancellationToken)
            : notifications.NotifyPermissionHoldersAsync(SupplyChainPermissions.ColdChainManage, alert.FacilityId, alert.Title, alert.Body,
                "/inventory/cold-chain", "inventory", alert.Severity, cancellationToken);
    }
}
