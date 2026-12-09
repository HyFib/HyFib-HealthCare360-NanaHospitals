using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Safety;
using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>
/// Keeps the ward round's schedule (<see cref="DoseSchedule"/>) together with the prescription side's reading of a
/// frequency written in words (<see cref="WardFrequency"/>, <see cref="DoseCalculator"/>). An order whose frequency the
/// dose check counts as so many doses a day, but the round does not schedule, has no slots: no dose of it shows due or
/// missed, and the only way to chart one is as an extra dose.
/// </summary>
public sealed class DoseWordsTests
{
    private static readonly Dictionary<DoseFrequency, int> RoundDoses = new()
    {
        [DoseFrequency.OD] = 1,
        [DoseFrequency.HS] = 1,
        [DoseFrequency.BD] = 2,
        [DoseFrequency.TDS] = 3,
        [DoseFrequency.QID] = 4,
    };

    public static TheoryData<string, DoseFrequency> WardWords()
    {
        var data = new TheoryData<string, DoseFrequency>();
        foreach (var (word, frequency) in WardFrequency.Words.Where(w => RoundDoses.ContainsKey(w.Value)))
        {
            data.Add(word, frequency);
        }

        return data;
    }

    public static TheoryData<string> CustomWords()
    {
        var data = new TheoryData<string>();
        foreach (var (word, perDay) in DoseCalculator.FixedDosesPerDay.Where(w => w.Value is >= 1 and <= 4))
        {
            data.Add(word);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(WardWords))]
    public void Every_word_the_ward_reads_as_a_round_frequency_has_round_times(string word, DoseFrequency frequency)
    {
        var times = DoseSchedule.TimesOfDay(word);

        times.Count.ShouldBe(RoundDoses[frequency], word);
        DoseCalculator.DosesPerDay(frequency, null, null).ShouldBe(times.Count, word);
    }

    [Theory]
    [MemberData(nameof(CustomWords))]
    public void Every_custom_word_read_as_doses_a_day_has_as_many_round_times(string word)
    {
        var perDay = DoseCalculator.ParseCustomFrequency(word);

        perDay.ShouldNotBeNull(word);
        DoseSchedule.TimesOfDay(word).Count.ShouldBe((int)perDay.Value, word);
    }

    [Theory]
    [InlineData("twice a day", "BD")]
    [InlineData("Twice daily", "BD")]
    [InlineData("once a day", "OD")]
    [InlineData("Three times a day", "TDS")]
    [InlineData("thrice daily", "TDS")]
    [InlineData("four times a day", "QID")]
    [InlineData("three times daily", "TDS")]
    [InlineData("Four times daily", "QID")]
    public void A_frequency_in_words_is_scheduled_at_the_times_of_its_code(string words, string code) =>
        DoseSchedule.TimesOfDay(words).ShouldBe(DoseSchedule.TimesOfDay(code));
}
