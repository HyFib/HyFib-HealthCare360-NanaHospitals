using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;

/// <summary>
/// A test of a stay that was drawn and has no released result: its name, its accession, and the tube or container it was
/// drawn in with when (none for a test drawn without a tube of its own on record).
/// </summary>
public sealed record PendingTest(string TestName, string AccessionNumber, string? Barcode, ContainerType? Container, DateTimeOffset? DrawnAt);

/// <summary>
/// Tests drawn during a stay whose results are not released hold its planned discharge (home, or referred to another
/// hospital): a patient awaiting a result is not sent home with nobody to act on it. A test is drawn once its sample is
/// collected (<see cref="DrawnAwaitingResult"/>: collected, in the lab, its result entered or verified) and stops holding
/// once released or cancelled; a test not drawn holds nothing, since the discharge withdraws it. A doctor may discharge
/// anyway, saying how the pending results will be followed up and by whom (<see cref="DischargeHold.Overridable"/>); a
/// death, a patient who left against advice or absconded is not held (<see cref="DischargeHold.PlannedDischargeOnly"/>).
/// </summary>
public static class PendingResults
{
    public const string Code = "discharge.results_pending";

    /// <summary>The statuses of a test drawn and not yet released.</summary>
    public static readonly LabOrderItemStatus[] DrawnAwaitingResult =
        [LabOrderItemStatus.Collected, LabOrderItemStatus.InLab, LabOrderItemStatus.ResultsEntered, LabOrderItemStatus.Verified];

    /// <summary>Whether a test in <paramref name="status"/> was drawn and has no released result.</summary>
    public static bool IsDrawnAwaitingResult(LabOrderItemStatus status) => DrawnAwaitingResult.Contains(status);

    /// <summary>
    /// The hold the stay's pending tests put on its planned discharge, naming each tube's tests (drawn first, named first)
    /// with the tube and when it was drawn, and a test with no tube on record by its accession; none when nothing drawn
    /// waits for a result.
    /// </summary>
    public static IReadOnlyList<DischargeHold> DischargeHolds(IReadOnlyList<PendingTest> tests)
    {
        if (tests.Count == 0)
        {
            return [];
        }

        var pending = tests
            .GroupBy(t => (t.Barcode, t.Container, t.DrawnAt, Accession: t.Barcode is null ? t.AccessionNumber : null))
            .OrderBy(g => g.Key.DrawnAt ?? DateTimeOffset.MaxValue)
            .ThenBy(g => g.Key.Barcode ?? g.Key.Accession, StringComparer.Ordinal)
            .Select(g => $"{string.Join(", ", g.Select(t => t.TestName).Distinct())} ({Tube(g.Key.Barcode, g.Key.Container, g.Key.DrawnAt, g.First().AccessionNumber)})");
        return
        [
            new DischargeHold(Code,
                $"Tests drawn with no result released: {string.Join("; ", pending)}. Wait for the results, or a doctor discharges the patient anyway, "
                + "saying how the pending results will be followed up and by whom.")
            {
                PlannedDischargeOnly = true,
                Overridable = true,
                Occurrence = DischargeHold.OccurrenceOf(Code, tests.Select(t => $"{t.AccessionNumber}|{t.TestName}|{t.Barcode}")),
            },
        ];
    }

    /// <summary>"plain tube 260000123, drawn 22 Nov 2026, 10:42 am"; "accession NHLB2600000126" for a test with no tube on record.</summary>
    private static string Tube(string? barcode, ContainerType? container, DateTimeOffset? drawnAt, string accession) =>
        barcode is null
            ? $"accession {accession}"
            : $"{ContainerWords(container)} {barcode}{(drawnAt is { } at ? $", drawn {DocumentFormat.DateTime(at)}" : string.Empty)}";

    private static string ContainerWords(ContainerType? container) => container switch
    {
        ContainerType.Edta => "EDTA tube",
        ContainerType.Plain => "plain tube",
        ContainerType.Fluoride => "fluoride tube",
        ContainerType.Citrate => "citrate tube",
        ContainerType.Heparin => "heparin tube",
        ContainerType.UrineContainer => "urine container",
        ContainerType.Swab => "swab",
        ContainerType.StoolContainer => "stool container",
        ContainerType.SterileContainer => "sterile container",
        _ => "tube",
    };
}
