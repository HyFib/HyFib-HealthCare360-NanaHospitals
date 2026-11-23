using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// The paediatric early warning score (<see cref="Pews"/>): each age band's respiration and heart rate rows at their
/// boundaries, the rows every age shares, the escalation levels and what they call for. The age bands, the weights, the
/// levels and the SpO₂ rows are the NHS England 2023 charts'; the respiration and heart-rate rows are provisional
/// placeholders, NOT the published charts'. They are replaced, here and in <see cref="Pews"/> together, by the transcription
/// of the four charts the hospital's paediatricians sign off, before PEWS is switched on (<c>clinical.pews.enabled</c>).
/// </summary>
public sealed class PewsTests
{
    private static readonly DateOnly Today = new(2026, 11, 22);

    /// <summary>A child of each age band, and observations that score 0 at that age.</summary>
    private static (DateOnly DateOfBirth, int Respiration, int HeartRate) Child(PewsAgeGroup group) => group switch
    {
        PewsAgeGroup.UnderOneYear => (Today.AddMonths(-6), 40, 130),
        PewsAgeGroup.OneToFourYears => (Today.AddYears(-3), 26, 110),
        PewsAgeGroup.FiveToTwelveYears => (Today.AddYears(-8), 20, 90),
        _ => (Today.AddYears(-14), 16, 75),
    };

    private static EarlyWarningScore Score(
        PewsAgeGroup group, int? rr = 0, int? spo2 = 98, bool oxygen = false, int? heartRate = 0, Consciousness? level = Consciousness.Alert,
        RespiratoryDistress? distress = RespiratoryDistress.None)
    {
        var child = Child(group);
        var reading = new EarlyWarningReading(rr == 0 ? child.Respiration : rr, spo2, SpO2Scale.Scale1, oxygen, 100, 60, heartRate == 0 ? child.HeartRate : heartRate,
            level, 37.0m, distress);
        return Pews.Score(reading, child.DateOfBirth, Today).ShouldNotBeNull();
    }

    private static int Points(EarlyWarningScore score, string parameter) => score.Parts.Single(p => p.Parameter == parameter).Points;

