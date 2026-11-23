namespace HyFib.HealthCare360.Modules.Clinical.Domain;

/// <summary>The four age charts of the national paediatric early warning system.</summary>
public enum PewsAgeGroup
{
    /// <summary>0 to 11 months.</summary>
    UnderOneYear = 0,

    /// <summary>1 to 4 years.</summary>
    OneToFourYears,

    /// <summary>5 to 12 years.</summary>
    FiveToTwelveYears,

    /// <summary>13 years and over (to the 16th birthday, when NEWS2 takes over).</summary>
    ThirteenAndOver,
}

/// <summary>The escalation levels of the national PEWS chart, by the total score.</summary>
public enum PewsLevel
{
    /// <summary>Total 0: no escalation.</summary>
    None = 0,

    /// <summary>Total 1–4.</summary>
    Low,

    /// <summary>Total 5–8.</summary>
    Medium,

    /// <summary>Total 9–12, or any single parameter scoring 4.</summary>
    High,

    /// <summary>Total 13 or more.</summary>
    Emergency,
}

/// <summary>
/// One age chart: its respiration and heart rate rows (the parameters whose normal range changes with age). Their values
/// are provisional placeholders, not the published chart's (<see cref="Pews"/>).
/// </summary>
public sealed record PewsAgeChart(PewsAgeGroup Group, string Label, IReadOnlyList<ChartBand> RespiratoryRate, IReadOnlyList<ChartBand> HeartRate);

/// <summary>
/// A paediatric early warning score (PEWS) for a child under 16, from one set of observations, on the model of NHS England's
/// national PEWS: four age charts (0–11 months, 1–4 years, 5–12 years, 13 years and over); each parameter scores 0 (white),
/// 1 (yellow), 2 (orange) or 4 (pink); the total gives the escalation level (0 none, 1–4 low, 5–8 medium, 9–12 high, 13 or
/// more emergency), and a single parameter scoring 4 calls for an urgent medical review whatever the total (high).
/// <para>
/// What comes from the national charts (NHS England, System-wide Paediatric Observations Tracking with the RCPCH and the
/// RCN, "National PEWS observation and escalation charts", November 2023): the four age bands, the weights (0, 1, 2, 4),
/// the escalation levels and the SpO₂ rows (<see cref="OxygenSaturation"/>).
/// </para>
/// <para>
/// What does NOT come from them: the respiration and heart-rate rows of every age band (<see cref="Charts"/>) are
/// provisional placeholders, set from paediatric normal ranges and checked against no published chart. They must be
/// replaced by a transcription of the four NHS England 2023 inpatient charts, signed off by the hospital's paediatricians,
/// before PEWS is used. Until then the hospital keeps PEWS switched off (the setting <c>clinical.pews.enabled</c>, off by
/// default): a child's vital signs then get no score and raise no escalation, and the screens say why
/// (<see cref="EarlyWarning.PewsNotSwitchedOn"/>). Every band is kept in this one class, as data, so the transcription is
/// a change to this file alone, with <c>PewsTests</c> (which lists every boundary) changed alongside.
/// </para>
/// <para>
/// Scored here: respiration rate, respiratory distress, SpO₂, oxygen, heart rate and consciousness (AVPU). Left for the
/// transcription: blood pressure and capillary refill time, which add nothing to the score here (blood pressure is flagged
/// for age, <see cref="VitalSignsAssessor"/>; capillary refill time is not recorded), and the chart's high-flow and CPAP
/// oxygen row (any supplemental oxygen scores 2 here). Not modelled: the carer's or nurse's concern, which escalates by
/// itself on the chart (the nurse escalates by hand).
/// </para>
/// </summary>
public static class Pews
{
    /// <summary>
    /// The four age charts, youngest first. The age bands are the national charts'; the respiration and heart-rate rows are
    /// PROVISIONAL PLACEHOLDERS, not taken from the published charts (see <see cref="Pews"/>).
    /// </summary>
    public static readonly IReadOnlyList<PewsAgeChart> Charts =
    [
        new(PewsAgeGroup.UnderOneYear, "0–11 months",
            // PLACEHOLDER, not from the chart. Respiration /min: ≤19 → 4 | 20–24 → 2 | 25–29 → 1 | 30–49 → 0 | 50–59 → 1 | 60–69 → 2 | ≥70 → 4
            RespiratoryRate: [new(19, 4), new(24, 2), new(29, 1), new(49, 0), new(59, 1), new(69, 2), new(null, 4)],
            // PLACEHOLDER, not from the chart. Heart rate /min: ≤79 → 4 | 80–89 → 2 | 90–109 → 1 | 110–159 → 0 | 160–169 → 1 | 170–179 → 2 | ≥180 → 4
            HeartRate: [new(79, 4), new(89, 2), new(109, 1), new(159, 0), new(169, 1), new(179, 2), new(null, 4)]),
        new(PewsAgeGroup.OneToFourYears, "1–4 years",
            // PLACEHOLDER, not from the chart. Respiration /min: ≤14 → 4 | 15–17 → 2 | 18–19 → 1 | 20–34 → 0 | 35–39 → 1 | 40–49 → 2 | ≥50 → 4
            RespiratoryRate: [new(14, 4), new(17, 2), new(19, 1), new(34, 0), new(39, 1), new(49, 2), new(null, 4)],
            // PLACEHOLDER, not from the chart. Heart rate /min: ≤69 → 4 | 70–79 → 2 | 80–89 → 1 | 90–139 → 0 | 140–149 → 1 | 150–169 → 2 | ≥170 → 4
            HeartRate: [new(69, 4), new(79, 2), new(89, 1), new(139, 0), new(149, 1), new(169, 2), new(null, 4)]),
        new(PewsAgeGroup.FiveToTwelveYears, "5–12 years",
            // PLACEHOLDER, not from the chart. Respiration /min: ≤9 → 4 | 10–11 → 2 | 12–14 → 1 | 15–24 → 0 | 25–29 → 1 | 30–34 → 2 | ≥35 → 4
            RespiratoryRate: [new(9, 4), new(11, 2), new(14, 1), new(24, 0), new(29, 1), new(34, 2), new(null, 4)],
            // PLACEHOLDER, not from the chart. Heart rate /min: ≤49 → 4 | 50–59 → 2 | 60–69 → 1 | 70–119 → 0 | 120–129 → 1 | 130–139 → 2 | ≥140 → 4
            HeartRate: [new(49, 4), new(59, 2), new(69, 1), new(119, 0), new(129, 1), new(139, 2), new(null, 4)]),
        new(PewsAgeGroup.ThirteenAndOver, "13 years and over",
            // PLACEHOLDER, not from the chart. Respiration /min: ≤7 → 4 | 8–9 → 2 | 10–11 → 1 | 12–20 → 0 | 21–24 → 1 | 25–29 → 2 | ≥30 → 4
            RespiratoryRate: [new(7, 4), new(9, 2), new(11, 1), new(20, 0), new(24, 1), new(29, 2), new(null, 4)],
            // PLACEHOLDER, not from the chart. Heart rate /min: ≤39 → 4 | 40–49 → 2 | 50–59 → 1 | 60–99 → 0 | 100–109 → 1 | 110–129 → 2 | ≥130 → 4
            HeartRate: [new(39, 4), new(49, 2), new(59, 1), new(99, 0), new(109, 1), new(129, 2), new(null, 4)]),
    ];

