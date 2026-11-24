namespace HyFib.HealthCare360.Modules.Clinical.Domain;

/// <summary>
/// How hard a child is working to breathe, for the paediatric early warning score (<see cref="Pews"/>; the national charts
/// have a respiratory distress row). Recorded on the ward's observation form; scored for children under 16 only, where the
/// hospital has switched PEWS on. The descriptors of each grade are HC360's wording, to be confirmed with the paediatricians'
/// transcription of the charts.
/// </summary>
public enum RespiratoryDistress
{
    None = 0,

    /// <summary>Mild: a little more work than normal, mild recession.</summary>
    Mild,

    /// <summary>Moderate: moderate recession, nasal flaring, tracheal tug or head bobbing.</summary>
    Moderate,

    /// <summary>Severe: tripoding, supraclavicular recession, grunting, exhaustion or impending respiratory arrest.</summary>
    Severe,
}

/// <summary>
/// A woman pregnant, or within six weeks (<see cref="Obstetrics.PostnatalDays"/> days) after a delivery, when a set of vital
/// signs was taken: she is scored on the maternity early warning score (MEWS), with the postnatal pulse bands after a
/// delivery, never on NEWS2.
/// </summary>
public enum ObstetricStage
{
    Pregnant = 0,
    Postnatal,
}

/// <summary>
/// One row of an early warning chart, read as the chart reads: a value up to and including <see cref="UpTo"/>, and above
/// the row before, scores <see cref="Points"/>; the last row has no limit and takes every value above. A chart's rows
/// are listed from the lowest values to the highest, so the hospital's clinicians can check them against the printed chart.
/// </summary>
public sealed record ChartBand(decimal? UpTo, int Points)
{
    /// <summary>The points <paramref name="value"/> scores on <paramref name="bands"/>.</summary>
    public static int PointsFor(IReadOnlyList<ChartBand> bands, decimal value) => bands.First(b => b.UpTo is null || value <= b.UpTo).Points;
}

/// <summary>One parameter's part of an early warning score, for the chart ("Respiration 26/min: 3").</summary>
public sealed record EarlyWarningPart(string Parameter, string Value, int Points);

/// <summary>Every parameter an early warning chart may read, temperature in °C.</summary>
public sealed record EarlyWarningReading(
    int? RespiratoryRate,
    int? SpO2,
    SpO2Scale Scale,
    bool OnSupplementalOxygen,
    int? SystolicBp,
    int? DiastolicBp,
    int? Pulse,
    Consciousness? Consciousness,
    decimal? TemperatureCelsius,
    RespiratoryDistress? RespiratoryDistress = null)
{
    public News2Reading ToNews2Reading() => new(RespiratoryRate, SpO2, Scale, OnSupplementalOxygen, SystolicBp, Pulse, Consciousness, TemperatureCelsius);
}

/// <summary>
/// A set of vital signs scored on the early warning chart the patient is scored on (<see cref="EarlyWarning.ChartFor"/>).
/// </summary>
/// <param name="Band">The part of the chart used: "SpO₂ scale 1" (NEWS2), the age band ("1–4 years", PEWS), "pregnant" or "postnatal" (MEWS).</param>
/// <param name="Level">The chart's own escalation level in words (<see cref="EarlyWarningResult.Level"/>).</param>
/// <param name="Call">What the level asks of the ward: nothing more than the chart's observations, an urgent review, or an emergency response.</param>
/// <param name="IsComplete">Every parameter the chart scores was taken. A score from fewer can only rise, so it is still acted on.</param>
/// <param name="Missing">The parameters the chart scores that were not taken, in words.</param>
/// <param name="Concerns">What raised the level beyond the total (MEWS: reduced consciousness, oxygen); empty otherwise.</param>
/// <param name="Summary">"NEWS2 6", "PEWS 7 (medium)", "MEWS 3 (low-medium)", for notifications, lists and the bed board.</param>
/// <param name="Advice">What the level asks of the ward, in words.</param>
public sealed record EarlyWarningScore(
    EarlyWarningChart Chart,
    string Band,
    int Total,
    string Level,
    EarlyWarningCall Call,
    bool IsComplete,
    IReadOnlyList<EarlyWarningPart> Parts,
    IReadOnlyList<string> Missing,
    IReadOnlyList<string> Concerns,
    string Summary,
    string Advice)
{
    /// <summary>"NEWS2", "PEWS" or "MEWS".</summary>
    public string Name => EarlyWarning.NameOf(Chart);

    /// <summary>What the other modules are told (<see cref="VitalSignsRecorded"/>).</summary>
    public EarlyWarningResult ToResult() => new(Chart, Total, Level, Call, IsComplete, Summary);
}