    [Theory]
    [InlineData(PewsAgeGroup.UnderOneYear, 19, 4)]
    [InlineData(PewsAgeGroup.UnderOneYear, 20, 2)]
    [InlineData(PewsAgeGroup.UnderOneYear, 24, 2)]
    [InlineData(PewsAgeGroup.UnderOneYear, 25, 1)]
    [InlineData(PewsAgeGroup.UnderOneYear, 29, 1)]
    [InlineData(PewsAgeGroup.UnderOneYear, 30, 0)]
    [InlineData(PewsAgeGroup.UnderOneYear, 49, 0)]
    [InlineData(PewsAgeGroup.UnderOneYear, 50, 1)]
    [InlineData(PewsAgeGroup.UnderOneYear, 59, 1)]
    [InlineData(PewsAgeGroup.UnderOneYear, 60, 2)]
    [InlineData(PewsAgeGroup.UnderOneYear, 69, 2)]
    [InlineData(PewsAgeGroup.UnderOneYear, 70, 4)]
    [InlineData(PewsAgeGroup.OneToFourYears, 14, 4)]
    [InlineData(PewsAgeGroup.OneToFourYears, 15, 2)]
    [InlineData(PewsAgeGroup.OneToFourYears, 17, 2)]
    [InlineData(PewsAgeGroup.OneToFourYears, 18, 1)]
    [InlineData(PewsAgeGroup.OneToFourYears, 19, 1)]
    [InlineData(PewsAgeGroup.OneToFourYears, 20, 0)]
    [InlineData(PewsAgeGroup.OneToFourYears, 34, 0)]
    [InlineData(PewsAgeGroup.OneToFourYears, 35, 1)]
    [InlineData(PewsAgeGroup.OneToFourYears, 39, 1)]
    [InlineData(PewsAgeGroup.OneToFourYears, 40, 2)]
    [InlineData(PewsAgeGroup.OneToFourYears, 49, 2)]
    [InlineData(PewsAgeGroup.OneToFourYears, 50, 4)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 9, 4)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 10, 2)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 11, 2)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 12, 1)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 14, 1)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 15, 0)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 24, 0)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 25, 1)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 29, 1)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 30, 2)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 34, 2)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 35, 4)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 7, 4)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 8, 2)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 9, 2)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 10, 1)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 11, 1)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 12, 0)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 20, 0)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 21, 1)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 24, 1)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 25, 2)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 29, 2)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 30, 4)]
    public void Respiration_rate_bands_by_age(PewsAgeGroup group, int rr, int points) =>
        Points(Score(group, rr: rr), "Respiration").ShouldBe(points);

    [Theory]
    [InlineData(PewsAgeGroup.UnderOneYear, 79, 4)]
    [InlineData(PewsAgeGroup.UnderOneYear, 80, 2)]
    [InlineData(PewsAgeGroup.UnderOneYear, 89, 2)]
    [InlineData(PewsAgeGroup.UnderOneYear, 90, 1)]
    [InlineData(PewsAgeGroup.UnderOneYear, 109, 1)]
    [InlineData(PewsAgeGroup.UnderOneYear, 110, 0)]
    [InlineData(PewsAgeGroup.UnderOneYear, 159, 0)]
    [InlineData(PewsAgeGroup.UnderOneYear, 160, 1)]
    [InlineData(PewsAgeGroup.UnderOneYear, 169, 1)]
    [InlineData(PewsAgeGroup.UnderOneYear, 170, 2)]
    [InlineData(PewsAgeGroup.UnderOneYear, 179, 2)]
    [InlineData(PewsAgeGroup.UnderOneYear, 180, 4)]
    [InlineData(PewsAgeGroup.OneToFourYears, 69, 4)]
    [InlineData(PewsAgeGroup.OneToFourYears, 70, 2)]
    [InlineData(PewsAgeGroup.OneToFourYears, 79, 2)]
    [InlineData(PewsAgeGroup.OneToFourYears, 80, 1)]
    [InlineData(PewsAgeGroup.OneToFourYears, 89, 1)]
    [InlineData(PewsAgeGroup.OneToFourYears, 90, 0)]
    [InlineData(PewsAgeGroup.OneToFourYears, 139, 0)]
    [InlineData(PewsAgeGroup.OneToFourYears, 140, 1)]
    [InlineData(PewsAgeGroup.OneToFourYears, 149, 1)]
    [InlineData(PewsAgeGroup.OneToFourYears, 150, 2)]
    [InlineData(PewsAgeGroup.OneToFourYears, 169, 2)]
    [InlineData(PewsAgeGroup.OneToFourYears, 170, 4)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 49, 4)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 50, 2)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 59, 2)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 60, 1)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 69, 1)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 70, 0)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 119, 0)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 120, 1)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 129, 1)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 130, 2)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 139, 2)]
    [InlineData(PewsAgeGroup.FiveToTwelveYears, 140, 4)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 39, 4)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 40, 2)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 49, 2)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 50, 1)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 59, 1)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 60, 0)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 99, 0)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 100, 1)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 109, 1)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 110, 2)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 129, 2)]
    [InlineData(PewsAgeGroup.ThirteenAndOver, 130, 4)]
    public void Heart_rate_bands_by_age(PewsAgeGroup group, int heartRate, int points) =>
        Points(Score(group, heartRate: heartRate), "Heart rate").ShouldBe(points);

    [Theory]
    [InlineData(91, 4)]
    [InlineData(92, 1)]
    [InlineData(94, 1)]
    [InlineData(95, 0)]
    public void Oxygen_saturation_scores_the_same_at_every_age(int spo2, int points)
    {
        foreach (var group in Enum.GetValues<PewsAgeGroup>())
        {
            Points(Score(group, spo2: spo2), "SpO₂").ShouldBe(points, group.ToString());
        }
    }

    [Theory]
    [InlineData(RespiratoryDistress.None, 0)]
    [InlineData(RespiratoryDistress.Mild, 1)]
    [InlineData(RespiratoryDistress.Moderate, 2)]
    [InlineData(RespiratoryDistress.Severe, 4)]
    public void Respiratory_distress(RespiratoryDistress distress, int points) =>
        Points(Score(PewsAgeGroup.OneToFourYears, distress: distress), "Respiratory distress").ShouldBe(points);

    [Theory]
    [InlineData(Consciousness.Alert, 0)]
    [InlineData(Consciousness.NewConfusion, 2)]
    [InlineData(Consciousness.Voice, 2)]
    [InlineData(Consciousness.Pain, 4)]
    [InlineData(Consciousness.Unresponsive, 4)]
    public void Consciousness_on_avpu(Consciousness level, int points) =>
        Points(Score(PewsAgeGroup.FiveToTwelveYears, level: level), "Consciousness").ShouldBe(points);

    [Fact]
    public void Supplemental_oxygen_scores_2_and_air_0()
    {
        Points(Score(PewsAgeGroup.UnderOneYear, oxygen: true), "Oxygen").ShouldBe(Pews.SupplementalOxygenPoints);
        Points(Score(PewsAgeGroup.UnderOneYear), "Oxygen").ShouldBe(0);
    }

    [Theory]
    [InlineData(0, false, PewsLevel.None)]
    [InlineData(1, false, PewsLevel.Low)]
    [InlineData(4, false, PewsLevel.Low)]
    [InlineData(5, false, PewsLevel.Medium)]
    [InlineData(8, false, PewsLevel.Medium)]
    [InlineData(9, false, PewsLevel.High)]
    [InlineData(12, false, PewsLevel.High)]
    [InlineData(13, false, PewsLevel.Emergency)]
    [InlineData(4, true, PewsLevel.High)]
    [InlineData(7, true, PewsLevel.High)]
    [InlineData(14, true, PewsLevel.Emergency)]
    public void Escalation_levels_follow_the_total_and_a_single_4_calls_for_a_medical_review(int total, bool singleFour, PewsLevel level) =>
        Pews.LevelFor(total, singleFour).ShouldBe(level);

    [Theory]
    [InlineData(PewsLevel.None, EarlyWarningCall.None)]
    [InlineData(PewsLevel.Low, EarlyWarningCall.None)]
    [InlineData(PewsLevel.Medium, EarlyWarningCall.Urgent)]
    [InlineData(PewsLevel.High, EarlyWarningCall.Urgent)]
    [InlineData(PewsLevel.Emergency, EarlyWarningCall.Emergency)]
    public void Medium_and_high_call_for_an_urgent_review_and_emergency_for_the_emergency_response(PewsLevel level, EarlyWarningCall call) =>
        Pews.CallFor(level).ShouldBe(call);

    [Fact]
    public void Each_set_is_scored_and_summed_with_its_level()
    {
        Score(PewsAgeGroup.OneToFourYears).ShouldSatisfyAllConditions(
            s => s.Total.ShouldBe(0), s => s.Level.ShouldBe("none"), s => s.Call.ShouldBe(EarlyWarningCall.None), s => s.Summary.ShouldBe("PEWS 0"),
            s => s.IsComplete.ShouldBeTrue());

        // 1–4 years: respiration 37 (1), mild distress (1), SpO₂ 93 (1), heart rate 145 (1): 4, low.
        Score(PewsAgeGroup.OneToFourYears, rr: 37, spo2: 93, heartRate: 145, distress: RespiratoryDistress.Mild).ShouldSatisfyAllConditions(
            s => s.Total.ShouldBe(4), s => s.Level.ShouldBe("low"), s => s.Call.ShouldBe(EarlyWarningCall.None), s => s.Summary.ShouldBe("PEWS 4 (low)"));

        // 5–12 years: respiration 31 (2), moderate distress (2), on oxygen (2): 6, medium.
        Score(PewsAgeGroup.FiveToTwelveYears, rr: 31, oxygen: true, distress: RespiratoryDistress.Moderate).ShouldSatisfyAllConditions(
            s => s.Total.ShouldBe(6), s => s.Level.ShouldBe("medium"), s => s.Call.ShouldBe(EarlyWarningCall.Urgent), s => s.Summary.ShouldBe("PEWS 6 (medium)"));

        // 0–11 months: respiration 75 (4), severe distress (4), SpO₂ 90 (4), on oxygen (2), heart rate 185 (4), responds to pain (4): 22.
        Score(PewsAgeGroup.UnderOneYear, rr: 75, spo2: 90, oxygen: true, heartRate: 185, level: Consciousness.Pain, distress: RespiratoryDistress.Severe)
            .ShouldSatisfyAllConditions(s => s.Total.ShouldBe(22), s => s.Level.ShouldBe("emergency"), s => s.Call.ShouldBe(EarlyWarningCall.Emergency),
                s => s.Summary.ShouldBe("PEWS 22 (emergency)"));
    }

    [Fact]
    public void A_single_parameter_scoring_4_is_high_whatever_the_total_and_names_it_as_the_chart_does()
    {
        var score = Score(PewsAgeGroup.ThirteenAndOver, spo2: 90);
        (score.Total, score.Level, score.Call).ShouldBe((4, "high", EarlyWarningCall.Urgent));
        score.Summary.ShouldBe("PEWS 4 (high: SpO₂ scored 4)");

        // SpO₂ 90 (4) and heart rate 185 (4) at 0–11 months: 8 is medium by the total, high by a single 4.
        Score(PewsAgeGroup.UnderOneYear, spo2: 90, heartRate: 185).Summary.ShouldBe("PEWS 8 (high: SpO₂, heart rate scored 4)");
        Score(PewsAgeGroup.FiveToTwelveYears, level: Consciousness.Pain, distress: RespiratoryDistress.Severe).Summary
            .ShouldBe("PEWS 8 (high: respiratory distress, consciousness scored 4)");
    }

    [Fact]
    public void A_score_from_fewer_parameters_is_marked_incomplete_but_still_acted_on()
    {
        var child = Child(PewsAgeGroup.OneToFourYears);
        var partial = Pews.Score(new EarlyWarningReading(52, null, SpO2Scale.Scale1, false, null, null, null, null, null), child.DateOfBirth, Today)
            .ShouldNotBeNull();
        partial.IsComplete.ShouldBeFalse();
        partial.Missing.ShouldBe(["respiratory distress", "oxygen saturation", "heart rate", "consciousness (AVPU)"]);
        (partial.Total, partial.Level).ShouldBe((4, "high"));
        partial.Summary.ShouldEndWith("— incomplete");
    }

    [Fact]
    public void Supplemental_oxygen_with_nothing_else_pews_reads_keeps_an_incomplete_score_of_2()
    {
        // On oxygen, with only a weight, a pain score or a glucose taken: the oxygen scores 2, as it asks for a look on MEWS.
        var child = Child(PewsAgeGroup.FiveToTwelveYears);
        var onOxygen = Pews.Score(new EarlyWarningReading(null, null, SpO2Scale.Scale1, true, null, null, null, null, null), child.DateOfBirth, Today)
            .ShouldNotBeNull("the oxygen alone scores");
        (onOxygen.Total, onOxygen.IsComplete).ShouldBe((Pews.SupplementalOxygenPoints, false));
        onOxygen.Parts.ShouldHaveSingleItem().Parameter.ShouldBe("Oxygen");
        onOxygen.Missing.Count.ShouldBe(5);
    }

    [Fact]
    public void Nothing_measured_on_air_is_no_score_and_blood_pressure_and_temperature_do_not_score()
    {
        var child = Child(PewsAgeGroup.FiveToTwelveYears);
        Pews.Score(new EarlyWarningReading(null, null, SpO2Scale.Scale1, false, 60, 30, null, null, 40.5m), child.DateOfBirth, Today)
            .ShouldBeNull("on air, with a pressure and a temperature: nothing PEWS scores was measured");
        Score(PewsAgeGroup.FiveToTwelveYears).Parts.Select(p => p.Parameter)
            .ShouldBe(["Respiration", "Respiratory distress", "SpO₂", "Oxygen", "Heart rate", "Consciousness"]);
    }

    [Fact]
    public void Every_chart_reads_from_the_lowest_values_up_with_one_open_row()
    {
        IEnumerable<IReadOnlyList<ChartBand>> rows = [.. Pews.Charts.SelectMany(c => new[] { c.RespiratoryRate, c.HeartRate }), Pews.OxygenSaturation];
        foreach (var bands in rows)
        {
            bands[^1].UpTo.ShouldBeNull();
            bands.Take(bands.Count - 1).Select(b => b.UpTo!.Value).ShouldBeInOrder(SortDirection.Ascending);
            bands.Take(bands.Count - 1).ShouldAllBe(b => b.UpTo != null);
            bands.Select(b => b.Points).ShouldAllBe(p => p == 0 || p == 1 || p == 2 || p == 4);
        }

        Pews.Charts.Select(c => c.Group).ShouldBe(Enum.GetValues<PewsAgeGroup>());
    }
}
