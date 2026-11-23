using System.Globalization;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// The national maternity early warning score (BMJ Medicine 2024;3:e000748, tables 2 and 3): each vital sign's bands at
/// their boundaries, the postnatal pulse bands, the escalation levels, the additional concerns and what each level calls for.
/// </summary>
public sealed class MewsTests
{
    private static EarlyWarningScore Score(
        int? rr = 16, int? spo2 = 98, decimal? temp = 36.8m, int? pulse = 85, int? sbp = 115, int? dbp = 72, bool oxygen = false,
        Consciousness? level = Consciousness.Alert, bool postnatal = false) =>
        Mews.Score(new EarlyWarningReading(rr, spo2, SpO2Scale.Scale1, oxygen, sbp, dbp, pulse, level, temp), postnatal).ShouldNotBeNull();

    private static int Points(EarlyWarningScore score, string parameter) => score.Parts.Single(p => p.Parameter == parameter).Points;

    [Theory]
    [InlineData(6, 2)]
    [InlineData(7, 1)]
    [InlineData(8, 1)]
    [InlineData(9, 0)]
    [InlineData(21, 0)]
    [InlineData(22, 1)]
    [InlineData(24, 1)]
    [InlineData(25, 2)]
    public void Respiration_rate_bands(int rr, int points) => Points(Score(rr: rr), "Respiration").ShouldBe(points);

    [Theory]
    [InlineData(92, 2)]
    [InlineData(93, 1)]
    [InlineData(94, 1)]
    [InlineData(95, 0)]
    [InlineData(100, 0)]
    public void Oxygen_saturation_scores_only_low_values(int spo2, int points) => Points(Score(spo2: spo2), "SpO₂").ShouldBe(points);

    [Theory]
    [InlineData("34.8", 2)]
    [InlineData("34.9", 1)]
    [InlineData("35.5", 1)]
    [InlineData("35.6", 0)]
    [InlineData("37.2", 0)]
    [InlineData("37.3", 1)]
    [InlineData("37.5", 1)]
    [InlineData("37.6", 2)]
    public void Temperature_bands(string temp, int points) =>
        Points(Score(temp: decimal.Parse(temp, CultureInfo.InvariantCulture)), "Temperature").ShouldBe(points);

    [Theory]
    [InlineData(62, 2)]
    [InlineData(63, 1)]
    [InlineData(70, 1)]
    [InlineData(71, 0)]
    [InlineData(112, 0)]
    [InlineData(113, 1)]
    [InlineData(121, 1)]
    [InlineData(122, 2)]
    public void Pulse_bands_in_pregnancy(int pulse, int points) => Points(Score(pulse: pulse), "Pulse").ShouldBe(points);

    [Theory]
    [InlineData(50, 2)]
    [InlineData(51, 1)]
    [InlineData(57, 1)]
    [InlineData(58, 0)]
    [InlineData(98, 0)]
    [InlineData(99, 1)]
    [InlineData(107, 1)]
    [InlineData(108, 2)]
    public void Pulse_bands_after_a_delivery_are_about_ten_lower(int pulse, int points) =>
        Points(Score(pulse: pulse, postnatal: true), "Pulse").ShouldBe(points);

    [Theory]
    [InlineData(93, 2)]
    [InlineData(94, 1)]
    [InlineData(100, 1)]
    [InlineData(101, 0)]
    [InlineData(135, 0)]
    [InlineData(136, 1)]
    [InlineData(144, 1)]
    [InlineData(145, 2)]
    public void Systolic_pressure_bands(int sbp, int points) => Points(Score(sbp: sbp), "Systolic BP").ShouldBe(points);

    [Theory]
    [InlineData(56, 2)]
    [InlineData(57, 1)]
    [InlineData(61, 1)]
    [InlineData(62, 0)]
    [InlineData(88, 0)]
    [InlineData(89, 1)]
    [InlineData(96, 1)]
    [InlineData(97, 2)]
    public void Diastolic_pressure_bands(int dbp, int points) => Points(Score(sbp: 150, dbp: dbp), "Diastolic BP").ShouldBe(points);

