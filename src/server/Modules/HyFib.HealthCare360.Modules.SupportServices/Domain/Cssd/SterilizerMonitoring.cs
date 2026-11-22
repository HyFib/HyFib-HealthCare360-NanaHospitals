using System.Text.RegularExpressions;
using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.SupportServices.Domain.Cssd;

/// <summary>
/// A facility's biological monitoring rules (AAMI ST79, NABH): how often each sterilizer needs a biological indicator (BI)
/// test cycle, how long a BI may stay unread before it stops counting, and how many empty BI test cycles in a row must pass
/// after a failed BI before the sterilizer takes loads again.
/// </summary>
/// <param name="BiIntervalDays">
/// A load without a BI of its own is released only when its sterilizer ran a BI test cycle that day or the days before it,
/// this many days in all (1: a BI on each day the sterilizer is used, as ST79 prefers; at most 7, ST79's weekly minimum).
/// </param>
/// <param name="RequalificationPasses">
/// Empty BI test cycles in a row that must pass after a failed BI (1 to 10). ST79 advises three after a failure with no cause
/// found. The count in force when a failure is recorded is kept on the failed load and applies to that failure; a later
/// change applies only to failures recorded after it.
/// </param>
/// <param name="BiMaxIncubationHours">
/// The longest a BI takes to read (1 to 168 hours, ethylene oxide BIs taking the longest): a BI still unread this long after
/// its cycle completed no longer counts as its sterilizer's BI test, and CSSD is told to read it.
/// </param>
public sealed record SterilizerRules(
    int BiIntervalDays = SterilizerRules.DefaultBiIntervalDays,
    int RequalificationPasses = SterilizerRules.DefaultRequalificationPasses,
    int BiMaxIncubationHours = SterilizerRules.DefaultBiMaxIncubationHours)
{
    public const int DefaultBiIntervalDays = 1;
    public const int MaxBiIntervalDays = 7;
    public const int DefaultRequalificationPasses = 1;
    public const int MaxRequalificationPasses = 10;
    public const int DefaultBiMaxIncubationHours = 48;
    public const int MaxBiMaxIncubationHours = 168;

    public static SterilizerRules Default { get; } = new();

    /// <summary>The rules as a facility set them, kept within what ST79 allows: the interval to 1–7 days, the passes to 1–10, the incubation to 1–168 hours.</summary>
    public static SterilizerRules From(int? biIntervalDays, int? requalificationPasses, int? biMaxIncubationHours) =>
        new(Math.Clamp(biIntervalDays ?? DefaultBiIntervalDays, 1, MaxBiIntervalDays),
            PassesFor(requalificationPasses),
            Math.Clamp(biMaxIncubationHours ?? DefaultBiMaxIncubationHours, 1, MaxBiMaxIncubationHours));

    /// <summary>
    /// The passes a failure asks for, from the count kept on it: within 1–10, and the default for a failure recorded before
    /// the count was kept (none was set then, so the default was in force).
    /// </summary>
    public static int PassesFor(int? kept) => Math.Clamp(kept ?? DefaultRequalificationPasses, 1, MaxRequalificationPasses);

    internal int Days => Math.Clamp(BiIntervalDays, 1, MaxBiIntervalDays);

    internal int Passes => PassesFor(RequalificationPasses);

    internal TimeSpan MaxIncubation => TimeSpan.FromHours(Math.Clamp(BiMaxIncubationHours, 1, MaxBiMaxIncubationHours));
}

/// <summary>
/// How loads are told to be from the same sterilizer, whose name is typed: its letters and digits in capitals ("Autoclave 1",
/// "autoclave-1" and "AUTOCLAVE1" are one sterilizer), or the name as it is when it has no letter or digit of A–Z and 0–9.
/// The database keeps the same key beside each load (<see cref="Sql"/>, a stored generated column), so the look-back finds
/// every load of the sterilizer however its name was typed. A spelling that makes another key ("Autoclave 01") is a
/// sterilizer with no BI test on record, which takes nothing but an empty BI test cycle until one passes.
/// </summary>
public static partial class SterilizerKeys
{
    public const int MaxLength = 100;

    /// <summary>The key as PostgreSQL computes it from the stored (trimmed) name: the same as <see cref="Of"/>.</summary>
    public const string Sql = "COALESCE(NULLIF(upper(regexp_replace(sterilizer_name, '[^A-Za-z0-9]+', '', 'g')), ''), sterilizer_name)";

    public static string Of(string name)
    {
        var trimmed = name.Trim();
        var key = NotLetterOrDigit().Replace(trimmed, string.Empty).ToUpperInvariant();
        return key.Length > 0 ? key : trimmed;
    }

