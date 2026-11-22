namespace HyFib.HealthCare360.Modules.SupportServices.Domain.Cssd;

public enum LoadStatus
{
    Loaded = 0,
    Running,
    Completed,
    Released,
    Failed,
}

public enum IndicatorResult
{
    Pending = 0,
    Pass,
    Fail,
}

/// <summary>Why a load was released before the biological evidence the rules ask for, on a clinical reason.</summary>
public enum EarlyReleaseKind
{
    /// <summary>An implant load released before its own biological indicator result, on a passed Class 5 integrator.</summary>
    BeforeBiologicalIndicator = 0,

    /// <summary>A load without a BI of its own released while its sterilizer's BI test cycle was overdue.</summary>
    BiologicalIndicatorOverdue,
}

/// <summary>Why a completed load cannot be released on the rules now, and whether it may be released early on a reason.</summary>
/// <param name="EarlyReleaseNeedsIntegrator">
/// Early release also needs a Class 5 integrator recorded as passed (an implant load carrying its BI); false where no early
/// release is possible at all (an implant load without a BI, a load in a look-back).
/// </param>
public sealed record ReleaseHold(string Code, string Message, bool CanReleaseEarly, bool EarlyReleaseNeedsIntegrator);

/// <summary>What a failed biological indicator recorded on a load calls for.</summary>
public enum BiFailureAction
{
    /// <summary>Nothing beyond failing the load: it was never released, and its cycle does not test the sterilizer.</summary>
    None = 0,

    /// <summary>
    /// The recall of the load's own packs and issues, with its alert: it was released, but its cycle record does not show a
    /// valid cycle, so its BI does not test the sterilizer (no look-back, nor out of use).
    /// </summary>
    RecallOwnPacks,

    /// <summary>The look-back of its sterilizer since the last passing BI, the load itself included, and the sterilizer out of use.</summary>
    LookBack,
}

/// <summary>A pack line of a new load: packs of one instrument set, and the passed wash cycle their trays came from.</summary>
public sealed record NewLoadPacks(InstrumentSet Set, int Quantity, Guid? WashCycleId = null);

/// <summary>
/// A new sterilizer load as CSSD packs it: <paramref name="MarkedImplantLoad"/> is the operator's tick, which the contents
/// overrule; <paramref name="CarriesBiologicalIndicator"/> says a BI (in a process challenge device) went into it.
/// </summary>
public sealed record NewSterilizationLoad(
    Guid FacilityId,
    string CycleNumber,
    string SterilizerName,
    SterilizationMethod Method,
    string? Program,
    bool MarkedImplantLoad,
    bool CarriesBiologicalIndicator,
    DateTimeOffset LoadedAt,
    string? OperatorName,
    Guid? OperatorUserId,
    string? Notes,
    IReadOnlyList<NewLoadPacks> Packs);

/// <summary>
/// One sterilizer cycle (batch/load) with its physical parameters and indicator results (CSSD-04). Packs are released on a
/// passed chemical indicator and valid parameters (parametric release) while the biological indicator (BI) incubates, but
/// only on biological evidence (AAMI ST79, NABH):
/// <list type="bullet">
/// <item>an implant load (any implant set in it, or ticked by the operator) is released only once its own BI passes, or early
/// on a clinical reason when it carries that BI and its Class 5 integrator passed;</item>
/// <item>a load without a BI of its own is released only when its sterilizer ran a BI test cycle within the facility's interval
/// before it, or early on a clinical reason;</item>
/// <item>a load the look-back of a failed BI takes in is never released.</item>
/// </list>
/// A failed BI fails the load and recalls every load of its sterilizer since the last passing BI (CSSD-05, <see cref="CssdRecall"/>);
/// the sterilizer then takes only empty BI test cycles until enough of them, run after the failure was recorded, pass.
/// </summary>
public sealed class SterilizationLoad : AuditableEntity, IFacilityScoped
{
    /// <summary>The shortest clinical reason an early release takes.</summary>
    public const int MinimumReasonLength = 10;

    public const string ImplantQuarantine = "cssd.implant_quarantine";
    public const string BiOverdue = "cssd.bi_overdue";
    public const string InLookBack = "cssd.load_in_lookback";
    public const string BiResultInLookBack = "cssd.bi_load_in_lookback";

    /// <summary>The refusal of a BI result on a load that was aborted or failed: it does not test the sterilizer.</summary>
    public const string BiResultOnFailedLoad = "cssd.bi_load_failed";