    [Theory]
    [InlineData(0, false, MewsLevel.Low)]
    [InlineData(1, false, MewsLevel.Low)]
    [InlineData(2, false, MewsLevel.LowMedium)]
    [InlineData(4, false, MewsLevel.LowMedium)]
    [InlineData(5, false, MewsLevel.Medium)]
    [InlineData(7, false, MewsLevel.Medium)]
    [InlineData(8, false, MewsLevel.High)]
    [InlineData(12, false, MewsLevel.High)]
    [InlineData(0, true, MewsLevel.LowMedium)]
    [InlineData(1, true, MewsLevel.LowMedium)]
    [InlineData(3, true, MewsLevel.Medium)]
    [InlineData(6, true, MewsLevel.High)]
    [InlineData(9, true, MewsLevel.High)]
    public void Escalation_levels_follow_the_total_and_an_additional_concern_raises_them_one(int total, bool concern, MewsLevel level) =>
        Mews.LevelFor(total, concern).ShouldBe(level);

    [Theory]
    [InlineData(MewsLevel.Low, EarlyWarningCall.None)]
    [InlineData(MewsLevel.LowMedium, EarlyWarningCall.Urgent)]
    [InlineData(MewsLevel.Medium, EarlyWarningCall.Urgent)]
    [InlineData(MewsLevel.High, EarlyWarningCall.Emergency)]
    public void From_low_medium_a_doctor_reviews_and_high_is_an_obstetric_emergency(MewsLevel level, EarlyWarningCall call) =>
        Mews.CallFor(level).ShouldBe(call);

    [Fact]
    public void The_six_vital_signs_are_summed()
    {
        Score().ShouldSatisfyAllConditions(
            s => s.Total.ShouldBe(0), s => s.Level.ShouldBe("low"), s => s.Call.ShouldBe(EarlyWarningCall.None), s => s.Summary.ShouldBe("MEWS 0 (low)"),
            s => s.IsComplete.ShouldBeTrue(), s => s.Band.ShouldBe("pregnant"));
        Score().Parts.Select(p => p.Parameter).ShouldBe(["Respiration", "SpO₂", "Temperature", "Pulse", "Systolic BP", "Diastolic BP"]);

        // The paper's worked example (with a temperature in the 34.9–35.5 row): 1 + 0 + 1 + 1 + 1 + 2 = 6, medium.
        Score(rr: 22, spo2: 96, temp: 35.4m, pulse: 116, sbp: 139, dbp: 102).ShouldSatisfyAllConditions(
            s => s.Total.ShouldBe(6), s => s.Level.ShouldBe("medium"), s => s.Call.ShouldBe(EarlyWarningCall.Urgent), s => s.Summary.ShouldBe("MEWS 6 (medium)"));

        // A systolic of 146 (2): 2, low-medium, the first level that asks for a doctor.
        Score(sbp: 146).ShouldSatisfyAllConditions(s => s.Total.ShouldBe(2), s => s.Level.ShouldBe("low-medium"), s => s.Call.ShouldBe(EarlyWarningCall.Urgent));

        // Respiration 26, SpO₂ 92, 38 °C, pulse 125: 8, high.
        Score(rr: 26, spo2: 92, temp: 38.0m, pulse: 125).ShouldSatisfyAllConditions(
            s => s.Total.ShouldBe(8), s => s.Level.ShouldBe("high"), s => s.Call.ShouldBe(EarlyWarningCall.Emergency));
    }

    [Fact]
    public void Reduced_consciousness_or_oxygen_raise_the_level_one_and_are_named()
    {
        var confused = Score(level: Consciousness.NewConfusion);
        (confused.Total, confused.Level, confused.Call).ShouldBe((0, "low-medium", EarlyWarningCall.Urgent));
        confused.Concerns.ShouldBe(["new confusion"]);
        confused.Summary.ShouldBe("MEWS 0 (low-medium: new confusion)");

        var onOxygen = Score(sbp: 146, oxygen: true, level: Consciousness.Voice);
        (onOxygen.Total, onOxygen.Level).ShouldBe((2, "medium"));
        onOxygen.Concerns.ShouldBe(["responds to voice", "on supplemental oxygen"]);
        Score(rr: 26, spo2: 92, temp: 38.0m, pulse: 125, oxygen: true).Level.ShouldBe("high", "high is the top level");
    }