    [GeneratedRegex("[^A-Za-z0-9]+")]
    private static partial Regex NotLetterOrDigit();
}

/// <summary>
/// One cycle of a sterilizer as its biological monitoring reads it: when it started and completed, whether it was an empty
/// BI test cycle, whether it carried a biological indicator and what the BI showed, whether the cycle ran to its end, and
/// whether it ran within its validated parameters with its chemical indicators passed. Only the BI of such a valid cycle
/// tests the sterilizer. A failed one keeps the passes it asks for and, once known, when the sterilizer requalified.
/// </summary>
/// <param name="IsTestCycle">An empty BI test cycle (no packs): the only cycle that qualifies a sterilizer or requalifies it after a failed BI.</param>
/// <param name="FailedByLookBack">The look-back of another load's failed BI failed it: its own BI tells nothing more.</param>
/// <param name="RequalificationPasses">For a failed BI, the passes in force when it was recorded (null: recorded before they were kept).</param>
/// <param name="RequalifiedAt">For a failed BI, when the sterilizer came back into use after it, as recorded once it did.</param>
public sealed record SterilizerCycle(
    Guid LoadId,
    string CycleNumber,
    LoadStatus Status,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    bool IsTestCycle,
    bool CarriesBiologicalIndicator,
    IndicatorResult BiologicalIndicator,
    DateTimeOffset? BiologicalReadAt,
    bool Completed,
    bool CycleValid,
    bool FailedByLookBack,
    int? RequalificationPasses,
    DateTimeOffset? RequalifiedAt)
{
    /// <summary>A BI test cycle: it carried a BI, or a BI result was recorded for it.</summary>
    public bool IsBiTest => CarriesBiologicalIndicator || BiologicalIndicator != IndicatorResult.Pending;

    /// <summary>Its BI passed in a valid cycle: the sterilizer was sterilizing when it ran.</summary>
    public bool Passed => CycleValid && BiologicalIndicator == IndicatorResult.Pass;

    /// <summary>Its BI failed in a valid cycle: the sterilizer may not have been sterilizing since its last pass.</summary>
    public bool Failed => CycleValid && BiologicalIndicator == IndicatorResult.Fail;

    /// <summary>When its BI result was recorded (its start, for a row with none): requalification counts the test cycles started after it.</summary>
    public DateTimeOffset? RecordedAt => BiologicalReadAt ?? StartedAt;

    /// <summary>The empty BI test cycles in a row its failed BI asks for: the count in force when it was recorded.</summary>
    public int PassesNeeded => SterilizerRules.PassesFor(RequalificationPasses);

    /// <summary>
    /// An empty BI test cycle that completed within its parameters with its indicators passed (and was not failed since) and
    /// whose BI passed: the sterilizer is qualified, as ST79 expects of one new to service.
    /// </summary>
    public bool Qualifies => IsTestCycle && Status == LoadStatus.Completed && BiologicalIndicator == IndicatorResult.Pass;

    /// <summary>Its BI is still unread longer after its cycle completed than the longest incubation: it no longer counts as a BI test.</summary>
    public bool Overdue(SterilizerRules rules, DateTimeOffset now) =>
        BiologicalIndicator == IndicatorResult.Pending && (CompletedAt ?? StartedAt) is { } from && now - from > rules.MaxIncubation;

    public static SterilizerCycle Of(SterilizationLoad load) =>
        new(load.Id, load.CycleNumber, load.Status, load.StartedAt, load.CompletedAt, load.IsTestCycle, load.CarriesBiologicalIndicator == true,
            load.BiologicalIndicator, load.BiologicalReadAt, load.ChemicalIndicator != IndicatorResult.Pending, load.CycleValid, load.RecalledByLoadId is not null,
            load.RequalificationPasses, load.RequalifiedAt);
}

/// <summary>
/// The loads a failed BI puts in doubt: every load started on its sterilizer after the last BI that passed before it
/// (<see cref="LastPass"/>; none, every load before it), up to the BI test cycle that brought the sterilizer back into use
/// (<see cref="Before"/>; none, every load since).
/// </summary>
public sealed record LookBackWindow(SterilizerCycle? LastPass, DateTimeOffset? Before)
{
    public DateTimeOffset? After => LastPass?.StartedAt;

    public bool Covers(DateTimeOffset? startedAt) =>
        startedAt is { } started && (After is not { } after || started > after) && (Before is not { } before || started < before);
}

