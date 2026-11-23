using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// Which early warning chart a set of vital signs is scored on: a child under 16 on the paediatric chart for the age band
/// (PEWS) where the hospital has switched it on, and on none while it has not; a woman pregnant or within six weeks after a
/// delivery on the maternity chart (MEWS) and never on NEWS2; everyone else on NEWS2, unchanged. The day is the hospital's
/// (India time), never the UTC date.
/// </summary>
public sealed class EarlyWarningChartTests
{
    private static readonly DateOnly Today = new(2026, 11, 22);
    private static readonly TimeSpan India = TimeSpan.FromHours(5.5);

    /// <summary>Normal adult observations, with a pulse of 105 (normal in pregnancy, 1 on NEWS2).</summary>
    private static EarlyWarningReading Adult(int pulse = 105) =>
        new(RespiratoryRate: 18, SpO2: 97, Scale: SpO2Scale.Scale1, OnSupplementalOxygen: false, SystolicBp: 118, DiastolicBp: 74, Pulse: pulse,
            Consciousness: Consciousness.Alert, TemperatureCelsius: 37.0m);

    [Theory]
    [InlineData(0, 6, "0–11 months")]
    [InlineData(0, 11, "0–11 months")]
    [InlineData(1, 0, "1–4 years")]
    [InlineData(4, 11, "1–4 years")]
    [InlineData(5, 0, "5–12 years")]
    [InlineData(12, 11, "5–12 years")]
    [InlineData(13, 0, "13 years and over")]
    [InlineData(15, 11, "13 years and over")]
    public void A_child_under_16_is_scored_on_pews_for_the_age_band_where_pews_is_switched_on(int years, int months, string band)
    {
        var dateOfBirth = Today.AddYears(-years).AddMonths(-months);
        EarlyWarning.ChartFor(dateOfBirth, null, Today).ShouldBe(EarlyWarningChart.Pews);
        var score = EarlyWarning.Score(Adult(), dateOfBirth, null, Today, pewsEnabled: true).ShouldNotBeNull("a child's vital signs are scored");
        (score.Chart, score.Name, score.Band).ShouldBe((EarlyWarningChart.Pews, "PEWS", band));
    }

    [Theory]
    [InlineData(0, 6)]
    [InlineData(3, 0)]
    [InlineData(8, 0)]
    [InlineData(15, 11)]
    public void While_pews_is_not_switched_on_a_child_has_no_score_and_the_reason_says_so(int years, int months)
    {
        var dateOfBirth = Today.AddYears(-years).AddMonths(-months);

        // Respiration 75 and SpO₂ 85 would score 4 each on any age chart: still nothing while PEWS is off.
        EarlyWarning.Score(Adult() with { RespiratoryRate = 75, SpO2 = 85 }, dateOfBirth, null, Today, pewsEnabled: false)
            .ShouldBeNull("the chart awaits clinical sign-off");
        EarlyWarning.WhyNoScore(EarlyWarningChart.Pews, pewsEnabled: false).ShouldBe("PEWS is not switched on at this hospital (the chart awaits clinical sign-off)");
        EarlyWarning.WhyNoScore(EarlyWarningChart.Pews, pewsEnabled: false, new TimeOnly(11, 30)).ShouldBe(EarlyWarning.PewsNotSwitchedOn);
    }

    [Fact]
    public void The_pews_switch_changes_nothing_for_an_adult_or_a_pregnant_woman()
    {
        var adult = EarlyWarning.Score(Adult(), Today.AddYears(-40), null, Today, pewsEnabled: false).ShouldNotBeNull();
        adult.Chart.ShouldBe(EarlyWarningChart.News2);
        var pregnantGirl = EarlyWarning.Score(Adult(), Today.AddYears(-15), ObstetricStage.Pregnant, Today, pewsEnabled: false).ShouldNotBeNull();
        pregnantGirl.Chart.ShouldBe(EarlyWarningChart.Mews, "MEWS is not switched off with PEWS: a pregnant girl under 16 is scored on it");
    }

