using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>
/// How an order's frequency names an interval the ward round does not schedule, as doctors write it (review
/// medication-safety-3; SRS revision 2.4): every so many hours beyond a day, or so many doses on so many days running. An
/// order with one keeps its doses to it (<see cref="PrnLimits"/>, judged in <c>PrnLimitsTests</c>); weekly methotrexate charted
/// every day was the defect.
/// </summary>
public sealed class DoseIntervalTests
{
    [Theory]
    [InlineData("Weekly", 1, 7)]
    [InlineData("once a week", 1, 7)]
    [InlineData("Once weekly", 1, 7)]
    [InlineData("every week", 1, 7)]
    [InlineData("QW", 1, 7)]
    [InlineData("Q1W", 1, 7)]
    [InlineData("every 7 days", 1, 7)]
    [InlineData("once in 7 days", 1, 7)]
    [InlineData("Every Monday", 1, 7)]
    [InlineData("Mondays", 1, 7)]
    [InlineData("weekly on Monday", 1, 7)]
    [InlineData("Once a week (Sunday)", 1, 7)]
    [InlineData("Alternate days", 1, 2)]
    [InlineData("alternate day", 1, 2)]
    [InlineData("Alternative days", 1, 2)]
    [InlineData("on alternate days", 1, 2)]
    [InlineData("every other day", 1, 2)]
    [InlineData("EOD", 1, 2)]
    [InlineData("QOD", 1, 2)]
    [InlineData("Q2D", 1, 2)]
    [InlineData("every 2 days", 1, 2)]
    [InlineData("every second day", 1, 2)]
    [InlineData("once in 2 days", 1, 2)]
    [InlineData("every 3 days", 1, 3)]
    [InlineData("Q3D", 1, 3)]
    [InlineData("every third day", 1, 3)]
    [InlineData("twice weekly", 2, 7)]
    [InlineData("twice a week", 2, 7)]
    [InlineData("2 times a week", 2, 7)]
    [InlineData("Mon, Thu", 2, 7)]
    [InlineData("Mon & Thu", 2, 7)]
    [InlineData("Mondays and Thursdays", 2, 7)]
    [InlineData("thrice weekly", 3, 7)]
    [InlineData("three times a week", 3, 7)]
    [InlineData("Mon/Wed/Fri", 3, 7)]
    [InlineData("fortnightly", 1, 14)]
    [InlineData("every 2 weeks", 1, 14)]
    [InlineData("every other week", 1, 14)]
    [InlineData("Q2W", 1, 14)]
    [InlineData("Monthly", 1, 28)]
    [InlineData("once a month", 1, 28)]
    [InlineData("every month", 1, 28)]
    public void An_interval_in_days_weeks_or_months_is_read_as_so_many_doses_on_so_many_days_running(string frequency, int doses, int days) =>
        DoseInterval.Of(frequency).ShouldBe(DoseInterval.OnDays(doses, days), frequency);

    [Theory]
    [InlineData("Q48H", 48)]
    [InlineData("q 72 h", 72)]
    [InlineData("q72h", 72)]
    [InlineData("every 48 hours", 48)]
    [InlineData("36 hourly", 36)]
    [InlineData("once in 72 hours", 72)]
    public void An_interval_of_more_than_a_day_in_hours_is_read_as_hours(string frequency, int hours) =>
        DoseInterval.Of(frequency).ShouldBe(DoseInterval.EveryHours(hours), frequency);

    [Theory]
    [InlineData("OD")]
    [InlineData("BD")]
    [InlineData("Q24H")]
    [InlineData("Q6H")]
    [InlineData("1-0-1")]
    [InlineData("SOS")]
    [InlineData("PRN")]
    [InlineData("As directed")]
    [InlineData("STAT")]
    [InlineData("8 am and 4 pm")]
    [InlineData("daily for one week")]
    [InlineData("Q30M")]
    [InlineData("every 1 day")]
    [InlineData("Month")]
    [InlineData("")]
    [InlineData(null)]
    public void A_frequency_the_round_schedules_or_one_that_names_no_interval_beyond_a_day_has_none(string? frequency) =>
        DoseInterval.Of(frequency).ShouldBeNull(frequency);
}
