using System.Text.RegularExpressions;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;

/// <summary>
/// A dialysis patient's infection status (HBV, HCV, HIV) decides the machine and the isolation they get, so it changes only
/// with a verified lab result that supports it, and taking a patient off a positive status waits for a second person
/// (maker-checker, slice 15). Putting a sero-negative patient on a positive status isolates them, the stricter direction,
/// and is made at once: an infected patient never waits on a shared machine for an approval. A patient awaiting serology (no
/// status on record yet) is isolated at once on a reactive result, but is put on sero-negative only on verified, non-reactive
/// results of all three screens and a second person's approval: it moves them off a dedicated machine into the shared pool.
/// </summary>
public static class InfectionStatusChange
{
    /// <summary>How old the supporting result may be: the re-screening interval.</summary>
    public const int MaxResultAgeDays = SeroSegregation.RescreeningIntervalDays;

    /// <summary>
    /// Whether going from <paramref name="current"/> to <paramref name="asked"/> waits for a second person: every move to
    /// sero-negative (including a first status for a patient awaiting serology) and every move between positive statuses; only
    /// a move onto a positive status from sero-negative or awaiting serology (isolating the patient) is made at once.
    /// </summary>
    public static bool Waits(SeroStatus current, SeroStatus asked) =>
        current != asked && (asked == SeroStatus.Negative || current is not (SeroStatus.Negative or SeroStatus.AwaitingSerology));

    /// <summary>
    /// Whether a status may be put on record: any but "awaiting serology", which a patient only starts in (a status is never
    /// taken back to "unknown").
    /// </summary>
    public static bool CanBeAsked(SeroStatus asked) => asked != SeroStatus.AwaitingSerology;

    /// <summary>
    /// A sero-negative patient's routine re-screening: sero-negative again on the latest verified results of all three
    /// screens, non-reactive. The status does not change and no second person is needed; the test date moves on, so the
    /// patient is no longer overdue (<see cref="SeroSegregation.CheckRescreening"/>).
    /// </summary>
    public static bool IsRescreening(SeroStatus current, SeroStatus asked) => current == SeroStatus.Negative && asked == SeroStatus.Negative;

    /// <summary>
    /// Whether the change rests on the latest verified result of each of the three screens, all non-reactive: a patient
    /// awaiting serology put on sero-negative, and a sero-negative patient re-screened.
    /// </summary>
    public static bool RestsOnAllScreens(SeroStatus current, SeroStatus asked) =>
        asked == SeroStatus.Negative && current is SeroStatus.AwaitingSerology or SeroStatus.Negative;

    /// <summary>The three screens a patient awaiting serology needs, each non-reactive, to be put on sero-negative.</summary>
    public static readonly IReadOnlyList<SeroStatus> Screens = [SeroStatus.HBsAg, SeroStatus.HCV, SeroStatus.HIV];

    /// <summary>Whether a lab test is one of the infection screens (HBsAg, anti-HCV or HIV).</summary>
    public static bool TestsForAny(string testCode, string testName) =>
        TestsFor(SeroStatus.HBsAg, testCode, testName) || TestsFor(SeroStatus.HCV, testCode, testName) || TestsFor(SeroStatus.HIV, testCode, testName);

    /// <summary>
    /// The infection a supporting result must test for: the one asked for, or, to go back to sero-negative, the one the
    /// patient is positive for now.
    /// </summary>
    public static SeroStatus Tested(SeroStatus current, SeroStatus asked) => asked == SeroStatus.Negative ? current : asked;

    /// <summary>
    /// Whether a lab test (its code and name, as the laboratory's catalogue has them) tests for <paramref name="infection"/>:
    /// HBsAg for hepatitis B, anti-HCV or HCV RNA for hepatitis C, HIV 1/2 for HIV. For hepatitis B only the surface antigen
    /// counts: the surface antibody (anti-HBs, immunity), the core antibody and the e antigen are other tests, and a reactive
    /// immunity result must never isolate a patient as infected. For HIV only the antigen/antibody screen (and its
    /// confirmatory test) counts: an HIV RNA viral load, a PCR or a CD4 count monitors a known infection, and an
    /// undetectable viral load in a treated HIV-positive patient is not an HIV-negative screen.
    /// </summary>
    public static bool TestsFor(SeroStatus infection, string testCode, string testName)
    {
        var text = $"{testCode} {testName}".ToUpperInvariant();
        return infection switch
        {
            SeroStatus.HBsAg => IsSurfaceAntigen(text),
            SeroStatus.HCV => text.Contains("HCV", StringComparison.Ordinal) || text.Contains("HEPATITIS C", StringComparison.Ordinal),
            SeroStatus.HIV => text.Contains("HIV", StringComparison.Ordinal) && !HivMonitoring.IsMatch(text),
            _ => false,
        };
    }