    [Fact]
    public void A_set_with_none_of_its_charts_parameters_says_so_by_the_charts_name()
    {
        EarlyWarning.WhyNoScore(EarlyWarningChart.Pews, pewsEnabled: true).ShouldBe("None of the PEWS parameters were taken");
        EarlyWarning.WhyNoScore(EarlyWarningChart.News2, pewsEnabled: false).ShouldBe("None of the NEWS2 parameters were taken");
        EarlyWarning.WhyNoScore(EarlyWarningChart.Mews, pewsEnabled: true, new TimeOnly(9, 5)).ShouldBe("The observations at 09:05 have none of the MEWS parameters");
    }

    [Fact]
    public void From_the_16th_birthday_NEWS2_takes_over()
    {
        EarlyWarning.ChartFor(Today.AddYears(-16), null, Today).ShouldBe(EarlyWarningChart.News2);
        EarlyWarning.ChartFor(Today.AddYears(-16).AddDays(1), null, Today).ShouldBe(EarlyWarningChart.Pews, "the day before the 16th birthday");
    }

    [Fact]
    public void A_set_taken_at_2330_india_time_on_the_eve_of_the_16th_birthday_is_a_childs_and_one_at_0030_on_the_birthday_an_adults()
    {
        var birthday = Today;
        var dateOfBirth = birthday.AddYears(-16);

        // 23:30 the evening before (18:00 UTC) and 00:30 on the birthday (19:00 UTC, still the evening before in UTC).
        var evening = Set(new DateTimeOffset(birthday.AddDays(-1).ToDateTime(new TimeOnly(23, 30)), India));
        var night = Set(new DateTimeOffset(birthday.ToDateTime(new TimeOnly(0, 30)), India));
        night.RecordedAt.UtcDateTime.Date.ShouldBe(evening.RecordedAt.UtcDateTime.Date, "both are on the same UTC date");

        (evening.RecordedOn, evening.ChartFor(dateOfBirth)).ShouldBe((birthday.AddDays(-1), EarlyWarningChart.Pews));
        evening.PewsEnabled = true;
        evening.Score(dateOfBirth).ShouldNotBeNull().Chart.ShouldBe(EarlyWarningChart.Pews);
        evening.PewsEnabled = false;
        evening.Score(dateOfBirth).ShouldBeNull("a child's set, and PEWS was off when it was taken");

        (night.RecordedOn, night.ChartFor(dateOfBirth)).ShouldBe((birthday, EarlyWarningChart.News2));
        night.Score(dateOfBirth).ShouldNotBeNull().Chart.ShouldBe(EarlyWarningChart.News2, "16 on the hospital's day");
    }

    [Fact]
    public void A_childs_vital_signs_at_an_escalation_level_call_for_a_review_and_name_the_score()
    {
        // A three-year-old: respiration 45 (2), moderate distress (2), SpO₂ 93 (1), on oxygen (2), heart rate 155 (2), alert: 9, high.
        var reading = new EarlyWarningReading(45, 93, SpO2Scale.Scale1, true, 92, 58, 155, Consciousness.Alert, 38.4m, RespiratoryDistress.Moderate);
        var score = EarlyWarning.Score(reading, Today.AddYears(-3), null, Today, pewsEnabled: true).ShouldNotBeNull();
        (score.Total, score.Level, score.Call, score.IsComplete).ShouldBe((9, "high", EarlyWarningCall.Urgent, true));
        score.Summary.ShouldBe("PEWS 9 (high)");
    }

    [Fact]
    public void A_pregnant_woman_is_scored_on_mews_and_not_on_news2()
    {
        var dateOfBirth = Today.AddYears(-28);
        EarlyWarning.ChartFor(dateOfBirth, ObstetricStage.Pregnant, Today).ShouldBe(EarlyWarningChart.Mews);
        var pregnant = EarlyWarning.Score(Adult(), dateOfBirth, ObstetricStage.Pregnant, Today, pewsEnabled: false).ShouldNotBeNull();
        (pregnant.Chart, pregnant.Name, pregnant.Band, pregnant.Total).ShouldBe((EarlyWarningChart.Mews, "MEWS", "pregnant", 0),
            "a pulse of 105 is normal in pregnancy");
        EarlyWarning.Score(Adult(), dateOfBirth, null, Today, pewsEnabled: false).ShouldNotBeNull().ShouldSatisfyAllConditions(
            "the same set scores 1 on NEWS2 when she is not pregnant", s => s.Chart.ShouldBe(EarlyWarningChart.News2), s => s.Total.ShouldBe(1));
    }

