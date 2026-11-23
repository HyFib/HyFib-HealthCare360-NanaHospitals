namespace HyFib.HealthCare360.Modules.Clinical.Domain;

/// <summary>The escalation levels of the national maternity early warning score, by the total score.</summary>
public enum MewsLevel
{
    /// <summary>Total 0–1.</summary>
    Low = 0,

    /// <summary>Total 2–4: the first that asks for a doctor.</summary>
    LowMedium,

    /// <summary>Total 5–7.</summary>
    Medium,

    /// <summary>Total 8 or more.</summary>
    High,
}

/// <summary>
/// The national maternity early warning score (MEWS) for England, from one set of vital signs of a woman who is pregnant,
/// or within six weeks after a delivery. Source: "Development of a national maternity early warning score: centile based
/// score development and Delphi informed escalation pathways", BMJ Medicine 2024;3:e000748 (doi:10.1136/bmjmed-2023-000748),
/// table 2 (the bands) and table 3 (the postnatal pulse bands), the score NHS England adopted as the national MEWS. Six
/// vital signs each score 0, 1 or 2, by centiles of healthy pregnancy (respiration, SpO₂, temperature, pulse, systolic and
/// diastolic pressure), so the normal changes of pregnancy do not score; the total (0–12) gives the chart's escalation level:
/// 0–1 low, 2–4 low-medium, 5–7 medium, 8 or more high. An additional concern raises the level by one (to low-medium at
/// least): reduced consciousness or new confusion (ACVPU other than alert), and supplemental oxygen, which the six vital
/// signs do not score.
/// <para>
/// DEVIATION FROM THE PAPER, FOR THE OBSTETRICIANS TO SIGN OFF. The paper's Delphi pathway sends a score of 0 with an
/// additional concern to the midwife, with hourly observations, and calls a doctor only from a total of 2 (low-medium); its
/// additional concern is the staff's or the woman's own concern. HC360 deliberately goes further: it takes reduced
/// consciousness and supplemental oxygen as additional concerns (the staff's or the woman's concern is escalated by hand)
/// and raises the level one step for them, to low-medium at least (<see cref="LevelFor"/>), so a woman scoring 0 who is
/// not alert or needs oxygen raises an Urgent escalation to the consultant and the nurses in charge. This more cautious
/// escalation stays until the hospital's obstetricians decide (docs/modules/clinical.md, *Early warning scores*).
/// </para>
/// <para>
/// Clinical sign-off: the hospital's obstetricians also confirm the escalation levels' actions against the national chart
/// in use. The bands are kept here, as data, so that check and any correction happen in one place.
/// </para>
/// </summary>
public static class Mews
{
    /// <summary>Respiration /min: ≤6 → 2 | 7–8 → 1 | 9–21 → 0 | 22–24 → 1 | ≥25 → 2.</summary>
    public static readonly IReadOnlyList<ChartBand> RespiratoryRate = [new(6, 2), new(8, 1), new(21, 0), new(24, 1), new(null, 2)];

    /// <summary>SpO₂ %: ≤92 → 2 | 93–94 → 1 | ≥95 → 0 (only low values score).</summary>
    public static readonly IReadOnlyList<ChartBand> OxygenSaturation = [new(92, 2), new(94, 1), new(null, 0)];

    /// <summary>Temperature °C: ≤34.8 → 2 | 34.9–35.5 → 1 | 35.6–37.2 → 0 | 37.3–37.5 → 1 | ≥37.6 → 2.</summary>
    public static readonly IReadOnlyList<ChartBand> Temperature = [new(34.8m, 2), new(35.5m, 1), new(37.2m, 0), new(37.5m, 1), new(null, 2)];

    /// <summary>Pulse /min in pregnancy: ≤62 → 2 | 63–70 → 1 | 71–112 → 0 | 113–121 → 1 | ≥122 → 2.</summary>
    public static readonly IReadOnlyList<ChartBand> PulsePregnant = [new(62, 2), new(70, 1), new(112, 0), new(121, 1), new(null, 2)];

    /// <summary>Pulse /min after a delivery (table 3): ≤50 → 2 | 51–57 → 1 | 58–98 → 0 | 99–107 → 1 | ≥108 → 2.</summary>
    public static readonly IReadOnlyList<ChartBand> PulsePostnatal = [new(50, 2), new(57, 1), new(98, 0), new(107, 1), new(null, 2)];

    /// <summary>Systolic pressure mmHg: ≤93 → 2 | 94–100 → 1 | 101–135 → 0 | 136–144 → 1 | ≥145 → 2.</summary>
    public static readonly IReadOnlyList<ChartBand> SystolicBp = [new(93, 2), new(100, 1), new(135, 0), new(144, 1), new(null, 2)];

    /// <summary>Diastolic pressure mmHg: ≤56 → 2 | 57–61 → 1 | 62–88 → 0 | 89–96 → 1 | ≥97 → 2.</summary>
    public static readonly IReadOnlyList<ChartBand> DiastolicBp = [new(56, 2), new(61, 1), new(88, 0), new(96, 1), new(null, 2)];