/// <summary>
/// Why a sterilizer takes nothing but empty BI test cycles: a failed BI not yet followed by enough passing test cycles
/// (<see cref="Failure"/>, with the passes in a row so far and those it asks for), or, with no failure, no passed empty BI
/// test cycle on record at all (<see cref="Failure"/> null: a sterilizer new to HC360, or a new spelling of its name).
/// </summary>
public sealed record SterilizerOutOfUse(SterilizerCycle? Failure, int Passes, int PassesNeeded);

/// <summary>
/// Biological monitoring of a sterilizer from its cycles (AAMI ST79, NABH):
/// <list type="bullet">
/// <item>a sterilizer with no passed empty BI test cycle on record takes nothing else until one passes (<see cref="Qualified"/>);</item>
/// <item>a load without a BI of its own is released only on a BI test cycle of the sterilizer within the facility's interval
/// before it, its BI not failed nor unread past the longest incubation (<see cref="CurrentBiTest"/>);</item>
/// <item>a failed BI puts in doubt every load since the sterilizer's last passing BI (<see cref="LookBack"/>), and the sterilizer
/// takes nothing but empty BI test cycles until as many of them as the failure asks for, started after it was recorded, pass
/// in a row (<see cref="OutOfUse"/>).</item>
/// </list>
/// </summary>
public static class SterilizerMonitoring
{
    /// <summary>The last BI that passed in a valid cycle started before <paramref name="before"/>.</summary>
    public static SterilizerCycle? LastPassBefore(IEnumerable<SterilizerCycle> history, DateTimeOffset before) =>
        history.Where(c => c.Passed && c.StartedAt < before).MaxBy(c => c.StartedAt);

    /// <summary>
    /// When the sterilizer came back into use after <paramref name="failed"/>: as recorded on the failed load once it did, or
    /// else the start of the empty BI test cycle that made the passes in a row it asks for, counting only test cycles started
    /// after its result was recorded; null while it has not. A test cycle that failed its parameters, its chemical indicators
    /// or its BI starts the count again; one aborted, before its end or after it, or failed by a look-back is left out. One
    /// still running, or whose BI is still incubating, holds the count until its result is in: it may yet fail, so the passes
    /// after it are not in a row with those before it until it is read. Production loads never count, whatever their own BI
    /// showed.
    /// </summary>
    public static DateTimeOffset? RequalifiedAt(IEnumerable<SterilizerCycle> history, SterilizerCycle failed) =>
        failed.RequalifiedAt ?? Requalification(history, failed).At;

    /// <summary>The loads <paramref name="failed"/> puts in doubt: those since the last passing BI before it, until the sterilizer came back into use.</summary>
    public static LookBackWindow LookBack(IReadOnlyCollection<SterilizerCycle> history, SterilizerCycle failed) =>
        failed.StartedAt is { } startedAt
            ? new(LastPassBefore(history, startedAt), RequalifiedAt(history, failed))
            : new(null, DateTimeOffset.MinValue);

    /// <summary>
    /// The failed BIs not yet recorded as requalified that the history now shows requalified, each with the start of the test
    /// cycle that did it: what to record on each failed load.
    /// </summary>
    public static IReadOnlyList<(SterilizerCycle Failure, DateTimeOffset At)> Requalified(IReadOnlyCollection<SterilizerCycle> history) =>
    [
        .. history.Where(c => c.Failed && c.StartedAt is not null && c.RequalifiedAt is null)
            .Select(c => (Failure: c, Requalification(history, c).At))
            .Where(r => r.At is not null)
            .Select(r => (r.Failure, At: r.At!.Value)),
    ];

    /// <summary>The sterilizer has a passed empty BI test cycle on record (<see cref="SterilizerCycle.Qualifies"/>).</summary>
    public static bool Qualified(IEnumerable<SterilizerCycle> history) => history.Any(c => c.Qualifies);

    /// <summary>
    /// Why the sterilizer takes nothing but empty BI test cycles, or null when it is in use: the latest recorded of its failed
    /// BIs not yet requalified, with the passes in a row since it and those it asks for; else, when no passed empty BI test
    /// cycle is on record, its qualification.
    /// </summary>
    public static SterilizerOutOfUse? OutOfUse(IReadOnlyCollection<SterilizerCycle> history)
    {
        foreach (var failure in history.Where(c => c.Failed && c.StartedAt is not null && c.RequalifiedAt is null).OrderByDescending(c => c.RecordedAt))
        {
            var (at, passes) = Requalification(history, failure);
            if (at is null)
            {
                return new SterilizerOutOfUse(failure, passes, failure.PassesNeeded);
            }
        }

        return Qualified(history) ? null : new SterilizerOutOfUse(null, 0, 1);
    }