    [Fact]
    public void Within_six_weeks_after_a_delivery_she_is_scored_on_mews_with_the_postnatal_pulse_bands()
    {
        var postnatal = EarlyWarning.Score(Adult(), Today.AddYears(-28), ObstetricStage.Postnatal, Today, pewsEnabled: false).ShouldNotBeNull();
        (postnatal.Chart, postnatal.Band, postnatal.Total).ShouldBe((EarlyWarningChart.Mews, "postnatal", 1), "105 is 99–107 on the postnatal pulse bands");
    }

    [Fact]
    public void A_pregnant_girl_under_16_is_scored_on_the_maternity_chart() =>
        EarlyWarning.ChartFor(Today.AddYears(-15), ObstetricStage.Pregnant, Today).ShouldBe(EarlyWarningChart.Mews);

    [Fact]
    public void An_adults_news2_is_unchanged()
    {
        var reading = new EarlyWarningReading(22, 95, SpO2Scale.Scale1, true, 105, 70, 95, Consciousness.Alert, 37.4m);
        var news2 = News2.Score(reading.ToNews2Reading(), Today.AddYears(-40), Today).ShouldNotBeNull();
        var score = EarlyWarning.Score(reading, Today.AddYears(-40), null, Today, pewsEnabled: true).ShouldNotBeNull();
        (score.Chart, score.Total, score.Summary, score.IsComplete).ShouldBe((EarlyWarningChart.News2, news2.Total, news2.Summary, news2.IsComplete));
        (score.Level, score.Call).ShouldBe(("high", EarlyWarningCall.Emergency));
        score.Parts.Select(p => (p.Parameter, p.Points)).ShouldBe(news2.Parts.Select(p => (p.Parameter, p.Points)));

        // NEWS2's own levels: a single 3 is low-medium and urgent, 5–6 medium and urgent, 0–4 low and routine.
        EarlyWarning.Score(Adult(pulse: 75) with { SystolicBp = 88 }, null, null, Today, pewsEnabled: true).ShouldNotBeNull()
            .ShouldSatisfyAllConditions(s => s.Level.ShouldBe("low-medium"), s => s.Call.ShouldBe(EarlyWarningCall.Urgent));
        EarlyWarning.Score(Adult(pulse: 75), null, null, Today, pewsEnabled: true).ShouldNotBeNull()
            .ShouldSatisfyAllConditions(s => s.Level.ShouldBe("low"), s => s.Call.ShouldBe(EarlyWarningCall.None));
    }

    [Fact]
    public void An_unknown_date_of_birth_is_scored_as_an_adult() =>
        EarlyWarning.ChartFor(null, null, Today).ShouldBe(EarlyWarningChart.News2);