    public Guid FacilityId { get; set; }
    public string CycleNumber { get; set; } = string.Empty;
    public string SterilizerName { get; set; } = string.Empty;

    /// <summary>The sterilizer's key (<see cref="SterilizerKeys"/>), computed by the database from the name.</summary>
    public string SterilizerKey { get; set; } = string.Empty;

    public SterilizationMethod Method { get; set; }
    public string? Program { get; set; }

    /// <summary>An implant load: its contents make it one, or the operator marked it. Once one, never unmarked.</summary>
    public bool ContainsImplants { get; private set; }

    /// <summary>
    /// A biological indicator (in a process challenge device) went into the load: a BI test cycle. Null for a load made before
    /// HC360 recorded it: its BI, if it had one, counts once a result is recorded, and it stays on the list of BIs to read.
    /// </summary>
    public bool? CarriesBiologicalIndicator { get; set; }

    public DateTimeOffset LoadedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public decimal? TemperatureC { get; set; }
    public decimal? PressureKpa { get; set; }
    public int? ExposureMinutes { get; set; }
    public IndicatorResult ChemicalIndicator { get; set; }

    /// <summary>The Class 5 integrating indicator of the load's process challenge device, read with the cycle; null when it had none.</summary>
    public IndicatorResult? Class5Integrator { get; private set; }

    public IndicatorResult BiologicalIndicator { get; set; }
    public string? BiologicalIndicatorLot { get; set; }
    public DateTimeOffset? BiologicalReadAt { get; set; }
    public string? OperatorName { get; set; }
    public Guid? OperatorUserId { get; set; }
    public DateTimeOffset? ReleasedAt { get; set; }
    public Guid? ReleasedBy { get; set; }
    public string? ReleasedByName { get; set; }

    /// <summary>Released early, on <see cref="EarlyReleaseReason"/>; null when released on the rules.</summary>
    public EarlyReleaseKind? EarlyRelease { get; private set; }

    public string? EarlyReleaseReason { get; private set; }

    /// <summary>The load whose failed BI recalled this one in its look-back.</summary>
    public Guid? RecalledByLoadId { get; private set; }

    /// <summary>
    /// For a failed BI, the empty BI test cycles in a row that must pass after it: the facility's count in force when it was
    /// recorded, so a later change of the setting applies only to failures recorded after it. Null for a failure recorded
    /// before the count was kept, which takes the default (<see cref="SterilizerRules.PassesFor"/>).
    /// </summary>
    public int? RequalificationPasses { get; private set; }

    /// <summary>For a failed BI, when the sterilizer came back into use after it: the start of the test cycle that made its passes.</summary>
    public DateTimeOffset? RequalifiedAt { get; private set; }

    /// <summary>When CSSD was told that the load's BI was still unread past the longest incubation (once).</summary>
    public DateTimeOffset? BiOverdueAlertedAt { get; private set; }

    public LoadStatus Status { get; set; }
    public string? FailureReason { get; set; }
    public string? Notes { get; set; }
    public List<SterilePack> Packs { get; set; } = [];

    /// <summary>The load failed after its packs were released: they must be traced and recalled.</summary>
    public bool RequiresRecall => Status == LoadStatus.Failed && ReleasedAt is not null;

    /// <summary>A BI test cycle with no packs (an empty chamber), run to test the sterilizer.</summary>
    public bool IsTestCycle => Packs.Count == 0;

    /// <summary>A load made before HC360 recorded whether it carries a BI, with no result recorded: a BI may be incubating for it.</summary>
    private bool BiUnknown => CarriesBiologicalIndicator is null && BiologicalIndicator == IndicatorResult.Pending;

    /// <summary>A BI test cycle: it carried a BI, or a BI result was recorded for it.</summary>
    public bool IsBiTest => CarriesBiologicalIndicator == true || BiologicalIndicator != IndicatorResult.Pending;

    /// <summary>
    /// What its failed BI calls for: the look-back of its sterilizer when its cycle was valid; else, when it had been released,
    /// the recall of its own packs; else nothing more (see <see cref="BiFailureAction"/>).
    /// </summary>
    public BiFailureAction BiFailureAction =>
        BiologicalIndicator != IndicatorResult.Fail ? BiFailureAction.None
        : CycleValid ? BiFailureAction.LookBack
        : RequiresRecall ? BiFailureAction.RecallOwnPacks
        : BiFailureAction.None;