    /// <summary>SpO₂, every age (from the national charts): ≤91 % scores 4, 92–94 % scores 1, 95 % and over 0.</summary>
    public static readonly IReadOnlyList<ChartBand> OxygenSaturation = [new(91, 4), new(94, 1), new(null, 0)];

    /// <summary>Any supplemental oxygen (the form records it as a tick).</summary>
    public const int SupplementalOxygenPoints = 2;

    /// <summary>The points a single parameter scores to call for an urgent medical review on its own.</summary>
    public const int RedPoints = 4;

    /// <summary>Respiratory distress: none 0, mild 1, moderate 2, severe 4.</summary>
    public static int RespiratoryDistressPoints(RespiratoryDistress distress) => distress switch
    {
        RespiratoryDistress.Mild => 1,
        RespiratoryDistress.Moderate => 2,
        RespiratoryDistress.Severe => 4,
        _ => 0,
    };

    /// <summary>AVPU: alert 0; new confusion or responding to voice 2; to pain, or unresponsive, 4.</summary>
    public static int ConsciousnessPoints(Consciousness level) => level switch
    {
        Consciousness.Alert => 0,
        Consciousness.NewConfusion or Consciousness.Voice => 2,
        _ => 4,
    };

    /// <summary>The age chart for a child born on <paramref name="dateOfBirth"/>, on <paramref name="on"/>.</summary>
    public static PewsAgeChart ChartFor(DateOnly dateOfBirth, DateOnly on)
    {
        var years = Age.InYears(dateOfBirth, on);
        var group = years switch
        {
            < 1 => PewsAgeGroup.UnderOneYear,
            <= 4 => PewsAgeGroup.OneToFourYears,
            <= 12 => PewsAgeGroup.FiveToTwelveYears,
            _ => PewsAgeGroup.ThirteenAndOver,
        };
        return Charts.Single(c => c.Group == group);
    }

    /// <summary>The escalation level of a total, raised to high when a single parameter scored 4.</summary>
    public static PewsLevel LevelFor(int total, bool anySingleParameterFour)
    {
        var level = total switch
        {
            0 => PewsLevel.None,
            <= 4 => PewsLevel.Low,
            <= 8 => PewsLevel.Medium,
            <= 12 => PewsLevel.High,
            _ => PewsLevel.Emergency,
        };
        return anySingleParameterFour && level < PewsLevel.High ? PewsLevel.High : level;
    }