    private static readonly Regex NotSurfaceAntigen = new(
        @"ANTI[\s-]*HBS|HBS[\s-]*AB\b|SURFACE[\s-]+AB\b|ANTIBOD|\bHBC|\bCORE\b|\bHBE|\bE[\s-]+ANTIGEN", RegexOptions.CultureInvariant);

    // HBsAg however the catalogue writes it: "HBsAg", "HBs Ag", "Hepatitis B surface antigen", "surface Ag", "HEPB-SAG".
    private static readonly Regex SurfaceAntigen = new(
        @"HBS[\s-]*AG\b|SURFACE[\s-]+(ANTIGEN|AG)\b|HEP(ATITIS)?[\s-]*B[\s-]*S[\s-]*AG\b", RegexOptions.CultureInvariant);

    private static readonly Regex HivMonitoring = new(
        @"\bRNA\b|VIRAL[\s-]*LOAD|\bVL\b|\bPCR\b|\bNAT\b|\bDNA\b|QUANTITATIVE|\bCOPIES\b|GENOTYP|RESISTANCE|\bCD4\b",
        RegexOptions.CultureInvariant);

    private static bool IsSurfaceAntigen(string text) => !NotSurfaceAntigen.IsMatch(text) && SurfaceAntigen.IsMatch(text);

    /// <summary>Whether the result, verified on <paramref name="verifiedOn"/>, is recent enough to decide the status today.</summary>
    public static bool Recent(DateOnly verifiedOn, DateOnly today) => verifiedOn <= today && today.DayNumber - verifiedOn.DayNumber <= MaxResultAgeDays;

    /// <summary>
    /// What a verified result's value or flag says: reactive (positive, detected), non-reactive (negative, not detected), or
    /// unclear (indeterminate, equivocal, no value). The text is read first; the flag when there is no text, or when the
    /// text has no word that reads either way (a number such as an S/CO ratio).
    /// </summary>
    public static ScreenReading Read(string? valueText, ResultFlagKind? flag)
    {
        var text = valueText?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(text))
        {
            if (text.Contains("INDETERMINATE", StringComparison.Ordinal) || text.Contains("EQUIVOCAL", StringComparison.Ordinal)
                || text.Contains("BORDERLINE", StringComparison.Ordinal))
            {
                return ScreenReading.Unclear;
            }

            // Negated forms first ("not reactive", "undetected"): they contain the positive words.
            if (text.Contains("NON-REACTIVE", StringComparison.Ordinal) || text.Contains("NON REACTIVE", StringComparison.Ordinal)
                || text.Contains("NONREACTIVE", StringComparison.Ordinal) || text.Contains("NOT REACTIVE", StringComparison.Ordinal)
                || text.Contains("UNREACTIVE", StringComparison.Ordinal) || text.Contains("UNDETECT", StringComparison.Ordinal)
                || text.Contains("ABSENT", StringComparison.Ordinal) || text.Contains("NEGATIVE", StringComparison.Ordinal)
                || text.Contains("NOT DETECTED", StringComparison.Ordinal) || text.Contains("NIL", StringComparison.Ordinal))
            {
                return ScreenReading.NonReactive;
            }

            if (text.Contains("REACTIVE", StringComparison.Ordinal) || text.Contains("POSITIVE", StringComparison.Ordinal)
                || text.Contains("DETECTED", StringComparison.Ordinal))
            {
                return ScreenReading.Reactive;
            }

            // Text with no word that reads either way (an S/CO ratio, "see note"): the analyser's flag decides.
        }

        return flag switch
        {
            ResultFlagKind.Normal => ScreenReading.NonReactive,
            ResultFlagKind.Abnormal or ResultFlagKind.High or ResultFlagKind.Critical => ScreenReading.Reactive,
            _ => ScreenReading.Unclear,
        };
    }
}

/// <summary>How an infection screen reads.</summary>
public enum ScreenReading
{
    Unclear = 0,
    NonReactive,
    Reactive,
}

/// <summary>The part of a lab result's flag a screen is read by (the module does not depend on the laboratory's enum here).</summary>
public enum ResultFlagKind
{
    Normal = 0,
    Abnormal,
    High,
    Critical,
    Other,
}