    /// <summary>
    /// The escalation level of a total, one higher (low-medium at least) with an additional concern: more cautious than the
    /// paper's pathway at a total of 0 or 1, which calls no doctor for a concern (see <see cref="Mews"/>; for sign-off).
    /// </summary>
    public static MewsLevel LevelFor(int total, bool anyAdditionalConcern)
    {
        var level = total switch
        {
            <= 1 => MewsLevel.Low,
            <= 4 => MewsLevel.LowMedium,
            <= 7 => MewsLevel.Medium,
            _ => MewsLevel.High,
        };
        return anyAdditionalConcern && level < MewsLevel.High ? level + 1 : level;
    }

    /// <summary>Low asks nothing more than the chart's observations; low-medium and medium a doctor's urgent review; high the emergency response.</summary>
    public static EarlyWarningCall CallFor(MewsLevel level) => level switch
    {
        MewsLevel.High => EarlyWarningCall.Emergency,
        MewsLevel.LowMedium or MewsLevel.Medium => EarlyWarningCall.Urgent,
        _ => EarlyWarningCall.None,
    };

    /// <summary>The level in the chart's words: low, low-medium, medium, high.</summary>
    public static string Describe(MewsLevel level) => level == MewsLevel.LowMedium ? "low-medium" : level.ToString().ToLowerInvariant();

    /// <summary>What a level asks of the ward, in words.</summary>
    public static string AdviceFor(MewsLevel level) => level switch
    {
        MewsLevel.High => "High: obstetric emergency; the consultant obstetrician and the anaesthetist review at once, continuous monitoring.",
        MewsLevel.Medium => "Medium: a senior obstetric doctor reviews urgently; observations every 15 minutes.",
        MewsLevel.LowMedium => "Low-medium: the midwife or nurse in charge and the obstetric doctor review; repeat the observations within 30 minutes.",
        _ => "Low: the midwife or nurse caring for her decides; at a score of 1, repeat the observations within 30 minutes.",
    };

    /// <summary>The score of <paramref name="reading"/>, on the postnatal pulse bands after a delivery, or null when nothing MEWS reads was taken.</summary>
    public static EarlyWarningScore? Score(EarlyWarningReading reading, bool postnatal)
    {
        var parts = new List<EarlyWarningPart>();
        var missing = new List<string>();

        void Read(decimal? value, string parameter, string format, IReadOnlyList<ChartBand> bands, string missingName)
        {
            if (value is { } measured)
            {
                parts.Add(new EarlyWarningPart(parameter, string.Format(System.Globalization.CultureInfo.InvariantCulture, format, measured),
                    ChartBand.PointsFor(bands, measured)));
            }
            else
            {
                missing.Add(missingName);
            }
        }

        Read(reading.RespiratoryRate, "Respiration", "{0}/min", RespiratoryRate, "respiration rate");
        Read(reading.SpO2, "SpO₂", "{0}%", OxygenSaturation, "oxygen saturation");
        Read(reading.TemperatureCelsius, "Temperature", "{0:0.0} °C", Temperature, "temperature");
        Read(reading.Pulse, "Pulse", "{0}/min", postnatal ? PulsePostnatal : PulsePregnant, "pulse");
        Read(reading.SystolicBp, "Systolic BP", "{0} mmHg", SystolicBp, "systolic blood pressure");
        Read(reading.DiastolicBp, "Diastolic BP", "{0} mmHg", DiastolicBp, "diastolic blood pressure");

        // What the six vital signs do not score, but the chart escalates on.
        var concerns = new List<string>();
        var notAlert = reading.Consciousness is { } level && level != Consciousness.Alert;
        if (notAlert)
        {
            concerns.Add(News2.Describe(reading.Consciousness!.Value).ToLowerInvariant());
        }

        if (reading.OnSupplementalOxygen)
        {
            concerns.Add("on supplemental oxygen");
        }

        // Nothing measured is no score, unless there is a concern the chart escalates on (not alert, or on supplemental
        // oxygen): either alone asks for a review.
        if (parts.Count == 0 && concerns.Count == 0)
        {
            return null;
        }

        var total = parts.Sum(p => p.Points);
        var mewsLevel = LevelFor(total, concerns.Count > 0);
        var summary = concerns.Count > 0
            ? $"MEWS {total} ({Describe(mewsLevel)}: {string.Join(", ", concerns)})"
            : $"MEWS {total} ({Describe(mewsLevel)})";
        return new EarlyWarningScore(EarlyWarningChart.Mews, postnatal ? "postnatal" : "pregnant", total, Describe(mewsLevel), CallFor(mewsLevel),
            missing.Count == 0, parts, missing, concerns, EarlyWarning.Incomplete(summary, missing.Count == 0), AdviceFor(mewsLevel));
    }
}