    /// <summary>Low and none ask nothing more than the chart's observations; medium and high an urgent review; emergency the emergency response.</summary>
    public static EarlyWarningCall CallFor(PewsLevel level) => level switch
    {
        PewsLevel.Emergency => EarlyWarningCall.Emergency,
        PewsLevel.Medium or PewsLevel.High => EarlyWarningCall.Urgent,
        _ => EarlyWarningCall.None,
    };

    /// <summary>The level in the chart's words, as the summary and the lists show it.</summary>
    public static string Describe(PewsLevel level) => level.ToString().ToLowerInvariant();

    /// <summary>What a level asks of the ward, in words.</summary>
    public static string AdviceFor(PewsLevel level) => level switch
    {
        PewsLevel.Emergency => "Emergency: put out the emergency call and review the child at once.",
        PewsLevel.High => "High: the nurse in charge reviews at once and the ward doctor reviews urgently.",
        PewsLevel.Medium => "Medium: tell the nurse in charge, who reviews the child and decides on a medical review.",
        PewsLevel.Low => "Low: continue observations and tell the nurse in charge of any concern.",
        _ => "No escalation: observations as the care plan sets.",
    };

    /// <summary>The score of <paramref name="reading"/> for a child born on <paramref name="dateOfBirth"/>, or null when nothing PEWS scores was taken.</summary>
    public static EarlyWarningScore? Score(EarlyWarningReading reading, DateOnly dateOfBirth, DateOnly on)
    {
        var chart = ChartFor(dateOfBirth, on);
        var parts = new List<EarlyWarningPart>();
        var missing = new List<string>();

        if (reading.RespiratoryRate is { } rr)
        {
            parts.Add(new EarlyWarningPart("Respiration", $"{rr}/min", ChartBand.PointsFor(chart.RespiratoryRate, rr)));
        }
        else
        {
            missing.Add("respiration rate");
        }

        if (reading.RespiratoryDistress is { } distress)
        {
            parts.Add(new EarlyWarningPart("Respiratory distress", distress.ToString(), RespiratoryDistressPoints(distress)));
        }
        else
        {
            missing.Add("respiratory distress");
        }

        if (reading.SpO2 is { } spo2)
        {
            parts.Add(new EarlyWarningPart("SpO₂", $"{spo2}%", ChartBand.PointsFor(OxygenSaturation, spo2)));
        }
        else
        {
            missing.Add("oxygen saturation");
        }

        // Air or oxygen is always known: the form records oxygen as a tick, air when it is not ticked.
        parts.Add(new EarlyWarningPart("Oxygen", reading.OnSupplementalOxygen ? "Supplemental oxygen" : "Air",
            reading.OnSupplementalOxygen ? SupplementalOxygenPoints : 0));

        if (reading.Pulse is { } heartRate)
        {
            parts.Add(new EarlyWarningPart("Heart rate", $"{heartRate}/min", ChartBand.PointsFor(chart.HeartRate, heartRate)));
        }
        else
        {
            missing.Add("heart rate");
        }

        if (reading.Consciousness is { } level)
        {
            parts.Add(new EarlyWarningPart("Consciousness", News2.Describe(level), ConsciousnessPoints(level)));
        }
        else
        {
            missing.Add("consciousness (AVPU)");
        }

        // Nothing measured and the child on air: there is no score. Supplemental oxygen scores on its own (2), as it is a
        // concern on MEWS, so a child given oxygen keeps a score, incomplete, when nothing else PEWS reads was taken.
        if (missing.Count == 5 && !reading.OnSupplementalOxygen)
        {
            return null;
        }

        var total = parts.Sum(p => p.Points);
        var reds = parts.Where(p => p.Points == RedPoints).Select(p => InSentence(p.Parameter)).ToList();
        var byTotal = LevelFor(total, false);
        var pewsLevel = LevelFor(total, reds.Count > 0);
        var summary = pewsLevel == PewsLevel.None ? $"PEWS {total}"
            : pewsLevel > byTotal ? $"PEWS {total} ({Describe(pewsLevel)}: {string.Join(", ", reds)} scored {RedPoints})"
            : $"PEWS {total} ({Describe(pewsLevel)})";
        return new EarlyWarningScore(EarlyWarningChart.Pews, chart.Label, total, Describe(pewsLevel), CallFor(pewsLevel), missing.Count == 0, parts, missing, [],
            EarlyWarning.Incomplete(summary, missing.Count == 0), AdviceFor(pewsLevel));
    }

    /// <summary>
    /// A parameter's name inside the summary's sentence: an abbreviation ("SpO₂", a capital after its first letter) as
    /// written, any other name starting in lower case ("heart rate").
    /// </summary>
    private static string InSentence(string parameter) =>
        parameter.Skip(1).Any(char.IsUpper) ? parameter : char.ToLowerInvariant(parameter[0]) + parameter[1..];
}
