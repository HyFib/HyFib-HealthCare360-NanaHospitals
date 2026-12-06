using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Cssd;
using HyFib.HealthCare360.Modules.SupportServices.Features.Cssd;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.SupportServices.Services;

/// <summary>
/// Sterilizer cycles (CSSD-04) and recall by load (CSSD-05): loads are numbered "{FAC}CS{YY}{SEQ:6}", each pack gets a
/// label with the cycle number, and release and recall follow the biological indicator (AAMI ST79, NABH):
/// <list type="bullet">
/// <item>a sterilizer with no passed empty BI test cycle on record (new to HC360, a new spelling of its name, or any after
/// the upgrade) takes nothing but such a test cycle until one passes;</item>
/// <item>an implant load (by its contents) waits for its own BI; a load without a BI of its own needs a BI test cycle of its
/// sterilizer within the facility's interval (<see cref="BiIntervalSetting"/>) whose BI is not unread past the longest
/// incubation (<see cref="BiMaxIncubationSetting"/>); each is released early only on a clinical reason, audited at Critical;</item>
/// <item>a failed BI recalls, in one transaction, every load of its sterilizer at its facility since the last passing BI:
/// unreleased loads are failed, released ones' packs are pulled back from the shelf and wards and every issue is flagged,
/// with one critical alert to the facility; the sterilizer then takes only empty BI test cycles until as many as
/// <see cref="RequalificationPassesSetting"/> asked for when the failure was recorded, run after it, pass in a row.</item>
/// </list>
/// What reads or changes a sterilizer's biological monitoring (a new load, a start, a release, a BI result, an abort) takes its
/// turn on that sterilizer, so a load cannot start or go out while a failed BI of the same sterilizer is being recorded, nor
/// while the BI test cycle it goes out on is being aborted; and each
/// change is made in a selected facility, whose sterilizers alone it reads. Its alerts go on the outbox in the transaction of the
/// change they tell of (<see cref="AlertType"/>).
/// </summary>
public sealed class SterilizationService(
    HospitalDbContext db,
    INumberSeries numbers,
    IOutbox outbox,
    IAuditLogger audit,
    ICurrentUser currentUser,
    ISettingsService settings,
    TimeProvider time,
    PatientAccessGuard guard)
{
    /// <summary>
    /// Facility setting: a load without a BI of its own is released only when its sterilizer ran a BI test cycle that day or the
    /// days before it, this many days in all (1 to 7; 1 if not set: a BI on each day a sterilizer is used, as ST79 prefers).
    /// Lengthening it waits for a second administrator (SettingGuard).
    /// </summary>
    public const string BiIntervalSetting = "cssd.biIntervalDays";

    /// <summary>
    /// Facility setting: empty BI test cycles in a row that must pass after a failed BI before the sterilizer takes loads again
    /// (1 to 10; 1 if not set). AAMI ST79 advises three after a failure with no cause found. The count in force when a failure
    /// is recorded applies to it. Lowering it waits for a second administrator (SettingGuard).
    /// </summary>
    public const string RequalificationPassesSetting = "cssd.requalificationPasses";

    /// <summary>
    /// Facility setting: the longest a BI takes to read, in hours (1 to 168; 48 if not set). A BI still unread this long after its
    /// cycle completed no longer counts as its sterilizer's BI test, and <c>cssd.release</c> holders are told once to read it.
    /// Raising it waits for a second administrator (SettingGuard).
    /// </summary>
    public const string BiMaxIncubationSetting = "cssd.biMaxIncubationHours";

    /// <summary>
    /// The outbox message of a recall's alert and of a BI unread past the longest incubation (<see cref="CssdAlertOutboxHandler"/>):
    /// queued in the same transaction as the recall, or as the mark that the BI's holders were told, so neither is stored without
    /// its alert, and an alert that fails to go out is tried again.
    /// </summary>
    public const string AlertType = "supportservices.cssd-alert";

    /// <summary>The shortest incubation a facility may set: a BI unread for less than this is overdue nowhere.</summary>
    private static readonly TimeSpan ShortestIncubation = TimeSpan.FromHours(1);

    /// <summary>A sterilizer is listed (and its banners shown) only when it had a load in this many days.</summary>
    public const int ActiveSterilizerDays = 90;

    public async Task<Result<LoadDto>> CreateLoadAsync(CreateLoadRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var setIds = request.Packs.Select(p => p.InstrumentSetId).Distinct().ToList();
        var sets = await db.Set<InstrumentSet>().AsNoTracking().Where(s => setIds.Contains(s.Id) && s.IsActive).ToDictionaryAsync(s => s.Id, ct);
        var missing = setIds.FirstOrDefault(id => !sets.ContainsKey(id));
        if (missing != Guid.Empty)
        {
            return Error.Field("packs", "Every set in the load must be an active instrument set.");
        }

        var wrongMethod = sets.Values.FirstOrDefault(s => s.Method != request.Method);
        if (wrongMethod is not null)
        {
            return Error.Rule("cssd.method_mismatch", $"{wrongMethod.Name} is processed by {wrongMethod.Method}; this load is {request.Method}.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Packs that name their wash cycle must come from a cycle that passed and washed their set, and no more of them
        // than it washed trays. Loads that name the same cycle take turns until this one is saved, so two loads cannot
        // both pack its last tray.
        var washIds = request.Packs.Select(p => p.WashCycleId).OfType<Guid>().Distinct().ToList();
        foreach (var key in washIds.Select(WashLockKey).Distinct().Order())
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({key})", ct);
        }

        var washes = await db.Set<WashCycle>().AsNoTracking().Include(w => w.Trays).Where(w => washIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, ct);

        // A pack of a load that failed before release is packed again from the same wash, so it does not use up a tray.
        var packed = await db.Set<SterilePack>().AsNoTracking()
            .Where(p => p.WashCycleId != null && washIds.Contains(p.WashCycleId.Value) && p.Status != PackStatus.Reprocess)
            .GroupBy(p => new { WashCycleId = p.WashCycleId!.Value, p.InstrumentSetId })
            .Select(g => new { g.Key.WashCycleId, g.Key.InstrumentSetId, Count = g.Count() })
            .ToListAsync(ct);
        foreach (var lines in request.Packs.Where(p => p.WashCycleId is not null).GroupBy(p => (WashCycleId: p.WashCycleId!.Value, p.InstrumentSetId)))
        {
            if (!washes.TryGetValue(lines.Key.WashCycleId, out var wash))
            {
                return Error.Field("packs", "A wash cycle named in the load was not found.");
            }

            var alreadyPacked = packed.Where(p => p.WashCycleId == lines.Key.WashCycleId && p.InstrumentSetId == lines.Key.InstrumentSetId).Sum(p => p.Count);
            var washed = wash.CanPack(lines.Key.InstrumentSetId, sets[lines.Key.InstrumentSetId].Name, lines.Sum(p => p.Quantity), alreadyPacked);
            if (washed.IsFailure)
            {
                return washed.Error!;
            }
        }

        // A sterilizer out of use after a failed BI, or with no passed empty BI test cycle on record, takes nothing but an empty
        // BI test cycle; the check and the save take their turn on the sterilizer with a BI result being recorded on it.
        var sterilizerKey = SterilizerKeys.Of(request.SterilizerName);
        await LockSterilizerAsync(facilityId, sterilizerKey, ct);
        var rules = await RulesAsync(facilityId, ct);
        var now = time.GetUtcNow();
        var history = await HistoryAsync(facilityId, sterilizerKey, now, rules, ct);
        var opened = SterilizationLoad.Open(
            new NewSterilizationLoad(facilityId, await numbers.NextAsync(SupportServicesNumberSeries.SterilisationCycle, facilityId, ct), request.SterilizerName.Trim(),
                request.Method, Clean(request.Program), request.ContainsImplants, request.CarriesBiologicalIndicator, now,
                Clean(request.OperatorName) ?? currentUser.DisplayName, currentUser.UserId, Clean(request.Notes),
                [.. request.Packs.Select(p => new NewLoadPacks(sets[p.InstrumentSetId], p.Quantity, p.WashCycleId))]),
            history);
        if (opened.IsFailure)
        {
            return opened.Error!;
        }

        var load = opened.Value;
        db.Add(load);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await ToDtoAsync(load, ct, With(history, load), rules);
    }

    /// <summary>A lock key for a wash cycle; two cycles sharing a key only wait for each other.</summary>
    private static long WashLockKey(Guid washCycleId) =>
        BinaryPrimitives.ReadInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"cssd.wash:{washCycleId:N}")));

    /// <summary>
    /// The transaction-scoped advisory lock key a facility's sterilizer is changed under (a new load, a start, a release, a BI
    /// result); two sterilizers sharing a key only wait for each other.
    /// </summary>
    public static long SterilizerLockKey(Guid facilityId, string sterilizerKey) =>
        BinaryPrimitives.ReadInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"cssd.sterilizer:{facilityId:N}:{sterilizerKey}")));

    /// <summary>
    /// Starts the cycle; while its sterilizer is out of use, or not yet qualified, only an empty BI test cycle starts. A sterilizer
    /// runs one cycle at a time, so none starts while another of the same sterilizer is running: two empty BI test cycles run side
    /// by side would count as the consecutive passes a requalification asks for, without the cycles one after the other it means.
    /// The check and the start take their turn on the sterilizer.
    /// </summary>
    public Task<Result<LoadDto>> StartAsync(Guid loadId, CancellationToken ct) =>
        SterilizerChangeAsync(loadId, async (load, history, _, now) =>
        {
            var inUse = SterilizerMonitoring.CheckInUse(load.SterilizerName, history, !load.IsTestCycle);
            if (inUse.IsFailure)
            {
                return inUse;
            }

            var running = await db.Set<SterilizationLoad>().AsNoTracking()
                .Where(l => l.FacilityId == load.FacilityId && l.SterilizerKey == load.SterilizerKey && l.Id != load.Id && l.Status == LoadStatus.Running)
                .Select(l => l.CycleNumber)
                .FirstOrDefaultAsync(ct);
            return running is null
                ? load.Start(now)
                : Error.Rule(SterilizerRunning,
                    $"{load.SterilizerName} is running cycle {running}: a sterilizer runs one cycle at a time. Complete or abort that cycle before starting this one.");
        }, ct);

    /// <summary>The refusal to start a cycle while another of the same sterilizer is running.</summary>
    public const string SterilizerRunning = "cssd.sterilizer_running";

    public Task<Result<LoadDto>> CompleteAsync(Guid loadId, CompleteLoadRequest request, CancellationToken ct) =>
        ChangeAsync(loadId, (load, now) =>
            Task.FromResult(load.Complete(request.TemperatureC, request.PressureKpa, request.ExposureMinutes, request.ChemicalIndicator, now, request.Class5Integrator)), ct);

    /// <summary>Releases the load on the rules: an implant load once its BI passed, any other on its own BI or a current BI test.</summary>
    public Task<Result<LoadDto>> ReleaseAsync(Guid loadId, CancellationToken ct) =>
        SterilizerChangeAsync(loadId, async (load, history, rules, now) =>
        {
            await FollowContentsAsync(load, ct);
            return load.Release(history, rules, currentUser.UserId, currentUser.DisplayName, time.Today(), now);
        }, ct);

    /// <summary>
    /// Releases a held load early on a clinical reason (the emergency path): an implant load before its BI result when it carries
    /// that BI and its Class 5 integrator passed, a load whose sterilizer's BI test is overdue on the reason alone. Audited at Critical.
    /// </summary>
    public Task<Result<LoadDto>> ReleaseEarlyAsync(Guid loadId, EarlyReleaseRequest request, CancellationToken ct) =>
        SterilizerChangeAsync(loadId, async (load, history, rules, now) =>
        {
            await FollowContentsAsync(load, ct);
            var released = load.ReleaseEarly(history, rules, request.Reason, currentUser.UserId, currentUser.DisplayName, time.Today(), now);
            if (released.IsFailure)
            {
                return released.Error!;
            }

            audit.Add(CssdAudit.EarlyRelease(load, released.Value));
            return Result.Success();
        }, ct);

    /// <summary>
    /// Aborts a cycle (power failure, door fault…), in turn with the sterilizer's other changes: an aborted empty BI test cycle
    /// no longer counts as its sterilizer's BI test, so it must not change under a release that reads it. A completed BI test
    /// cycle is aborted only while no load of its sterilizer has gone out since it completed; after that its BI is recorded
    /// instead (a failed BI recalls them), so no released load is left resting on an aborted BI test.
    /// </summary>
    public Task<Result<LoadDto>> AbortAsync(Guid loadId, string reason, CancellationToken ct) =>
        SterilizerChangeAsync(loadId, async (load, history, _, now) =>
        {
            if (load.IsTestCycle && load.Status == LoadStatus.Completed && load.CompletedAt is { } completed
                && await db.Set<SterilizationLoad>().AnyAsync(l => l.FacilityId == load.FacilityId && l.SterilizerKey == load.SterilizerKey
                    && l.Id != load.Id && l.Status == LoadStatus.Released && l.ReleasedAt >= completed, ct))
            {
                return Error.Rule(TestCycleReliedOn,
                    $"Loads of {load.SterilizerName} have gone out since this BI test cycle completed, so it can no longer be aborted. Record its "
                    + "biological indicator instead: a failed one recalls every load since the sterilizer's last passing BI.");
            }

            // A test cycle whose passed BI counted towards a requalification on record is relied on by it: the record keeps the
            // sterilizer's return to use and its failure's look-back as they were, so the cycle stays.
            // (The history read for a change holds only failures not yet requalified, so those on record are read here.)
            if (load.IsTestCycle && load.Status == LoadStatus.Completed && load.BiologicalIndicator == IndicatorResult.Pass && load.StartedAt is { } started
                && await db.Set<SterilizationLoad>().AnyAsync(l => l.FacilityId == load.FacilityId && l.SterilizerKey == load.SterilizerKey
                    && l.Id != load.Id && l.RequalifiedAt != null && (l.BiologicalReadAt ?? l.StartedAt) < started && started <= l.RequalifiedAt, ct))
            {
                return Error.Rule(TestCycleRequalified,
                    $"This BI test cycle's pass brought {load.SterilizerName} back into use after a failed BI, and that is on record: it can no longer be "
                    + "aborted. If the sterilizer is in doubt, take it out of use by running a BI test cycle and recording its result.");
            }

            var aborted = load.Abort(reason, now);
            if (aborted.IsSuccess && load.IsTestCycle)
            {
                // A test cycle still running or incubating held the count of a failed BI's passes; aborted, it no longer does,
                // and the passes after it may now be enough.
                await RecordRequalificationsAsync(load, With(history, load), ct);
            }

            return aborted;
        }, ct);

    /// <summary>The refusal to abort a completed BI test cycle once a load of its sterilizer has been released after it.</summary>
    public const string TestCycleReliedOn = "cssd.test_cycle_relied_on";

    /// <summary>The refusal to abort a BI test cycle whose pass counted towards a requalification on record.</summary>
    public const string TestCycleRequalified = "cssd.test_cycle_requalified";

    /// <summary>
    /// Records the biological indicator. A failure in a valid cycle recalls, in the same transaction, every load of the
    /// sterilizer at the load's facility since its last passing BI, keeps the passes the facility asks for after it, and alerts
    /// the facility's CSSD, OT and quality staff once; a failure on a released load whose cycle record no longer shows a valid
    /// cycle recalls that load's own packs, as before. A pass on an empty BI test cycle records each failure it requalifies.
    /// </summary>
    public Task<Result<LoadDto>> RecordBiologicalIndicatorAsync(Guid loadId, BiologicalIndicatorRequest request, CancellationToken ct) =>
        SterilizerChangeAsync(loadId, async (load, history, rules, now) =>
        {
            var recorded = load.RecordBiologicalIndicator(request.Result, request.Lot, now, rules);
            if (recorded.IsFailure)
            {
                return recorded;
            }

            var current = With(history, load);
            var alert = load.BiFailureAction switch
            {
                BiFailureAction.LookBack => await ApplyLookBackAsync(load, current, now, ct),
                BiFailureAction.RecallOwnPacks => await RecallOwnPacksAsync(load, now, ct),
                _ => null,
            };

            // Queued in the recall's transaction: stored exactly when the recall is, and tried again if it fails to go out.
            if (alert is { } recall)
            {
                outbox.Enqueue(AlertType, new CssdAlert(
                    SupportServicesPermissions.CssdRecalls, recall.FacilityId, recall.Title, recall.Body, $"/cssd/loads/{loadId}", "critical"), recall.FacilityId);
            }

            if (load.IsTestCycle && load.BiologicalIndicator == IndicatorResult.Pass)
            {
                await RecordRequalificationsAsync(load, current, ct);
            }

            return recorded;
        }, ct);

    /// <summary>
    /// The selected facility's sterilizers as their loads show them: the last BI test cycle, whether a BI test is due, and whether
    /// each is out of use after a failed BI or not yet qualified. None without a selected facility: a sterilizer's name and
    /// biological monitoring belong to one facility.
    /// </summary>
    public async Task<IReadOnlyList<SterilizerStatusDto>> SterilizersAsync(CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return [];
        }

        // Each way a sterilizer's name was typed, with when it was last loaded so: the sterilizer is named as it was last. Only
        // those loaded in the last ActiveSterilizerDays days: a retired sterilizer, an old spelling or a typo leaves the list.
        var activeSince = time.GetUtcNow().AddDays(-ActiveSterilizerDays);
        var names = await db.Set<SterilizationLoad>().AsNoTracking()
            .Where(l => l.FacilityId == facilityId && l.LoadedAt >= activeSince)
            .GroupBy(l => new { l.SterilizerKey, l.SterilizerName, l.Method })
            .Select(g => new { g.Key.SterilizerKey, g.Key.SterilizerName, g.Key.Method, LastLoadedAt = g.Max(l => l.LoadedAt) })
            .ToListAsync(ct);
        var rules = await RulesAsync(facilityId, ct);
        var now = time.GetUtcNow();
        var histories = await HistoriesAsync(facilityId, [.. names.Select(n => n.SterilizerKey).Distinct()], now, rules, lookBack: false, ct);
        return
        [
            .. names.GroupBy(n => n.SterilizerKey)
                .Select(g => g.MaxBy(n => n.LastLoadedAt)!)
                .OrderBy(s => s.SterilizerName, StringComparer.OrdinalIgnoreCase)
                .Select(s => Status(s.SterilizerName, s.SterilizerKey, s.Method, s.LastLoadedAt, histories[s.SterilizerKey], rules, now)),
        ];
    }

    public async Task<Result<RecallReport>> RecallReportAsync(Guid loadId, CancellationToken ct)
    {
        var load = await db.Set<SterilizationLoad>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == loadId, ct);
        if (load is null)
        {
            return Error.NotFound("Sterilization load", loadId);
        }

        // The load, and every load its failed BI recalled in its look-back.
        var loads = await db.Set<SterilizationLoad>().AsNoTracking()
            .Where(l => l.Id == loadId || l.RecalledByLoadId == loadId)
            .OrderBy(l => l.StartedAt)
            .Select(l => new RecallLoadDto(l.Id, l.CycleNumber, l.StartedAt, l.Status, l.ReleasedAt, l.EarlyRelease,
                l.Packs.Count(p => p.Status == PackStatus.Recalled), l.BiologicalIndicator == IndicatorResult.Fail))
            .ToListAsync(ct);
        var loadIds = loads.Select(l => l.LoadId).ToList();
        var rows = await (
                from i in db.Set<SetIssue>().AsNoTracking()
                join s in db.Set<InstrumentSet>() on i.InstrumentSetId equals s.Id
                join pk in db.Set<SterilePack>() on i.PackId equals pk.Id
                join l in db.Set<SterilizationLoad>() on i.LoadId equals l.Id
                join d in db.Set<Department>() on i.DepartmentId equals d.Id into departments
                from d in departments.DefaultIfEmpty()
                join p in db.Set<Patient>() on i.PatientId equals p.Id into patients
                from p in patients.DefaultIfEmpty()
                where loadIds.Contains(i.LoadId)
                orderby i.IssuedAt
                select new RecallItem(i.Id, pk.PackNumber, s.Name, i.DepartmentId, d != null ? d.Name : null, i.IssuedAt, i.Status, i.PatientId,
                    p != null ? p.Uhid : null, p != null ? p.FullName : null, i.RecallFlaggedAt, i.RecallAcknowledgedAt, i.RecallAction,
                    i.LoadId, l.CycleNumber, pk.ReleasedEarly))
            .ToListAsync(ct);

        // The trace names the patients a pack was used on: a restricted (VIP) one the user may not open shows as initials, as
        // the lists do (R-3); the UHID stays.
        var hidden = await guard.HiddenNamesAsync(rows.Where(r => r.PatientId is not null).Select(r => r.PatientId!.Value), ct);
        rows = [.. rows.Select(r => r.PatientId is { } id && hidden.Contains(id) && r.PatientName is { } name ? r with { PatientName = PatientNames.Restricted(name) } : r)];
        var recalledBy = load.RecalledByLoadId is { } byId
            ? await db.Set<SterilizationLoad>().AsNoTracking().Where(l => l.Id == byId).Select(l => l.CycleNumber).FirstOrDefaultAsync(ct)
            : null;

        // A recall: the load failed after release, or its failed BI (an empty BI test cycle's too, never released itself)
        // failed or recalled other loads in its look-back.
        return new RecallReport(load.Id, load.CycleNumber, load.RequiresRecall || loads.Any(l => l.LoadId != load.Id), loads.Sum(l => l.PacksRecalled),
            rows.Count(r => r.RecallFlaggedAt is not null), rows.Count(r => r.RecallAcknowledgedAt is not null),
            rows.Where(r => r.PatientId is not null).Select(r => r.PatientId).Distinct().Count(), rows,
            load.SterilizerName, load.RecalledByLoadId, recalledBy, loads);
    }

    public async Task<Result<LoadDto>> GetAsync(Guid loadId, CancellationToken ct)
    {
        var load = await db.Set<SterilizationLoad>().AsNoTracking().Include(l => l.Packs).FirstOrDefaultAsync(l => l.Id == loadId, ct);
        return load is null ? Error.NotFound("Sterilization load", loadId) : await ToDtoAsync(load, ct);
    }

    /// <summary>
    /// Tells each facility's <c>cssd.release</c> holders, once for each, of every BI a load carries that is still unread longer
    /// after its cycle completed than the facility's longest incubation (<see cref="BiMaxIncubationSetting"/>): it no longer
    /// counts as its sterilizer's BI test, so the loads after it are held until it is read. Audited at Warning. The mark that
    /// a BI's holders were told is saved with its alert on the outbox (<see cref="AlertType"/>): it is never kept without the
    /// alert, which is tried again until it goes out. Run by <see cref="BiologicalIndicatorOverdueJob"/>, outside any facility.
    /// </summary>
    public async Task<int> NotifyOverdueBiologicalIndicatorsAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var unreadSince = now - ShortestIncubation;
        var candidates = db.Set<SterilizationLoad>()
            .Where(l => l.CarriesBiologicalIndicator == true && l.BiologicalIndicator == IndicatorResult.Pending && l.BiOverdueAlertedAt == null
                        && (l.Status == LoadStatus.Completed || l.Status == LoadStatus.Released) && l.CompletedAt != null);
        var facilityIds = await candidates.Where(l => l.CompletedAt < unreadSince).Select(l => l.FacilityId).Distinct().ToListAsync(ct);

        // Each facility is read with its own longest incubation applied in the query, so one facility's backlog of BIs not yet
        // overdue (a long limit) cannot fill the batch and hide another facility's overdue readings.
        var told = 0;
        foreach (var facilityId in facilityIds)
        {
            var rules = await RulesAsync(facilityId, ct);
            var overdueSince = now - rules.MaxIncubation;
            var unread = await candidates.Where(l => l.FacilityId == facilityId && l.CompletedAt < overdueSince)
                .OrderBy(l => l.CompletedAt)
                .Take(200)
                .ToListAsync(ct);
            foreach (var load in unread.Where(l => l.BiologicalIndicatorOverdue(rules, now)))
            {
                load.MarkBiOverdueAlerted(now);
                audit.Add(new AuditEntry(AuditCategories.Clinical, "cssd.bi_overdue", $"BI of load {load.CycleNumber} on {load.SterilizerName} unread past the longest incubation")
                {
                    EntityType = nameof(SterilizationLoad),
                    EntityId = load.Id.ToString(),
                    Severity = AuditSeverity.Warning,
                    Details = new { sterilizer = load.SterilizerName, completedAt = load.CompletedAt, maxIncubationHours = rules.BiMaxIncubationHours },
                });
                outbox.Enqueue(AlertType, BiOverdueAlert(load, rules), load.FacilityId);
                told++;
            }
        }

        if (told > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return told;
    }

    /// <summary>The warning to a facility's <c>cssd.release</c> holders that a load's BI is still unread past the longest incubation.</summary>
    private static CssdAlert BiOverdueAlert(SterilizationLoad load, SterilizerRules rules)
    {
        var completed = IndiaClock.ToLocal(load.CompletedAt!.Value).ToString("dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture);
        return new CssdAlert(SupportServicesPermissions.CssdRelease, load.FacilityId,
            $"Biological indicator of load {load.CycleNumber} not read",
            $"{load.SterilizerName}: the biological indicator of load {load.CycleNumber}, whose cycle completed on {completed}, is still unread past the "
            + $"longest incubation ({rules.BiMaxIncubationHours} hours). It no longer counts as the sterilizer's BI test: read it and record the result.",
            $"/cssd/loads/{load.Id}", "warning");
    }

    /// <summary>
    /// The look-back of a failed BI, applied: every load of the sterilizer at its facility the window takes in is failed
    /// (released ones are recalled), their shelf and ward packs are pulled back and every issue is flagged, with one critical
    /// audit entry. The sterilizer is out of use after a failed BI in a valid cycle whether or not anything was recalled, so the
    /// audit entry and the alert to send to the facility once the transaction commits are always made.
    /// </summary>
    private async Task<(Guid FacilityId, string Title, string Body)?> ApplyLookBackAsync(
        SterilizationLoad failed, IReadOnlyCollection<SterilizerCycle> history, DateTimeOffset now, CancellationToken ct)
    {
        var window = SterilizerMonitoring.LookBack(history, SterilizerCycle.Of(failed));
        var (after, before) = (window.After, window.Before);
        var others = await db.Set<SterilizationLoad>().Include(l => l.Packs)
            .Where(l => l.FacilityId == failed.FacilityId && l.SterilizerKey == failed.SterilizerKey && l.Id != failed.Id && l.StartedAt != null
                        && (after == null || l.StartedAt > after) && (before == null || l.StartedAt < before))
            .ToListAsync(ct);
        List<SterilizationLoad> loads = [failed, .. others];
        var loadIds = loads.Select(l => l.Id).ToList();
        var issues = await db.Set<SetIssue>().Where(i => loadIds.Contains(i.LoadId)).ToListAsync(ct);
        var plan = CssdRecall.PlanLookBack(failed.Id, window,
            [.. loads.Select(l => new LoadSnapshot(l.Id, l.Status, l.StartedAt, l.ReleasedAt, [.. l.Packs.Select(p => new PackSnapshot(p.Id, p.Status, p.ReleasedEarly))]))],
            [.. issues.Select(i => new IssueSnapshot(i.Id, i.PackId, i.Status, i.PatientId, i.RecallFlaggedAt is not null))]);
        var unreleased = others.Where(l => plan.LoadsToFail.Contains(l.Id) && l.ReleasedAt is null).Select(l => l.CycleNumber).ToList();
        foreach (var load in others.Where(l => plan.LoadsToFail.Contains(l.Id)))
        {
            load.RecallInLookBack(failed.Id, failed.CycleNumber, now);
        }

        foreach (var pack in loads.SelectMany(l => l.Packs).Where(p => plan.PacksToRecall.Contains(p.Id)))
        {
            pack.Status = PackStatus.Recalled;
        }

        var loadById = loads.ToDictionary(l => l.Id);
        foreach (var issue in issues.Where(i => plan.IssuesToFlag.Contains(i.Id)))
        {
            var reason = issue.LoadId == failed.Id
                ? $"Load {failed.CycleNumber}: {failed.FailureReason}"
                : $"Load {loadById[issue.LoadId].CycleNumber}: look-back of load {failed.CycleNumber}, whose biological indicator failed.";
            issue.FlagRecall(Fit(reason, 300), now);
        }

        var recalled = loads.Where(l => plan.LoadsRecalled.Contains(l.Id)).OrderBy(l => l.StartedAt).ToList();
        var patients = await PatientNamesAsync(plan.PatientsOfEarlyReleasedPacks, ct);
        var early = recalled.Where(l => l.EarlyRelease is not null)
            .Select(l => new EarlyReleasedLoad(l.CycleNumber, l.EarlyRelease!.Value,
                [.. issues.Where(i => i.PatientId is { } patient && l.Packs.Any(p => p.Id == i.PackId) && patients.ContainsKey(patient))
                    .Select(i => patients[i.PatientId!.Value]).Distinct()]))
            .ToList();
        var outOfUse = SterilizerMonitoring.OutOfUse(history);

        audit.Add(new AuditEntry(AuditCategories.Clinical, "cssd.recall",
            $"Recall of load {failed.CycleNumber} on {failed.SterilizerName} and its look-back: {failed.FailureReason}")
        {
            EntityType = nameof(SterilizationLoad),
            EntityId = failed.Id.ToString(),
            Severity = AuditSeverity.Critical,
            Details = new
            {
                sterilizer = failed.SterilizerName,
                lastPassingBi = window.LastPass?.CycleNumber,
                lookBackAfter = window.After,
                lookBackBefore = window.Before,
                loadsRecalled = recalled.Select(l => l.CycleNumber).ToList(),
                loadsFailedBeforeRelease = unreleased,
                loadsReleasedEarly = early.Select(l => l.CycleNumber).ToList(),
                issues = plan.IssuesToFlag.Count,
                packs = plan.PacksToRecall.Count,
                patients = plan.PatientsExposed,
                outOfUse = outOfUse is not null,
                requalificationPasses = failed.RequalificationPasses,
            },
        });

        var (title, body) = CssdRecall.Alert(new RecallAlertFacts(
            failed.CycleNumber, failed.SterilizerName, window.LastPass?.CycleNumber, window.LastPass?.StartedAt,
            [.. recalled.Select(l => l.CycleNumber)], unreleased.Count, plan.IssuesToFlag.Count, plan.PacksToRecall.Count, plan.PatientsExposed.Count,
            early, outOfUse is not null, outOfUse?.PassesNeeded ?? SterilizerRules.PassesFor(failed.RequalificationPasses)));
        return (failed.FacilityId, title, body);
    }

    /// <summary>
    /// The recall of a released load's own packs when its BI failed but its cycle record does not show a valid cycle (so its
    /// BI does not test the sterilizer): its shelf and ward packs are pulled back and every issue is flagged, with one critical
    /// audit entry, as for any released load whose BI fails. The alert to send to the facility, or null when nothing is left
    /// to pull back or flag.
    /// </summary>
    private async Task<(Guid FacilityId, string Title, string Body)?> RecallOwnPacksAsync(SterilizationLoad load, DateTimeOffset now, CancellationToken ct)
    {
        var issues = await db.Set<SetIssue>().Where(i => i.LoadId == load.Id).ToListAsync(ct);
        var plan = CssdRecall.Plan(load.BiologicalIndicator, load.ReleasedAt is not null,
            [.. load.Packs.Select(p => new PackSnapshot(p.Id, p.Status, p.ReleasedEarly))],
            [.. issues.Select(i => new IssueSnapshot(i.Id, i.PackId, i.Status, i.PatientId, i.RecallFlaggedAt is not null))]);
        if (plan.IsEmpty)
        {
            return null;
        }

        foreach (var pack in load.Packs.Where(p => plan.PacksToRecall.Contains(p.Id)))
        {
            pack.Status = PackStatus.Recalled;
        }

        foreach (var issue in issues.Where(i => plan.IssuesToFlag.Contains(i.Id)))
        {
            issue.FlagRecall(Fit($"Load {load.CycleNumber}: {load.FailureReason}", 300), now);
        }

        audit.Add(new AuditEntry(AuditCategories.Clinical, "cssd.recall", $"Recall of load {load.CycleNumber} on {load.SterilizerName}: {load.FailureReason}")
        {
            EntityType = nameof(SterilizationLoad),
            EntityId = load.Id.ToString(),
            Severity = AuditSeverity.Critical,
            Details = new
            {
                sterilizer = load.SterilizerName,
                lookBack = false,
                why = "The load's cycle record does not show a valid cycle, so its BI does not test the sterilizer.",
                issues = plan.IssuesToFlag.Count,
                packs = plan.PacksToRecall.Count,
                patients = plan.PatientsExposed,
            },
        });

        var (title, body) = CssdRecall.OwnRecallAlert(load.CycleNumber, load.SterilizerName, plan);
        return (load.FacilityId, title, body);
    }

    /// <summary>
    /// Records, on each failed BI of the sterilizer that the change to the empty test cycle <paramref name="test"/> (its BI
    /// passed, or it was aborted while it held the count) leaves requalified, when it did: so the failure's look-back window and
    /// the sterilizer's return to use stay as they were, whatever changes later. Audited, naming the test cycle whose pass made
    /// the count.
    /// </summary>
    private async Task RecordRequalificationsAsync(SterilizationLoad test, IReadOnlyCollection<SterilizerCycle> history, CancellationToken ct)
    {
        var requalified = SterilizerMonitoring.Requalified(history);
        if (requalified.Count == 0)
        {
            return;
        }

        var at = requalified.ToDictionary(r => r.Failure.LoadId, r => r.At);
        var ids = at.Keys.ToList();
        foreach (var failure in await db.Set<SterilizationLoad>().Where(l => l.FacilityId == test.FacilityId && ids.Contains(l.Id)).ToListAsync(ct))
        {
            var by = history.FirstOrDefault(c => c.IsTestCycle && c.StartedAt == at[failure.Id])?.CycleNumber ?? test.CycleNumber;
            failure.RecordRequalification(at[failure.Id]);
            audit.Add(new AuditEntry(AuditCategories.Clinical, "cssd.sterilizer_requalified",
                $"{test.SterilizerName} back in use after the failed BI of load {failure.CycleNumber}: BI test cycle {by} passed")
            {
                EntityType = nameof(SterilizationLoad),
                EntityId = failure.Id.ToString(),
                Severity = AuditSeverity.Warning,
                Details = new { sterilizer = test.SterilizerName, testCycle = by, requalifiedAt = at[failure.Id], passes = SterilizerRules.PassesFor(failure.RequalificationPasses) },
            });
        }
    }

    /// <summary>
    /// "Name (UHID)" of each patient, for the recall alert of packs released early. The alert is kept and read later by CSSD, OT
    /// and quality staff who may not open a restricted record: it names such a patient by the initials whoever asked.
    /// </summary>
    private async Task<Dictionary<Guid, string>> PatientNamesAsync(IReadOnlyList<Guid> patientIds, CancellationToken ct)
    {
        if (patientIds.Count == 0)
        {
            return [];
        }

        var restricted = await guard.RestrictedPatientsAsync(patientIds, ct);
        return (await db.Set<Patient>().AsNoTracking().Where(p => patientIds.Contains(p.Id)).Select(p => new { p.Id, p.FullName, p.Uhid }).ToListAsync(ct))
            .ToDictionary(p => p.Id, p => $"{(restricted.Contains(p.Id) ? PatientNames.Restricted(p.FullName) : p.FullName)} ({p.Uhid})");
    }

    /// <summary>A set made an implant set since the load was packed makes it an implant load now.</summary>
    private async Task FollowContentsAsync(SterilizationLoad load, CancellationToken ct)
    {
        var setIds = load.Packs.Select(p => p.InstrumentSetId).Distinct().ToList();
        load.FollowContents(await db.Set<InstrumentSet>().AsNoTracking().Where(s => setIds.Contains(s.Id)).ToListAsync(ct));
    }

    /// <summary>
    /// A change that reads or changes the sterilizer's biological monitoring, made in a selected facility (as a new load is), in
    /// turn with every other on the same sterilizer, with its BI history and the facility's rules. What the change marked
    /// before refusing (a load its contents make an implant load) is kept.
    /// </summary>
    private async Task<Result<LoadDto>> SterilizerChangeAsync(
        Guid loadId, Func<SterilizationLoad, IReadOnlyCollection<SterilizerCycle>, SterilizerRules, DateTimeOffset, Task<Result>> change, CancellationToken ct)
    {
        if (currentUser.FacilityId is null)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var target = await db.Set<SterilizationLoad>().AsNoTracking().Where(l => l.Id == loadId).Select(l => new { l.FacilityId, l.SterilizerKey }).FirstOrDefaultAsync(ct);
        if (target is null)
        {
            return Error.NotFound("Sterilization load", loadId);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockSterilizerAsync(target.FacilityId, target.SterilizerKey, ct);
        var load = await db.Set<SterilizationLoad>().Include(l => l.Packs).FirstAsync(l => l.Id == loadId, ct);
        var rules = await RulesAsync(load.FacilityId, ct);
        var now = time.GetUtcNow();
        var history = await HistoryAsync(load.FacilityId, load.SterilizerKey, load.StartedAt ?? now, rules, ct);

        var result = await change(load, history, rules, now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result.IsFailure ? result.Error! : await ToDtoAsync(load, ct, With(history, load), rules);
    }

    private async Task<Result<LoadDto>> ChangeAsync(Guid loadId, Func<SterilizationLoad, DateTimeOffset, Task<Result>> change, CancellationToken ct)
    {
        var load = await db.Set<SterilizationLoad>().Include(l => l.Packs).FirstOrDefaultAsync(l => l.Id == loadId, ct);
        if (load is null)
        {
            return Error.NotFound("Sterilization load", loadId);
        }

        var result = await change(load, time.GetUtcNow());
        if (result.IsFailure)
        {
            return result.Error!;
        }

        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(load, ct);
    }

    private async Task LockSterilizerAsync(Guid facilityId, string sterilizerKey, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({SterilizerLockKey(facilityId, sterilizerKey)})", ct);

    /// <summary>The facility's biological monitoring rules, kept within what ST79 allows.</summary>
    private async Task<SterilizerRules> RulesAsync(Guid facilityId, CancellationToken ct) =>
        SterilizerRules.From(
            await settings.GetAsync<int?>(BiIntervalSetting, facilityId, ct),
            await settings.GetAsync<int?>(RequalificationPassesSetting, facilityId, ct),
            await settings.GetAsync<int?>(BiMaxIncubationSetting, facilityId, ct));

    /// <summary>
    /// The history of one sterilizer of the facility as a load at <paramref name="reference"/> (its start, or now) needs it,
    /// with the last passing BI before it and before each failed BI whose look-back may still take it in (see <see cref="HistoriesAsync"/>).
    /// </summary>
    private async Task<IReadOnlyCollection<SterilizerCycle>> HistoryAsync(Guid facilityId, string sterilizerKey, DateTimeOffset reference, SterilizerRules rules, CancellationToken ct) =>
        (await HistoriesAsync(facilityId, [sterilizerKey], reference, rules, lookBack: true, ct))[sterilizerKey];

    /// <summary>
    /// The BI test cycles of the facility's sterilizers named by <paramref name="keys"/> that their biological monitoring at
    /// <paramref name="reference"/> reads, and no more, so the reading does not grow with the years:
    /// <list type="bullet">
    /// <item>those since the start of the BI interval before the reference (rule 3, and the sterilizer's status now);</item>
    /// <item>each failed BI not yet requalified, or requalified after the reference, and the empty BI test cycles run since the
    /// earliest of them was recorded (out of use, and requalification);</item>
    /// <item>with <paramref name="lookBack"/>, the last passing BI before the reference and before each of those failures, however
    /// old: the look-back windows' starts, that of a BI about to fail included;</item>
    /// <item>the latest BI test cycle where none since the interval began was read, and the latest empty test cycle that qualified
    /// the sterilizer where none was read: single rows, however old.</item>
    /// </list>
    /// Only the facility's own loads, whatever facility the caller is in: never another facility's sterilizer of the same name.
    /// </summary>
    private async Task<Dictionary<string, IReadOnlyCollection<SterilizerCycle>>> HistoriesAsync(
        Guid facilityId, IReadOnlyCollection<string> keys, DateTimeOffset reference, SterilizerRules rules, bool lookBack, CancellationToken ct)
    {
        var started = db.Set<SterilizationLoad>().AsNoTracking()
            .Where(l => l.FacilityId == facilityId && keys.Contains(l.SterilizerKey) && l.StartedAt != null);
        var biCycles = started.Where(l => l.CarriesBiologicalIndicator == true || l.BiologicalIndicator != IndicatorResult.Pending);
        var cycles = new Dictionary<Guid, CycleRow>();
        void Read(IEnumerable<CycleRow> rows)
        {
            foreach (var row in rows)
            {
                cycles.TryAdd(row.Id, row);
            }
        }

        var intervalStart = IndiaClock.StartOfDayUtc(SterilizerMonitoring.Day(reference).AddDays(1 - rules.Days));
        Read(await Rows(biCycles.Where(l => l.StartedAt >= intervalStart)).ToListAsync(ct));

        // Only a failed BI in a valid cycle tests the sterilizer (and is ever requalified): one in an invalid cycle never needs reading again.
        var open = (await Rows(biCycles.Where(l => l.BiologicalIndicator == IndicatorResult.Fail && (l.RequalifiedAt == null || l.RequalifiedAt > reference)))
            .ToListAsync(ct)).Where(f => f.ToCycle().Failed).ToList();
        Read(open);
        if (open.Min(f => f.BiologicalReadAt ?? f.StartedAt) is { } earliestRecorded)
        {
            var failing = open.Select(f => f.SterilizerKey).Distinct().ToList();
            Read(await Rows(started.Where(l => failing.Contains(l.SterilizerKey) && !l.Packs.Any() && l.StartedAt > earliestRecorded)).ToListAsync(ct));
        }

        var anchors = new List<DateTimeOffset?>();
        if (lookBack)
        {
            foreach (var key in keys)
            {
                foreach (var before in open.Where(f => f.SterilizerKey == key).Select(f => f.StartedAt!.Value).Append(reference).Distinct())
                {
                    anchors.Add(await LastPassStartBeforeAsync(facilityId, key, before, ct));
                }
            }
        }

        var untested = keys.Where(k => !cycles.Values.Any(c => c.SterilizerKey == k && c.StartedAt >= intervalStart)).ToList();
        if (untested.Count > 0)
        {
            anchors.AddRange(await biCycles.Where(l => untested.Contains(l.SterilizerKey) && l.StartedAt < intervalStart)
                .GroupBy(l => l.SterilizerKey).Select(g => g.Max(l => l.StartedAt)).ToListAsync(ct));
        }

        var unqualified = keys.Where(k => !cycles.Values.Any(c => c.SterilizerKey == k && c.ToCycle().Qualifies)).ToList();
        if (unqualified.Count > 0)
        {
            anchors.AddRange(await started
                .Where(l => unqualified.Contains(l.SterilizerKey) && !l.Packs.Any() && l.BiologicalIndicator == IndicatorResult.Pass && l.Status == LoadStatus.Completed)
                .GroupBy(l => l.SterilizerKey).Select(g => g.Max(l => l.StartedAt)).ToListAsync(ct));
        }

        var times = anchors.OfType<DateTimeOffset>().Select(t => (DateTimeOffset?)t).Distinct().ToList();
        if (times.Count > 0)
        {
            Read(await Rows(biCycles.Where(l => times.Contains(l.StartedAt))).ToListAsync(ct));
        }

        var histories = new Dictionary<string, IReadOnlyCollection<SterilizerCycle>>();
        foreach (var key in keys)
        {
            histories[key] = cycles.Values.Where(c => c.SterilizerKey == key).Select(c => c.ToCycle()).ToList();
        }

        return histories;
    }

    /// <summary>
    /// The start of the last BI of the facility's sterilizer that passed in a valid cycle started before <paramref name="before"/>,
    /// on record however far back; null when it never passed one before then.
    /// </summary>
    private async Task<DateTimeOffset?> LastPassStartBeforeAsync(Guid facilityId, string sterilizerKey, DateTimeOffset before, CancellationToken ct)
    {
        const int Batch = 16;
        var passes = db.Set<SterilizationLoad>().AsNoTracking()
            .Where(l => l.FacilityId == facilityId && l.SterilizerKey == sterilizerKey && l.StartedAt < before
                        && l.BiologicalIndicator == IndicatorResult.Pass && l.ChemicalIndicator == IndicatorResult.Pass)
            .OrderByDescending(l => l.StartedAt).ThenBy(l => l.Id)
            .Select(l => new { l.StartedAt, l.Method, l.ChemicalIndicator, l.Class5Integrator, l.TemperatureC, l.ExposureMinutes });

        // A BI that passed in a cycle outside its parameters is rare: read a few at a time until a valid one.
        for (var skip = 0; ; skip += Batch)
        {
            var batch = await passes.Skip(skip).Take(Batch).ToListAsync(ct);
            if (batch.FirstOrDefault(p => SterilizationLoad.IsValidCycle(p.Method, p.ChemicalIndicator, p.Class5Integrator, p.TemperatureC, p.ExposureMinutes)) is { } pass)
            {
                return pass.StartedAt;
            }

            if (batch.Count < Batch)
            {
                return null;
            }
        }
    }

    /// <summary>The loads as the biological monitoring reads them.</summary>
    private static IQueryable<CycleRow> Rows(IQueryable<SterilizationLoad> loads) =>
        loads.Select(l => new CycleRow(l.SterilizerKey, l.Id, l.CycleNumber, l.Status, l.StartedAt, l.CompletedAt, !l.Packs.Any(), l.CarriesBiologicalIndicator,
            l.BiologicalIndicator, l.BiologicalReadAt, l.Method, l.ChemicalIndicator, l.Class5Integrator, l.TemperatureC, l.ExposureMinutes, l.RecalledByLoadId,
            l.RequalificationPasses, l.RequalifiedAt));

    /// <summary>The history with the load as it stands now, saved or not.</summary>
    private static List<SterilizerCycle> With(IReadOnlyCollection<SterilizerCycle> history, SterilizationLoad load) =>
        [.. history.Where(c => c.LoadId != load.Id), SterilizerCycle.Of(load)];

    private static SterilizerStatusDto Status(
        string name, string key, SterilizationMethod method, DateTimeOffset lastLoadedAt, IReadOnlyCollection<SterilizerCycle> history, SterilizerRules rules,
        DateTimeOffset now)
    {
        var last = history.Where(c => c.IsBiTest && c.StartedAt is not null).MaxBy(c => c.StartedAt);
        var outOfUse = SterilizerMonitoring.OutOfUse(history);
        return new SterilizerStatusDto(
            name,
            key,
            method,
            lastLoadedAt,
            last is null ? null : new SterilizerBiTestDto(last.LoadId, last.CycleNumber, last.StartedAt!.Value, last.BiologicalIndicator),
            SterilizerMonitoring.CurrentBiTest(history, Guid.Empty, now, rules, now) is null,
            outOfUse is null
                ? null
                : new SterilizerOutOfUseDto(outOfUse.Failure?.LoadId, outOfUse.Failure?.CycleNumber, outOfUse.Failure?.BiologicalReadAt, outOfUse.Passes,
                    outOfUse.PassesNeeded, SterilizerMonitoring.Describe(name, outOfUse)),
            rules.BiIntervalDays,
            rules.RequalificationPasses,
            rules.BiMaxIncubationHours);
    }

    private async Task<LoadDto> ToDtoAsync(
        SterilizationLoad load, CancellationToken ct, IReadOnlyCollection<SterilizerCycle>? history = null, SterilizerRules? rules = null)
    {
        var setIds = load.Packs.Select(p => p.InstrumentSetId).Distinct().ToList();
        var sets = await db.Set<InstrumentSet>().AsNoTracking().Where(s => setIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var washIds = load.Packs.Select(p => p.WashCycleId).OfType<Guid>().Distinct().ToList();
        var washNumbers = await db.Set<WashCycle>().AsNoTracking().Where(w => washIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.CycleNumber, ct);
        var recalledBy = load.RecalledByLoadId is { } byId
            ? await db.Set<SterilizationLoad>().AsNoTracking().Where(l => l.Id == byId).Select(l => l.CycleNumber).FirstOrDefaultAsync(ct)
            : null;
        var lookBack = load.BiologicalIndicator == IndicatorResult.Fail
            ? await db.Set<SterilizationLoad>().AsNoTracking().CountAsync(l => l.FacilityId == load.FacilityId && l.RecalledByLoadId == load.Id, ct)
            : 0;
        var now = time.GetUtcNow();
        rules ??= await RulesAsync(load.FacilityId, ct);
        history ??= With(await HistoryAsync(load.FacilityId, load.SterilizerKey, load.StartedAt ?? now, rules, ct), load);

        // What the load's contents make it now: a set made an implant set since it was packed makes it an implant load.
        load.FollowContents(sets.Values);
        var today = time.Today();
        return new LoadDto(
            load.Id, load.CycleNumber, load.SterilizerName, load.Method, load.Program, load.ContainsImplants, load.Status, load.LoadedAt, load.StartedAt,
            load.CompletedAt, load.TemperatureC, load.PressureKpa, load.ExposureMinutes, load.ChemicalIndicator, load.BiologicalIndicator,
            load.BiologicalIndicatorLot, load.BiologicalReadAt, load.OperatorName, load.ReleasedAt, load.ReleasedByName, load.FailureReason, load.Notes,
            load.Packs.OrderBy(p => p.PackNumber)
                .Select(p => new SterilePackDto(p.Id, p.PackNumber, p.LoadId, load.CycleNumber, p.InstrumentSetId, sets.GetValueOrDefault(p.InstrumentSetId)?.Name,
                    p.Status, p.SterileUntil, p.IsExpired(today), p.IssuedToDepartmentId, p.WashCycleId,
                    p.WashCycleId is { } washId ? washNumbers.GetValueOrDefault(washId) : null, p.ReleasedEarly))
                .ToList(),
            load.Version,
            load.CarriesBiologicalIndicator,
            load.Class5Integrator,
            load.EarlyRelease,
            load.EarlyReleaseReason,
            load.RecalledByLoadId,
            recalledBy,
            load.HoldFor(history, rules, now),
            Status(load.SterilizerName, load.SterilizerKey, load.Method, load.LoadedAt, history, rules, now),
            lookBack);
    }

    private static string Fit(string value, int max) => value.Length <= max ? value : value[..max];

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A load as the biological monitoring reads it from the database, made a <see cref="SterilizerCycle"/> in memory.</summary>
    private sealed record CycleRow(
        string SterilizerKey,
        Guid Id,
        string CycleNumber,
        LoadStatus Status,
        DateTimeOffset? StartedAt,
        DateTimeOffset? CompletedAt,
        bool IsTestCycle,
        bool? CarriesBiologicalIndicator,
        IndicatorResult BiologicalIndicator,
        DateTimeOffset? BiologicalReadAt,
        SterilizationMethod Method,
        IndicatorResult ChemicalIndicator,
        IndicatorResult? Class5Integrator,
        decimal? TemperatureC,
        int? ExposureMinutes,
        Guid? RecalledByLoadId,
        int? RequalificationPasses,
        DateTimeOffset? RequalifiedAt)
    {
        public SterilizerCycle ToCycle() =>
            new(Id, CycleNumber, Status, StartedAt, CompletedAt, IsTestCycle, CarriesBiologicalIndicator == true, BiologicalIndicator, BiologicalReadAt,
                ChemicalIndicator != IndicatorResult.Pending, SterilizationLoad.IsValidCycle(Method, ChemicalIndicator, Class5Integrator, TemperatureC, ExposureMinutes),
                RecalledByLoadId is not null, RequalificationPasses, RequalifiedAt);
    }
}
