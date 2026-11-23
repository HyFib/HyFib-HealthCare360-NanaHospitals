using System.Globalization;
using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.SupportServices.Domain.Cssd;

/// <param name="ReleasedEarly">The pack's load was released early, on a reason (<see cref="SterilePack.ReleasedEarly"/>).</param>
public sealed record PackSnapshot(Guid PackId, PackStatus Status, bool ReleasedEarly = false);

public sealed record IssueSnapshot(Guid IssueId, Guid PackId, SetIssueStatus Status, Guid? PatientId, bool AlreadyFlagged);

/// <summary>A load of the sterilizer as the look-back reads it.</summary>
public sealed record LoadSnapshot(Guid LoadId, LoadStatus Status, DateTimeOffset? StartedAt, DateTimeOffset? ReleasedAt, IReadOnlyCollection<PackSnapshot> Packs);

/// <summary>What a recall must touch.</summary>
public sealed record RecallPlan(IReadOnlyList<Guid> IssuesToFlag, IReadOnlyList<Guid> PacksToRecall, IReadOnlyList<Guid> PatientsExposed)
{
    public static RecallPlan None { get; } = new([], [], []);

    public bool IsEmpty => IssuesToFlag.Count == 0 && PacksToRecall.Count == 0;
}

/// <summary>
/// What the look-back of a failed BI must touch: the loads to fail (released ones are recalled, unreleased ones never leave
/// CSSD), the packs to pull back from the shelf and the wards, the issues to flag, the patients the packs reached, and among
/// them the patients of packs released early.
/// </summary>
public sealed record LookBackPlan(
    IReadOnlyList<Guid> LoadsToFail,
    IReadOnlyList<Guid> LoadsRecalled,
    IReadOnlyList<Guid> PacksToRecall,
    IReadOnlyList<Guid> IssuesToFlag,
    IReadOnlyList<Guid> PatientsExposed,
    IReadOnlyList<Guid> PatientsOfEarlyReleasedPacks)
{
    public bool IsEmpty => LoadsToFail.Count == 0 && IssuesToFlag.Count == 0 && PacksToRecall.Count == 0;
}

/// <summary>A load released early that the recall takes in, with the patients its packs were used on ("Name (UHID)").</summary>
public sealed record EarlyReleasedLoad(string CycleNumber, EarlyReleaseKind Kind, IReadOnlyList<string> Patients);

/// <summary>A look-back recall as its alert tells it.</summary>
public sealed record RecallAlertFacts(
    string FailedCycleNumber,
    string SterilizerName,
    string? LastPassCycleNumber,
    DateTimeOffset? LastPassStartedAt,
    IReadOnlyList<string> LoadsRecalled,
    int LoadsFailedBeforeRelease,
    int IssuesFlagged,
    int PacksPulledBack,
    int PatientsExposed,
    IReadOnlyList<EarlyReleasedLoad> EarlyReleased,
    bool OutOfUse,
    int PassesNeeded);

/// <summary>
/// Recall by load (CSSD-05). When a released load's biological indicator fails, every pack from it is suspect: packs
/// still on the shelf or on a ward are pulled back, and every issue is flagged — including packs already used or
/// returned, because their patients must be reviewed by infection control. Nothing is recalled unless the biological
/// indicator failed after release (an unreleased failed load never left CSSD). A failed BI of a valid cycle also recalls
/// every load of the sterilizer since its last passing BI (<see cref="PlanLookBack"/>), in one recall with one alert.
/// </summary>
public static class CssdRecall
{
    /// <summary>The longest alert body the in-app notifications keep.</summary>
    public const int MaxAlertBody = 1000;

    private const int Listed = 5;

    public static RecallPlan Plan(
        IndicatorResult biologicalIndicator, bool wasReleased, IReadOnlyCollection<PackSnapshot> packs, IReadOnlyCollection<IssueSnapshot> issues)
    {
        if (biologicalIndicator != IndicatorResult.Fail || !wasReleased)
        {
            return RecallPlan.None;
        }

        var issuesToFlag = issues.Where(i => !i.AlreadyFlagged).Select(i => i.IssueId).ToList();
        var packsToRecall = packs.Where(p => p.Status is PackStatus.Available or PackStatus.Issued).Select(p => p.PackId).ToList();
        var patients = issues.Where(i => i.PatientId is not null).Select(i => i.PatientId!.Value).Distinct().ToList();
        return new RecallPlan(issuesToFlag, packsToRecall, patients);
    }