    /// <summary>
    /// The cycle ran within its validated parameters with its chemical indicator (and integrator, when it had one) passed: only
    /// then does its BI test the sterilizer.
    /// </summary>
    public bool CycleValid => IsValidCycle(Method, ChemicalIndicator, Class5Integrator, TemperatureC, ExposureMinutes);

    public static bool IsValidCycle(SterilizationMethod method, IndicatorResult chemicalIndicator, IndicatorResult? integrator, decimal? temperatureC, int? exposureMinutes) =>
        chemicalIndicator == IndicatorResult.Pass && integrator != IndicatorResult.Fail
        && temperatureC is { } temperature && exposureMinutes is { } minutes && SterilizationParameters.Check(method, temperature, minutes).IsWithinRange;

    /// <summary>
    /// A new load, numbered "{cycle}-001…" pack by pack. Its contents decide whether it is an implant load; an implant load
    /// must carry a BI; a load without packs is a BI test cycle and must carry one; and a sterilizer out of use after a failed
    /// BI, or with no passed empty BI test cycle on record, takes nothing but such a test cycle.
    /// </summary>
    public static Result<SterilizationLoad> Open(NewSterilizationLoad spec, IReadOnlyCollection<SterilizerCycle> sterilizerHistory)
    {
        var packs = spec.Packs.Sum(p => p.Quantity);
        if (packs == 0 && !spec.CarriesBiologicalIndicator)
        {
            return Error.Rule("cssd.load_empty", "Add at least one pack to the load, or put a biological indicator in it to run it empty as a BI test cycle.");
        }

        var implantSets = spec.Packs.Where(p => p.Set.IsImplantSet).Select(p => p.Set.Name).Distinct().ToList();
        var implantLoad = spec.MarkedImplantLoad || implantSets.Count > 0;
        if (implantLoad && !spec.CarriesBiologicalIndicator)
        {
            return Error.Rule("cssd.implant_needs_bi",
                (implantSets.Count > 0
                    ? $"{string.Join(", ", implantSets)} {(implantSets.Count == 1 ? "is an implant set" : "are implant sets")}, so this is an implant load: "
                    : "An implant load must carry a biological indicator: ")
                + "put a BI in it, in a process challenge device with a Class 5 integrator. It is released once the BI passes.");
        }

        var inUse = SterilizerMonitoring.CheckInUse(spec.SterilizerName.Trim(), sterilizerHistory, packs > 0);
        if (inUse.IsFailure)
        {
            return inUse.Error!;
        }

        var load = new SterilizationLoad
        {
            FacilityId = spec.FacilityId,
            CycleNumber = spec.CycleNumber,
            SterilizerName = spec.SterilizerName.Trim(),
            SterilizerKey = SterilizerKeys.Of(spec.SterilizerName),
            Method = spec.Method,
            Program = spec.Program,
            CarriesBiologicalIndicator = spec.CarriesBiologicalIndicator,
            LoadedAt = spec.LoadedAt,
            OperatorName = spec.OperatorName,
            OperatorUserId = spec.OperatorUserId,
            Status = LoadStatus.Loaded,
            Notes = spec.Notes,
        };

        if (implantLoad)
        {
            load.MarkImplantLoad();
        }

        var sequence = 0;
        foreach (var line in spec.Packs)
        {
            for (var i = 0; i < line.Quantity; i++)
            {
                sequence++;
                load.Packs.Add(new SterilePack
                {
                    FacilityId = spec.FacilityId,
                    LoadId = load.Id,
                    InstrumentSetId = line.Set.Id,
                    WashCycleId = line.WashCycleId,
                    PackNumber = $"{spec.CycleNumber}-{sequence:000}",
                    ShelfLifeDays = line.Set.ShelfLifeDays,
                    Status = PackStatus.InProcess,
                });
            }
        }

        return load;
    }

    /// <summary>Marks the load as an implant load (the operator's tick, or what its contents make it). It is never unmarked.</summary>
    public void MarkImplantLoad() => ContainsImplants = true;

    /// <summary>
    /// The load as its contents make it now: an implant set in it (one marked so since it was packed too) makes it an implant
    /// load. Contents without one never unmark it.
    /// </summary>
    public void FollowContents(IEnumerable<InstrumentSet> sets)
    {
        if (sets.Any(s => s.IsImplantSet))
        {
            MarkImplantLoad();
        }
    }