/// <summary>
/// Chooses the early warning chart for a set of vital signs and scores it there. A woman pregnant or within six weeks after
/// a delivery is scored on the national maternity early warning score (<see cref="Mews"/>), never on NEWS2, whatever her
/// age; a child under 16 on the national paediatric early warning system for the child's age band (<see cref="Pews"/>),
/// where the hospital has switched PEWS on (<c>clinical.pews.enabled</c>: its respiration and heart-rate bands await the
/// paediatricians' sign-off), and otherwise not at all; everyone else on NEWS2 (<see cref="News2"/>). An unknown date of
/// birth is scored as an adult's, as the vital-sign flags are. The chart is chosen for the patient as they were on the
/// hospital day the set was taken (age on that day, obstetric stage then), so a set reads the same later as when it was
/// recorded.
/// </summary>
public static class EarlyWarning
{
    /// <summary>Why a child's vital signs have no early warning score while the hospital has not switched PEWS on.</summary>
    public const string PewsNotSwitchedOn = "PEWS is not switched on at this hospital (the chart awaits clinical sign-off)";

    /// <summary>"NEWS2", "PEWS" or "MEWS".</summary>
    public static string NameOf(EarlyWarningChart chart) => chart switch
    {
        EarlyWarningChart.Pews => "PEWS",
        EarlyWarningChart.Mews => "MEWS",
        _ => "NEWS2",
    };

    /// <summary>
    /// The hospital's calendar day (India time) of an instant: the day a set is scored for (age and obstetric stage), and the
    /// day the obstetric rules count from. Never the UTC date, which is still the day before in India until 05:30.
    /// </summary>
    public static DateOnly HospitalDay(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, HospitalTimeZone.Zone).DateTime);

    /// <summary>The chart for a patient born on <paramref name="dateOfBirth"/>, in <paramref name="obstetric"/>, on <paramref name="on"/>.</summary>
    public static EarlyWarningChart ChartFor(DateOnly? dateOfBirth, ObstetricStage? obstetric, DateOnly on) =>
        obstetric is not null ? EarlyWarningChart.Mews
        : dateOfBirth is { } dob && Age.InYears(dob, on) < News2.MinimumAgeYears ? EarlyWarningChart.Pews
        : EarlyWarningChart.News2;

    /// <summary>
    /// The score of <paramref name="reading"/> on the patient's chart (<see cref="ChartFor"/>), or null when none of the
    /// parameters that chart scores was taken, or when the chart is PEWS and <paramref name="pewsEnabled"/> is false (the
    /// hospital has not switched it on: <see cref="WhyNoScore"/>).
    /// </summary>
    public static EarlyWarningScore? Score(EarlyWarningReading reading, DateOnly? dateOfBirth, ObstetricStage? obstetric, DateOnly on, bool pewsEnabled) =>
        ChartFor(dateOfBirth, obstetric, on) switch
        {
            EarlyWarningChart.Mews => Mews.Score(reading, postnatal: obstetric == ObstetricStage.Postnatal),
            EarlyWarningChart.Pews => pewsEnabled ? Pews.Score(reading, dateOfBirth!.Value, on) : null,
            _ => News2.Score(reading.ToNews2Reading(), dateOfBirth, on)?.ToEarlyWarning(),
        };

    /// <summary>
    /// Why a set scored on <paramref name="chart"/> has no score, in words: PEWS not switched on at the hospital
    /// (<see cref="PewsNotSwitchedOn"/>), or none of the parameters the chart scores taken ("None of the PEWS parameters
    /// were taken"; with <paramref name="takenAt"/>, the hospital's time of the set: "The observations at 10:30 have none of
    /// the PEWS parameters").
    /// </summary>
    public static string WhyNoScore(EarlyWarningChart chart, bool pewsEnabled, TimeOnly? takenAt = null) =>
        chart == EarlyWarningChart.Pews && !pewsEnabled ? PewsNotSwitchedOn
        : takenAt is { } time ? $"The observations at {time.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)} have none of the {NameOf(chart)} parameters"
        : $"None of the {NameOf(chart)} parameters were taken";

    /// <summary>" — incomplete" after the summary of a score from fewer parameters than the chart scores.</summary>
    internal static string Incomplete(string summary, bool isComplete) => isComplete ? summary : summary + " — incomplete";
}