    /// <summary>
    /// The look-back of <paramref name="failedLoadId"/>'s failed BI over the loads of its sterilizer: the failed load and every
    /// load the window covers. Released loads are recalled (their shelf and ward packs pulled back, every issue flagged, used
    /// or returned packs too, for infection control); running and completed ones are failed, never to be released; loads not
    /// started, and loads already failed, are left as they are.
    /// </summary>
    public static LookBackPlan PlanLookBack(Guid failedLoadId, LookBackWindow window, IReadOnlyCollection<LoadSnapshot> loads, IReadOnlyCollection<IssueSnapshot> issues)
    {
        var taken = loads.Where(l => l.LoadId == failedLoadId || window.Covers(l.StartedAt)).ToList();
        var toFail = taken.Where(l => l.LoadId != failedLoadId && l.Status is LoadStatus.Running or LoadStatus.Completed or LoadStatus.Released)
            .Select(l => l.LoadId).ToList();
        var released = taken.Where(l => l.ReleasedAt is not null).ToList();
        var packs = released.SelectMany(l => l.Packs).ToList();
        var packIds = packs.Select(p => p.PackId).ToHashSet();
        var early = packs.Where(p => p.ReleasedEarly).Select(p => p.PackId).ToHashSet();
        var reached = issues.Where(i => packIds.Contains(i.PackId)).ToList();
        return new LookBackPlan(
            toFail,
            [.. released.Select(l => l.LoadId)],
            [.. packs.Where(p => p.Status is PackStatus.Available or PackStatus.Issued).Select(p => p.PackId)],
            [.. reached.Where(i => !i.AlreadyFlagged).Select(i => i.IssueId)],
            [.. reached.Where(i => i.PatientId is not null).Select(i => i.PatientId!.Value).Distinct()],
            [.. reached.Where(i => i.PatientId is not null && early.Contains(i.PackId)).Select(i => i.PatientId!.Value).Distinct()]);
    }

    /// <summary>
    /// The one critical alert of a look-back recall: which BI failed, how far back the recall goes, what it pulled back, the
    /// loads released early with the patients their packs were used on, and that the sterilizer is out of use.
    /// </summary>
    public static (string Title, string Body) Alert(RecallAlertFacts facts)
    {
        var others = facts.LoadsRecalled.Count(c => c != facts.FailedCycleNumber);
        var title = $"CSSD recall: load {facts.FailedCycleNumber}" + (others > 0 ? $" and {others} more on {facts.SterilizerName}" : string.Empty);

        var body = new List<string>
        {
            $"Biological indicator of load {facts.FailedCycleNumber} on {facts.SterilizerName} failed.",
            facts.LastPassCycleNumber is { } pass && facts.LastPassStartedAt is { } passedAt
                ? $"Look-back to its last passing BI (load {pass}, {IndiaClock.ToLocal(passedAt).ToString("dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture)}):"
                : $"No passing BI on record before it: every load of {facts.SterilizerName} before it is taken in:",
            $"{Count(facts.LoadsRecalled.Count, "released load")} recalled{List(facts.LoadsRecalled)}, {Count(facts.LoadsFailedBeforeRelease, "unreleased load")} failed;"
            + $" {Count(facts.IssuesFlagged, "issued pack")} flagged, {Count(facts.PacksPulledBack, "pack")} pulled back; {Count(facts.PatientsExposed, "patient")} may be affected.",
        };

        foreach (var load in facts.EarlyReleased)
        {
            var when = load.Kind == EarlyReleaseKind.BeforeBiologicalIndicator ? "before its BI result" : "with the sterilizer's BI test overdue";
            body.Add(load.Patients.Count == 0
                ? $"Load {load.CycleNumber} was released early ({when}); none of its packs is recorded as used on a patient yet."
                : $"Load {load.CycleNumber} was released early ({when}): its packs were used on {string.Join(", ", load.Patients.Take(Listed))}"
                  + (load.Patients.Count > Listed ? $" and {load.Patients.Count - Listed} more." : "."));
        }

        if (facts.OutOfUse)
        {
            body.Add($"{facts.SterilizerName} is out of use until "
                     + (facts.PassesNeeded == 1 ? "an empty BI test cycle run from now passes." : $"{facts.PassesNeeded} empty BI test cycles run from now pass in a row."));
        }

        body.Add("Acknowledge each pack in CSSD recalls.");
        return (title, Fit(string.Join(' ', body)));
    }

    /// <summary>
    /// The critical alert of the recall of one released load's own packs (<see cref="Plan"/>), when its failed BI does not test
    /// the sterilizer because the load's cycle record does not show a valid cycle: no other load is recalled with it.
    /// </summary>
    public static (string Title, string Body) OwnRecallAlert(string cycleNumber, string sterilizerName, RecallPlan plan) =>
        ($"CSSD recall: load {cycleNumber}",
            Fit($"Biological indicator of load {cycleNumber} on {sterilizerName} failed. {Count(plan.IssuesToFlag.Count, "issued pack")} flagged, "
                + $"{Count(plan.PacksToRecall.Count, "pack")} pulled back; {Count(plan.PatientsExposed.Count, "patient")} may be affected. Its cycle record "
                + "does not show a valid cycle, so no other load of the sterilizer is recalled with it. Acknowledge each pack in CSSD recalls."));

    private static string Fit(string text) => text.Length <= MaxAlertBody ? text : text[..(MaxAlertBody - 1)] + "…";

    private static string List(IReadOnlyList<string> cycles) =>
        cycles.Count == 0 ? string.Empty : $" ({string.Join(", ", cycles.Take(Listed))}{(cycles.Count > Listed ? $" and {cycles.Count - Listed} more" : string.Empty)})";

    private static string Count(int count, string what) => $"{count} {what}{(count == 1 ? string.Empty : "s")}";
}