    [Fact]
    public void The_recorded_event_names_the_chart_and_leaves_the_news2_fields_to_news2()
    {
        var child = new VitalSigns
        {
            PatientId = Guid.NewGuid(),
            RecordedAt = new DateTimeOffset(2026, 11, 22, 4, 0, 0, TimeSpan.Zero),
            RespiratoryRate = 52,
            SpO2 = 97,
            Pulse = 120,
            Consciousness = Consciousness.Alert,
            RespiratoryDistress = RespiratoryDistress.None,
        };
        child.PewsEnabled = true;
        child.MarkRecorded(child.Score(Today.AddYears(-3)));
        var recorded = child.DomainEvents.OfType<VitalSignsRecorded>().ShouldHaveSingleItem();
        recorded.News2Total.ShouldBeNull("the child is not scored on NEWS2");
        var paediatric = recorded.EarlyWarning.ShouldNotBeNull();
        (paediatric.Chart, paediatric.Total, paediatric.Call).ShouldBe((EarlyWarningChart.Pews, 4, EarlyWarningCall.Urgent), "respiration 52 at three scores 4");

        var adult = new VitalSigns
        {
            PatientId = Guid.NewGuid(),
            RecordedAt = child.RecordedAt,
            RespiratoryRate = 22,
            SpO2 = 95,
            OnSupplementalOxygen = true,
            SystolicBp = 118,
            Pulse = 88,
            Consciousness = Consciousness.Alert,
            Temperature = 37.4m,
        };
        adult.MarkRecorded(adult.Score(Today.AddYears(-40)));
        var news2 = adult.DomainEvents.OfType<VitalSignsRecorded>().ShouldHaveSingleItem();
        (news2.News2Total, news2.News2Summary, news2.EarlyWarning!.Chart, news2.EarlyWarning.Total).ShouldBe((5, "NEWS2 5", EarlyWarningChart.News2, 5));
    }

    [Fact]
    public void While_pews_is_off_a_childs_set_raises_an_event_with_no_score_so_nothing_escalates()
    {
        var child = new VitalSigns
        {
            PatientId = Guid.NewGuid(),
            RecordedAt = new DateTimeOffset(2026, 11, 22, 4, 0, 0, TimeSpan.Zero),
            RespiratoryRate = 75,
            SpO2 = 85,
            Pulse = 190,
            Consciousness = Consciousness.Pain,
            RespiratoryDistress = RespiratoryDistress.Severe,
        };
        child.MarkRecorded(child.Score(Today.AddYears(-3)));
        var recorded = child.DomainEvents.OfType<VitalSignsRecorded>().ShouldHaveSingleItem();
        (recorded.EarlyWarning, recorded.News2Total).ShouldBe((null, null), "no chart scores a child while PEWS is off: Inpatient raises nothing");
    }

    private static VitalSigns Set(DateTimeOffset at) => new()
    {
        PatientId = Guid.NewGuid(),
        RecordedAt = at,
        RespiratoryRate = 18,
        SpO2 = 97,
        SystolicBp = 118,
        Pulse = 80,
        Consciousness = Consciousness.Alert,
        Temperature = 37.0m,
        RespiratoryDistress = RespiratoryDistress.None,
    };
}

/// <summary>
/// When HC360 holds a woman pregnant, or within six weeks after a delivery, from her pregnancy flag, the birth register and a
/// maternity stay; a pregnancy flag left on from before her latest delivery says nothing of the days after it.
/// </summary>
public sealed class ObstetricsTests
{
    private static readonly DateOnly Today = new(2026, 11, 22);
    private static readonly TimeSpan India = TimeSpan.FromHours(5.5);

    /// <summary>A pregnancy flag put on at 10:00 India time on <paramref name="raisedOn"/>.</summary>
    private static PregnancyFlag Flag(DateOnly raisedOn, DateOnly? expected = null, DateOnly? deliveredOn = null) =>
        new(new DateTimeOffset(raisedOn.ToDateTime(new TimeOnly(10, 0)), India), expected, deliveredOn);

    [Fact]
    public void A_pregnancy_flag_on_her_makes_her_pregnant_until_six_weeks_after_the_expected_delivery()
    {
        Obstetrics.StageOn([Flag(Today.AddDays(-200), Today.AddDays(40))], [], null, Today).ShouldBe(ObstetricStage.Pregnant);
        Obstetrics.StageOn([Flag(Today.AddDays(-200))], [], null, Today).ShouldBe(ObstetricStage.Pregnant, "no expected date given");

        // Past the expected date she is overdue or has delivered unrecorded: still the maternity chart, for six weeks.
        Obstetrics.StageOn([Flag(Today.AddDays(-300), Today.AddDays(-42))], [], null, Today).ShouldBe(ObstetricStage.Pregnant);
        Obstetrics.StageOn([Flag(Today.AddDays(-300), Today.AddDays(-43))], [], null, Today).ShouldBeNull("a flag left on long after the expected date");
        Obstetrics.StageOn([], [], null, Today).ShouldBeNull();
    }