    [Fact]
    public void At_a_total_of_0_reduced_consciousness_or_oxygen_calls_the_doctor_more_cautiously_than_the_papers_pathway()
    {
        // The paper's pathway: a concern at 0 is the midwife's, with hourly observations, and no doctor below a total of 2.
        // HC360 keeps its more cautious escalation until the obstetricians sign the deviation off (Mews, clinical.md).
        Score(oxygen: true).ShouldSatisfyAllConditions(
            s => s.Total.ShouldBe(0), s => s.Level.ShouldBe("low-medium"), s => s.Call.ShouldBe(EarlyWarningCall.Urgent),
            s => s.Summary.ShouldBe("MEWS 0 (low-medium: on supplemental oxygen)"));
        Score(level: Consciousness.Voice).Call.ShouldBe(EarlyWarningCall.Urgent);
        Score().Call.ShouldBe(EarlyWarningCall.None, "no concern at 0: the chart's observations, nothing more");
    }

    [Fact]
    public void A_score_from_fewer_parameters_is_marked_incomplete_but_still_acted_on()
    {
        var partial = Mews.Score(new EarlyWarningReading(26, null, SpO2Scale.Scale1, false, null, null, null, null, null), postnatal: true).ShouldNotBeNull();
        (partial.Total, partial.Level, partial.IsComplete, partial.Band).ShouldBe((2, "low-medium", false, "postnatal"));
        partial.Missing.ShouldBe(["oxygen saturation", "temperature", "pulse", "systolic blood pressure", "diastolic blood pressure"]);
        partial.Summary.ShouldBe("MEWS 2 (low-medium) — incomplete");
    }

    [Fact]
    public void Nothing_measured_is_no_score_unless_she_is_not_alert_or_on_supplemental_oxygen()
    {
        // On oxygen with nothing the chart scores taken (a weight, a pain score): the oxygen alone asks for a review.
        var onOxygen = Mews.Score(new EarlyWarningReading(null, null, SpO2Scale.Scale1, true, null, null, null, null, null), false).ShouldNotBeNull();
        (onOxygen.Total, onOxygen.Level, onOxygen.Call, onOxygen.IsComplete).ShouldBe((0, "low-medium", EarlyWarningCall.Urgent, false));
        onOxygen.Concerns.ShouldBe(["on supplemental oxygen"]);
        Mews.Score(new EarlyWarningReading(null, null, SpO2Scale.Scale1, false, null, null, null, null, null), false)
            .ShouldBeNull("nothing measured and no concern");
        Mews.Score(new EarlyWarningReading(null, null, SpO2Scale.Scale1, false, null, null, null, Consciousness.Alert, null), false)
            .ShouldBeNull("alert, and nothing measured");
        var drowsy = Mews.Score(new EarlyWarningReading(null, null, SpO2Scale.Scale1, false, null, null, null, Consciousness.Pain, null), false).ShouldNotBeNull();
        (drowsy.Total, drowsy.Level, drowsy.IsComplete).ShouldBe((0, "low-medium", false));
    }

    [Fact]
    public void Every_band_reads_from_the_lowest_values_up_with_one_open_row()
    {
        IReadOnlyList<ChartBand>[] rows =
            [Mews.RespiratoryRate, Mews.OxygenSaturation, Mews.Temperature, Mews.PulsePregnant, Mews.PulsePostnatal, Mews.SystolicBp, Mews.DiastolicBp];
        foreach (var bands in rows)
        {
            bands[^1].UpTo.ShouldBeNull();
            bands.Take(bands.Count - 1).ShouldAllBe(b => b.UpTo != null);
            bands.Take(bands.Count - 1).Select(b => b.UpTo!.Value).ShouldBeInOrder(SortDirection.Ascending);
            bands.Select(b => b.Points).ShouldAllBe(p => p >= 0 && p <= 2);
        }
    }
}