    public Result Start(DateTimeOffset now)
    {
        if (Status != LoadStatus.Loaded)
        {
            return Error.Rule("cssd.load_not_loaded", "Only a loaded cycle can be started.");
        }

        if (Packs.Count == 0 && CarriesBiologicalIndicator != true)
        {
            return Error.Rule("cssd.load_empty", "Add at least one pack to the load, or a biological indicator to run it as a BI test cycle.");
        }

        Status = LoadStatus.Running;
        StartedAt = now;
        return Result.Success();
    }

    /// <summary>
    /// Records the cycle printout. A cycle outside the validated parameters, with a failed chemical indicator or with a failed
    /// Class 5 integrator fails at once and its packs go back for reprocessing; the result tells the caller which way it went.
    /// </summary>
    public Result Complete(decimal temperatureC, decimal? pressureKpa, int exposureMinutes, IndicatorResult chemicalIndicator, DateTimeOffset now,
        IndicatorResult? class5Integrator = null)
    {
        if (Status != LoadStatus.Running)
        {
            return Error.Rule("cssd.load_not_running", "Only a running cycle can be completed.");
        }

        if (chemicalIndicator == IndicatorResult.Pending)
        {
            return Error.Rule("cssd.ci_required", "Read the chemical indicator before completing the cycle.");
        }

        TemperatureC = temperatureC;
        PressureKpa = pressureKpa;
        ExposureMinutes = exposureMinutes;
        ChemicalIndicator = chemicalIndicator;
        Class5Integrator = class5Integrator is IndicatorResult.Pending ? null : class5Integrator;
        CompletedAt = now;

        var parameters = SterilizationParameters.Check(Method, temperatureC, exposureMinutes);
        if (!parameters.IsWithinRange)
        {
            MarkFailed($"Cycle parameters outside the validated range: {parameters.Message}", now);
        }
        else if (chemicalIndicator == IndicatorResult.Fail)
        {
            MarkFailed("Chemical indicator failed.", now);
        }
        else if (Class5Integrator == IndicatorResult.Fail)
        {
            MarkFailed("Class 5 integrator failed.", now);
        }
        else
        {
            Status = LoadStatus.Completed;
        }

        return Result.Success();
    }

    /// <summary>
    /// Why the load cannot be released on the rules at <paramref name="now"/>, or null when it can (or is not a completed load).
    /// </summary>
    public ReleaseHold? HoldFor(IReadOnlyCollection<SterilizerCycle> sterilizerHistory, SterilizerRules rules, DateTimeOffset now)
    {
        if (Status != LoadStatus.Completed || StartedAt is not { } startedAt)
        {
            return null;
        }

        if (SterilizerMonitoring.ImplicatingFailure(sterilizerHistory, startedAt) is { } failure && failure.LoadId != Id)
        {
            return new ReleaseHold(InLookBack,
                $"The biological indicator of load {failure.CycleNumber} on {SterilizerName} failed, and this load ran after the sterilizer's last passing BI "
                + "before it: it is never released. Send its packs for reprocessing.",
                CanReleaseEarly: false, EarlyReleaseNeedsIntegrator: false);
        }

        // An implant load goes out early only on its own BI's process challenge device: a BI that may yet fail, and a Class 5
        // integrator that passed. One without a BI (its set made an implant set after it was packed) has neither.
        if (ContainsImplants && BiologicalIndicator != IndicatorResult.Pass)
        {
            return new ReleaseHold(ImplantQuarantine,
                IsBiTest
                    ? "Implant load: it is released once its biological indicator passes (read 1 to 48 hours after the cycle)."
                    : BiUnknown
                        ? "Implant load made before HC360 recorded whether a load carries a BI, so it may have one incubating: record its BI result, or "
                          + "run it again with a BI and a Class 5 integrator."
                        : "Implant load without a biological indicator: abort it and run it again with a BI and a Class 5 integrator.",
                CanReleaseEarly: IsBiTest && Class5Integrator == IndicatorResult.Pass, EarlyReleaseNeedsIntegrator: IsBiTest);
        }

        if (!IsBiTest && SterilizerMonitoring.CurrentBiTest(sterilizerHistory, Id, startedAt, rules, now) is null)
        {
            return new ReleaseHold(BiOverdue,
                $"{SterilizerName} had no biological indicator test cycle {(rules.Days == 1 ? "earlier on the day" : $"in the {rules.Days} days up to the time")} "
                + "this load ran (a BI unread past the longest incubation does not count), and "
                + (BiUnknown
                    ? "it is not recorded whether this load carries a BI of its own (it was made before HC360 recorded that): record its BI result, or run it "
                      + "again with a BI, or release it early on a clinical reason."
                    : "the load carries no BI of its own. Abort it and run it again with a BI, or release it early on a clinical reason."),
                CanReleaseEarly: true, EarlyReleaseNeedsIntegrator: false);
        }

        return null;
    }