    [Fact]
    public void A_flag_counts_from_the_day_it_was_put_on_so_observations_entered_for_an_earlier_day_stay_on_news2()
    {
        // Put on today at 10:00: a set taken at 08:00 today is on the maternity chart (the same day), one entered for yesterday is not.
        Obstetrics.StageOn([Flag(Today, Today.AddDays(120))], [], null, Today).ShouldBe(ObstetricStage.Pregnant);
        Obstetrics.StageOn([Flag(Today, Today.AddDays(120))], [], null, Today.AddDays(-1)).ShouldBeNull("the flag did not exist yet");
        Obstetrics.StageAt([Flag(Today, Today.AddDays(120))], [], null, new DateTimeOffset(Today.ToDateTime(new TimeOnly(8, 0)), India))
            .ShouldBe(ObstetricStage.Pregnant, "earlier the same India day");
    }

    [Fact]
    public void A_delivery_makes_her_postnatal_for_six_weeks_whether_in_the_birth_register_or_on_her_flag()
    {
        Obstetrics.StageOn([], [Today], null, Today).ShouldBe(ObstetricStage.Postnatal);
        Obstetrics.StageOn([], [Today.AddDays(-42)], null, Today).ShouldBe(ObstetricStage.Postnatal);
        Obstetrics.StageOn([], [Today.AddDays(-43)], null, Today).ShouldBeNull("more than six weeks after the delivery");
        Obstetrics.StageOn([Flag(Today.AddDays(-8), deliveredOn: Today.AddDays(-10))], [], null, Today).ShouldBe(ObstetricStage.Postnatal, "delivered elsewhere, on her flag");
        Obstetrics.StageOn([Flag(Today.AddDays(-48), deliveredOn: Today.AddDays(-50))], [], null, Today).ShouldBeNull("the flag's delivery was more than six weeks ago");

        // The delivery wins over a pregnancy flag nobody took off, and a set taken before the delivery was in pregnancy.
        Obstetrics.StageOn([Flag(Today.AddDays(-200), Today.AddDays(20))], [Today.AddDays(-3)], null, Today).ShouldBe(ObstetricStage.Postnatal);
        Obstetrics.StageOn([], [Today.AddDays(5)], null, Today).ShouldBe(ObstetricStage.Pregnant, "observations entered for a day before the delivery");
    }

    [Theory]
    [InlineData(43)]
    [InlineData(50)]
    [InlineData(63)]
    [InlineData(200)]
    public void From_day_43_after_her_delivery_a_pregnancy_flag_left_on_from_before_it_says_nothing(int daysAfter)
    {
        var delivered = Today.AddDays(-daysAfter);
        var on = Today;

        // A preterm delivery three weeks before the flag's expected date, with the flag still on: once mistaken for a pregnancy
        // until six weeks past the expected date (day 63), and for ever with no expected date.
        Obstetrics.StageOn([Flag(delivered.AddDays(-100), delivered.AddDays(21))], [delivered], null, on).ShouldBeNull("stale flag with an expected date");
        Obstetrics.StageOn([Flag(delivered.AddDays(-100))], [delivered], null, on).ShouldBeNull("stale flag with no expected date");

        // Recorded as the day she delivered, on another of her flags, it ends the stale flag the same way.
        Obstetrics.StageOn([Flag(delivered.AddDays(-100)), Flag(delivered.AddDays(2), deliveredOn: delivered)], [], null, on).ShouldBeNull();
    }

    [Fact]
    public void Up_to_day_42_after_the_delivery_she_is_postnatal_even_with_the_stale_flag()
    {
        var delivered = Today.AddDays(-42);
        Obstetrics.StageOn([Flag(delivered.AddDays(-100), delivered.AddDays(21))], [delivered], null, Today).ShouldBe(ObstetricStage.Postnatal);
    }