    /// <summary>
    /// Whether a load may go into, or start in, the sterilizer: while it is out of use after a failed BI
    /// (<c>cssd.sterilizer_out_of_use</c>), or has no passed empty BI test cycle on record (<c>cssd.sterilizer_not_qualified</c>),
    /// only an empty BI test cycle may.
    /// </summary>
    public static Result CheckInUse(string sterilizerName, IReadOnlyCollection<SterilizerCycle> history, bool hasPacks) =>
        hasPacks && OutOfUse(history) is { } outOfUse
            ? Error.Rule(outOfUse.Failure is null ? "cssd.sterilizer_not_qualified" : "cssd.sterilizer_out_of_use", Describe(sterilizerName, outOfUse))
            : Result.Success();

    /// <summary>Why the sterilizer is out of use and what brings it back, in words.</summary>
    public static string Describe(string sterilizerName, SterilizerOutOfUse outOfUse) =>
        outOfUse.Failure is { } failure
            ? $"{sterilizerName} is out of use: the biological indicator of load {failure.CycleNumber} failed. Only a BI test cycle (an empty "
              + "chamber with a BI) may run in it until "
              + (outOfUse.PassesNeeded == 1 ? "one passes." : $"{outOfUse.PassesNeeded} pass in a row ({outOfUse.Passes} so far).")
            : $"{sterilizerName} has no passed biological indicator test cycle on record: a sterilizer new to HC360, one not tested since the "
              + "upgrade, or a new spelling of a sterilizer's name. Only a BI test cycle (an empty chamber with a BI) may run in it until one passes.";

    /// <summary>The failed BI whose look-back takes in a load started at <paramref name="startedAt"/>, if any (the latest).</summary>
    public static SterilizerCycle? ImplicatingFailure(IReadOnlyCollection<SterilizerCycle> history, DateTimeOffset startedAt) =>
        history.Where(c => c.Failed && c.StartedAt is not null)
            .OrderByDescending(c => c.StartedAt)
            .FirstOrDefault(c => LookBack(history, c).Covers(startedAt));

    /// <summary>
    /// The BI test cycle that lets a load without a BI of its own be released: a valid one of the same sterilizer, its BI not
    /// failed nor still unread past the longest incubation at <paramref name="now"/>, not failed by a look-back, completed or released (an aborted one never counts), started no later
    /// than the load, on the load's hospital day or the days before it within the interval.
    /// </summary>
    public static SterilizerCycle? CurrentBiTest(
        IReadOnlyCollection<SterilizerCycle> history, Guid loadId, DateTimeOffset startedAt, SterilizerRules rules, DateTimeOffset now)
    {
        var from = Day(startedAt).AddDays(1 - rules.Days);
        return history
            .Where(c => c.LoadId != loadId && c.IsBiTest && c.Completed && c.CycleValid && c.BiologicalIndicator != IndicatorResult.Fail
                        && c.Status is LoadStatus.Completed or LoadStatus.Released
                        && !c.FailedByLookBack && !c.Overdue(rules, now)
                        && c.StartedAt is { } started && started <= startedAt && Day(started) >= from)
            .MaxBy(c => c.StartedAt);
    }

    /// <summary>The empty BI test cycles started after <paramref name="failed"/> was recorded, counted for passes in a row (see <see cref="RequalifiedAt"/>).</summary>
    private static (DateTimeOffset? At, int Passes) Requalification(IEnumerable<SterilizerCycle> history, SterilizerCycle failed)
    {
        if (failed.RecordedAt is not { } recordedAt)
        {
            return (null, 0);
        }

        var passes = 0;
        foreach (var cycle in history
                     .Where(c => c.IsTestCycle && c.IsBiTest && !c.FailedByLookBack && c.LoadId != failed.LoadId && c.StartedAt > recordedAt)
                     .OrderBy(c => c.StartedAt))
        {
            var unknown = !cycle.Completed || (cycle.CycleValid && cycle.BiologicalIndicator == IndicatorResult.Pending);

            // One aborted, before its end or after it, counts for neither: its BI cannot be recorded in the app, and it does
            // not qualify.
            if (cycle.Status == LoadStatus.Failed && (unknown || cycle.Passed))
            {
                continue;
            }

            // One still running, or whose BI is still incubating, may yet fail: no pass after it counts until it is read.
            if (unknown)
            {
                return (null, passes);
            }

            if (!cycle.Passed)
            {
                passes = 0;
                continue;
            }

            if (++passes >= failed.PassesNeeded)
            {
                return (cycle.StartedAt, passes);
            }
        }

        return (null, passes);
    }

    /// <summary>The hospital day (India) a cycle started on.</summary>
    internal static DateOnly Day(DateTimeOffset instant) => IndiaClock.LocalDate(instant);
}