    /// <summary>Releases the packs to the shelf, each dated by its set's shelf life, when nothing holds the load.</summary>
    public Result Release(IReadOnlyCollection<SterilizerCycle> sterilizerHistory, SterilizerRules rules, Guid? userId, string? userName, DateOnly today, DateTimeOffset now)
    {
        var releasable = CheckReleasable();
        if (releasable.IsFailure)
        {
            return releasable;
        }

        if (HoldFor(sterilizerHistory, rules, now) is { } hold)
        {
            return Error.Rule(hold.Code, hold.Message);
        }

        MarkReleased(userId, userName, today, now);
        return Result.Success();
    }

    /// <summary>
    /// Releases a held load early, on a clinical reason of at least <see cref="MinimumReasonLength"/> characters: an implant load
    /// before its BI result only when it carries that BI and its Class 5 integrator was recorded as passed, a load whose
    /// sterilizer's BI test is overdue on the reason alone. The load and its packs are marked as released early; the result is
    /// the hold that was overridden.
    /// </summary>
    public Result<ReleaseHold> ReleaseEarly(IReadOnlyCollection<SterilizerCycle> sterilizerHistory, SterilizerRules rules, string? reason, Guid? userId,
        string? userName, DateOnly today, DateTimeOffset now)
    {
        var releasable = CheckReleasable();
        if (releasable.IsFailure)
        {
            return releasable.Error!;
        }

        var why = reason?.Trim();
        if (why is null || why.Length < MinimumReasonLength)
        {
            return Error.Rule("cssd.early_release_reason", $"Give the clinical reason for releasing the load early (at least {MinimumReasonLength} characters).");
        }

        if (HoldFor(sterilizerHistory, rules, now) is not { } hold)
        {
            return Error.Rule("cssd.not_held", "Nothing holds this load: release it as usual.");
        }

        if (!hold.CanReleaseEarly)
        {
            return hold.EarlyReleaseNeedsIntegrator
                ? Error.Rule("cssd.integrator_not_passed",
                    "An implant load goes out before its biological indicator result only on a Class 5 integrator, in its process challenge device, recorded "
                    + "as passed with the cycle. Wait for the BI result.")
                : Error.Rule(hold.Code, hold.Message);
        }

        EarlyRelease = hold.Code == ImplantQuarantine ? EarlyReleaseKind.BeforeBiologicalIndicator : EarlyReleaseKind.BiologicalIndicatorOverdue;
        EarlyReleaseReason = why;
        MarkReleased(userId, userName, today, now);
        return hold;
    }

    /// <summary>
    /// Records the biological indicator (read 1–48 hours after the cycle). A failure fails the load and keeps the passes the
    /// facility's <paramref name="rules"/> ask for after it. A load the look-back of another's failed BI failed takes no result:
    /// its packs are recalled or reprocessed whatever its own BI shows, and a pass would not test the sterilizer after the failure.
    /// </summary>
    public Result RecordBiologicalIndicator(IndicatorResult result, string? lot, DateTimeOffset now, SterilizerRules rules)
    {
        if (Status is LoadStatus.Loaded or LoadStatus.Running)
        {
            return Error.Rule("cssd.bi_too_early", "Read the biological indicator after the cycle has completed.");
        }

        if (RecalledByLoadId is not null)
        {
            return Error.Rule(BiResultInLookBack,
                "This load was failed in the look-back of another load's failed biological indicator: its packs are recalled or reprocessed "
                + "whatever its own BI shows, so its result is not recorded. Run an empty BI test cycle to bring the sterilizer back into use.");
        }

        if (result == IndicatorResult.Pending)
        {
            return Error.Rule("cssd.bi_result_required", "Record the biological indicator as passed or failed.");
        }

        if (BiologicalIndicator != IndicatorResult.Pending)
        {
            return Error.Rule("cssd.bi_recorded", "The biological indicator has already been recorded for this load.");
        }

        // An aborted cycle, or one that failed its parameters or indicators, does not test the sterilizer: a failed BI recorded on
        // it would start a look-back and take the sterilizer out of use for a cycle biological monitoring leaves out.
        if (Status == LoadStatus.Failed)
        {
            return Error.Rule(BiResultOnFailedLoad,
                "This cycle was aborted or failed, so it does not test the sterilizer: its biological indicator is not recorded. Run an empty BI test cycle to test it.");
        }

        // A BI result is what a BI test cycle gives: the load carried one, ticked or not.
        CarriesBiologicalIndicator = true;
        BiologicalIndicator = result;
        BiologicalIndicatorLot = string.IsNullOrWhiteSpace(lot) ? null : lot.Trim();
        BiologicalReadAt = now;
        if (result == IndicatorResult.Fail)
        {
            RequalificationPasses = rules.Passes;
            MarkFailed("Biological indicator failed.", now);
        }

        return Result.Success();
    }