    [Fact]
    public void A_flag_put_on_after_the_latest_delivery_is_a_new_pregnancy_and_one_put_on_the_day_of_the_delivery_is_not()
    {
        var delivered = Today.AddDays(-300);
        Obstetrics.StageOn([Flag(delivered.AddDays(200))], [delivered], null, Today).ShouldBe(ObstetricStage.Pregnant, "a new pregnancy, flagged after the delivery");
        Obstetrics.StageOn([Flag(delivered)], [delivered], null, Today).ShouldBeNull("put on the day she delivered: that pregnancy's");
        Obstetrics.StageOn([Flag(delivered.AddDays(-30)), Flag(delivered.AddDays(250), Today.AddDays(60))], [delivered.AddDays(-700), delivered], null, Today)
            .ShouldBe(ObstetricStage.Pregnant, "the latest delivery is the one that counts");
    }

    [Fact]
    public void A_maternity_stay_makes_her_pregnant_with_no_flag_and_postnatal_once_she_has_delivered_during_it()
    {
        var admitted = Today.AddDays(-2);
        Obstetrics.StageOn([], [], admitted, Today).ShouldBe(ObstetricStage.Pregnant, "admitted to the labour ward, nothing else recorded");
        Obstetrics.StageOn([], [Today.AddDays(-1)], admitted, Today).ShouldBe(ObstetricStage.Postnatal, "delivered during the stay");
        Obstetrics.StageOn([], [admitted.AddDays(-700)], admitted, Today).ShouldBe(ObstetricStage.Pregnant, "an earlier child is not this stay's delivery");

        // A long stay: still postnatal past six weeks after a delivery during it; a stale flag does not make her pregnant again.
        var longStay = Today.AddDays(-60);
        Obstetrics.StageOn([Flag(longStay.AddDays(-100))], [longStay.AddDays(5)], longStay, Today).ShouldBe(ObstetricStage.Postnatal);
    }

    [Fact]
    public void Day_42_ends_at_midnight_india_time_whatever_the_utc_date()
    {
        // Born at 00:30 India time on 11 October (19:00 UTC on 10 October): day 42 is 22 November, day 43 is 23 November.
        var born = new DateTimeOffset(2026, 10, 11, 0, 30, 0, India);
        born.UtcDateTime.Date.ShouldBe(new DateTime(2026, 10, 10));
        var lastEvening = new DateTimeOffset(2026, 11, 22, 23, 30, 0, India);
        var nextNight = new DateTimeOffset(2026, 11, 23, 0, 30, 0, India);
        (lastEvening.UtcDateTime.Date, nextNight.UtcDateTime.Date).ShouldBe((new DateTime(2026, 11, 22), new DateTime(2026, 11, 22)), "the same UTC date");

        Obstetrics.StageAt([], [born], null, lastEvening).ShouldBe(ObstetricStage.Postnatal, "day 42 in India");
        Obstetrics.StageAt([], [born], null, nextNight).ShouldBeNull("day 43 in India");

        // A stale flag put on in pregnancy (with or without an expected date) changes neither.
        var stale = new PregnancyFlag(born.AddDays(-120), DateOnly.FromDateTime(born.AddDays(21).Date), null);
        Obstetrics.StageAt([stale, stale with { ExpectedDelivery = null }], [born], null, nextNight).ShouldBeNull();
    }

    [Fact]
    public void A_flag_put_on_at_0030_india_time_on_the_day_after_the_delivery_is_after_it()
    {
        var born = new DateTimeOffset(2026, 3, 1, 23, 0, 0, India);
        var raisedNextDay = new PregnancyFlag(new DateTimeOffset(2026, 3, 2, 0, 30, 0, India), null, null);
        raisedNextDay.RaisedAt.UtcDateTime.Date.ShouldBe(new DateTime(2026, 3, 1), "the same UTC date as the delivery");
        Obstetrics.StageAt([raisedNextDay], [born], null, new DateTimeOffset(2026, 11, 22, 10, 0, 0, India))
            .ShouldBe(ObstetricStage.Pregnant, "put on the day after she delivered, in India: a new pregnancy");
    }
}