    /// <summary>Records when the sterilizer came back into use after this load's failed BI; once recorded, it stays.</summary>
    public void RecordRequalification(DateTimeOffset at) => RequalifiedAt ??= at;

    /// <summary>
    /// The load's BI, which it carries, is still unread longer after its cycle completed than the facility's longest incubation:
    /// it no longer counts as its sterilizer's BI test, and CSSD is to be told (once, <see cref="MarkBiOverdueAlerted"/>).
    /// </summary>
    public bool BiologicalIndicatorOverdue(SterilizerRules rules, DateTimeOffset now) =>
        CarriesBiologicalIndicator == true && Status is (LoadStatus.Completed or LoadStatus.Released) && BiOverdueAlertedAt is null
        && BiologicalIndicator == IndicatorResult.Pending && (CompletedAt ?? StartedAt) is { } from && now - from > rules.MaxIncubation;

    public void MarkBiOverdueAlerted(DateTimeOffset now) => BiOverdueAlertedAt ??= now;

    /// <summary>
    /// Fails the load in the look-back of <paramref name="failedCycleNumber"/>'s failed BI: a released load is recalled, an
    /// unreleased one is never released and its packs go back for reprocessing.
    /// </summary>
    public void RecallInLookBack(Guid failedLoadId, string failedCycleNumber, DateTimeOffset now)
    {
        if (Status is LoadStatus.Loaded or LoadStatus.Failed)
        {
            return;
        }

        RecalledByLoadId = failedLoadId;
        MarkFailed($"Look-back: the biological indicator of load {failedCycleNumber} on this sterilizer failed.", now);
    }

    /// <summary>Operator aborts a cycle (power failure, door fault…) before release.</summary>
    public Result Abort(string reason, DateTimeOffset now)
    {
        if (Status is LoadStatus.Released or LoadStatus.Failed)
        {
            return Error.Rule("cssd.load_closed", "A released or failed load cannot be aborted. Record a failed biological indicator to recall a released load.");
        }

        MarkFailed(reason.Trim(), now);
        return Result.Success();
    }

    private Result CheckReleasable()
    {
        if (Status != LoadStatus.Completed)
        {
            return Error.Rule("cssd.load_not_releasable",
                Status == LoadStatus.Released ? "This load has already been released." : "Only a completed cycle with valid parameters can be released.");
        }

        if (ChemicalIndicator != IndicatorResult.Pass)
        {
            return Error.Rule("cssd.ci_not_passed", "The chemical indicator must pass before release.");
        }

        if (IsTestCycle)
        {
            return Error.Rule("cssd.test_cycle", "A BI test cycle holds no packs: there is nothing to release.");
        }

        return Result.Success();
    }

    private void MarkReleased(Guid? userId, string? userName, DateOnly today, DateTimeOffset now)
    {
        Status = LoadStatus.Released;
        ReleasedAt = now;
        ReleasedBy = userId;
        ReleasedByName = userName;
        foreach (var pack in Packs)
        {
            pack.MarkSterile(today);
            pack.ReleasedEarly = EarlyRelease is not null;
        }
    }

    private void MarkFailed(string reason, DateTimeOffset now)
    {
        Status = LoadStatus.Failed;
        FailureReason = reason;
        CompletedAt ??= now;
        foreach (var pack in Packs.Where(p => p.Status == PackStatus.InProcess))
        {
            pack.Status = PackStatus.Reprocess;
        }
    }
}
