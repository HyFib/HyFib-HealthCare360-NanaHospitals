using HyFib.HealthCare360.Tests;
using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>
/// A medicine ordered only when required (SOS, PRN) is given no sooner than its order's least time between doses, and no more
/// often in 24 hours than its order allows (MAR-1, review of 2 December 2026). An order given less often than daily keeps its
/// interval exactly (medication-safety-3, review of 4 December 2026; SRS revision 2.4). An order without limits, a scheduled
/// one and a dose with no order are not judged here.
/// </summary>
public sealed class PrnLimitsTests
{
    private static readonly DateTimeOffset Morning = IndiaClock.AtLocal(new DateOnly(2026, 12, 2), new TimeOnly(8, 0));

    private static MedicationOrder Sos(decimal? hours = 6m, int? max = 4) =>
        new() { DrugName = "Paracetamol 650 mg Tablet", Dose = "650 mg", Frequency = "SOS", MinIntervalHours = hours, MaxDosesPer24Hours = max };

    private static MedicationOrder Every(string frequency) =>
        new() { DrugName = "Methotrexate 7.5 mg Tablet", Dose = "7.5 mg", Frequency = frequency };

    /// <summary>A time in December 2026 in India.</summary>
    private static DateTimeOffset On(int day, int hour, int minute = 0) => IndiaClock.AtLocal(new DateOnly(2026, 12, day), new TimeOnly(hour, minute));

    // ------------------------------------------------------------------ an order given less often than daily
    // Its frequency names an interval the ward round does not schedule, so every dose of it is charted as an extra one, and those
    // had no limit: weekly methotrexate could be charted every day (medication-safety-3). The interval is kept exactly: in hours,
    // to the minute; in days, weeks or months, as so many doses on any so many days running in India, so a dose is due on its
    // day, not to the hour.

    [Fact]
    public void A_second_dose_of_a_weekly_order_a_day_later_is_refused_and_says_the_day_the_next_may_go()
    {
        var refused = PrnLimits.Refusal(Every("Weekly"), [Morning], Morning.AddDays(1));

        refused!.Code.ShouldBe(PrnLimits.LongIntervalCode);
        refused.Message.ShouldContain("Weekly");
        refused.Message.ShouldContain("at most 1 dose on any 7 days running");
        refused.Message.ShouldContain("02-12-2026 08:00");
        refused.Message.ShouldContain("from 09-12-2026");
        refused.Message.ShouldContain("ask the doctor to change the order");
    }

    [Fact]
    public void Next_weeks_dose_is_due_on_its_day_not_to_the_hour()
    {
        // Wednesday's dose a little earlier in the day than last Wednesday's goes, and so does 9 am after last week's 9 pm.
        PrnLimits.Refusal(Every("Weekly"), [Morning], Morning.AddDays(7).AddHours(-3)).ShouldBeNull();
        PrnLimits.Refusal(Every("Weekly"), [On(2, 21)], On(9, 9)).ShouldBeNull();

        // Tuesday is the day before its day, however many hours have gone by.
        PrnLimits.Refusal(Every("Weekly"), [Morning], Morning.AddDays(6))!.Code.ShouldBe(PrnLimits.LongIntervalCode);
        PrnLimits.Refusal(Every("Weekly"), [On(2, 0, 5)], On(8, 23, 55))!.Code.ShouldBe(PrnLimits.LongIntervalCode);
    }

    [Fact]
    public void The_days_are_counted_in_India()
    {
        // 23:30 in India on the 2nd is 18:00 UTC on the 2nd; 00:30 on the 9th is 19:00 UTC on the 8th: six days apart in UTC.
        PrnLimits.Refusal(Every("Weekly"), [On(2, 23, 30)], On(9, 0, 30)).ShouldBeNull();
        PrnLimits.Refusal(Every("Weekly"), [On(2, 23, 30)], On(8, 23, 59))!.Code.ShouldBe(PrnLimits.LongIntervalCode);
    }

    [Fact]
    public void A_weekly_dose_recorded_late_before_one_already_given_is_refused()
    {
        PrnLimits.Refusal(Every("Weekly"), [Morning.AddDays(3)], Morning)!.Code.ShouldBe(PrnLimits.LongIntervalCode);

        PrnLimits.Refusal(Every("Weekly"), [On(9, 8)], On(5, 8))!.Message.ShouldContain("With this dose on 05-12-2026, 2 would be given");
        PrnLimits.Refusal(Every("Weekly"), [On(9, 8)], On(2, 8)).ShouldBeNull("the 2nd is seven days before the 9th");
    }

    [Fact]
    public void An_alternate_day_order_goes_every_other_day()
    {
        PrnLimits.Refusal(Every("Alternate days"), [Morning], Morning.AddHours(24))!.Code.ShouldBe(PrnLimits.LongIntervalCode);

        // 36 hours on is the next day, not the one after it.
        PrnLimits.Refusal(Every("Alternate days"), [Morning], Morning.AddHours(36))!.Message.ShouldContain("from 04-12-2026");
        PrnLimits.Refusal(Every("Alternate days"), [Morning], On(4, 6)).ShouldBeNull();
    }

    [Fact]
    public void A_twice_weekly_order_has_at_most_two_doses_on_any_seven_days()
    {
        // Monday the 7th and Thursday the 10th: a third on Saturday the 12th is refused; the next may go on Monday the 14th.
        DateTimeOffset[] given = [On(7, 9), On(10, 9)];

        var refused = PrnLimits.Refusal(Every("twice weekly"), given, On(12, 9));

        refused!.Code.ShouldBe(PrnLimits.LongIntervalCode);
        refused.Message.ShouldContain("at most 2 doses on any 7 days running");
        refused.Message.ShouldContain("from 14-12-2026");
        PrnLimits.Refusal(Every("twice weekly"), given, On(14, 8)).ShouldBeNull();
    }

    [Fact]
    public void An_interval_in_hours_is_kept_to_the_minute()
    {
        var refused = PrnLimits.Refusal(Every("Q48H"), [Morning], Morning.AddHours(47));

        refused!.Code.ShouldBe(PrnLimits.LongIntervalCode);
        refused.Message.ShouldContain("at least 48 hours go between its doses");
        refused.Message.ShouldContain("from 04-12-2026 08:00");
        PrnLimits.Refusal(Every("Q48H"), [Morning], Morning.AddHours(48).AddMinutes(-1))!.Code.ShouldBe(PrnLimits.LongIntervalCode);
        PrnLimits.Refusal(Every("Q48H"), [Morning], Morning.AddHours(48)).ShouldBeNull();
    }

    [Theory]
    [InlineData("Weekly", 7 + 1)]
    [InlineData("Alternate days", 2 + 1)]
    [InlineData("Monthly", 28 + 1)]
    public void The_doses_that_judge_one_of_an_interval_in_days_are_those_of_its_days_and_one_more_either_side(string frequency, int days) =>
        PrnLimits.Reach(Every(frequency)).ShouldBe(TimeSpan.FromDays(days), "a day in India starts and ends at a different hour in UTC");

    [Fact]
    public void The_doses_that_judge_one_of_an_interval_in_hours_are_those_within_it() =>
        PrnLimits.Reach(Every("Q72H")).ShouldBe(TimeSpan.FromHours(72));

    [Theory]
    [InlineData("Weekly")]
    [InlineData("Q72H")]
    [InlineData("twice weekly")]
    [InlineData("Monthly")]
    public void An_order_with_an_interval_is_judged_here(string frequency) =>
        PrnLimits.Applies(Every(frequency)).ShouldBeTrue();

    [Theory]
    [InlineData("OD")]
    [InlineData("BD")]
    [InlineData("As directed")]
    public void An_extra_dose_of_a_daily_or_directed_order_is_not_judged_here(string frequency)
    {
        PrnLimits.Applies(Every(frequency)).ShouldBeFalse();
        PrnLimits.Refusal(Every(frequency), [Morning], Morning.AddHours(1)).ShouldBeNull();
    }

    [Fact]
    public void A_dose_sooner_than_the_least_time_between_doses_is_refused_and_says_when_the_next_may_go()
    {
        var refused = PrnLimits.Refusal(Sos(), [Morning], Morning.AddHours(4));

        refused!.Code.ShouldBe(PrnLimits.TooSoonCode);
        refused.Message.ShouldContain("08:00");
        refused.Message.ShouldContain("6 hours");
        refused.Message.ShouldContain("14:00");
    }

    [Fact]
    public void A_dose_once_the_least_time_has_passed_is_given() =>
        PrnLimits.Refusal(Sos(), [Morning], Morning.AddHours(6)).ShouldBeNull();

    [Fact]
    public void A_dose_recorded_late_between_two_others_keeps_the_interval_both_ways() =>
        PrnLimits.Refusal(Sos(), [Morning, Morning.AddHours(8)], Morning.AddHours(5))!.Code.ShouldBe(PrnLimits.TooSoonCode);

    [Fact]
    public void A_dose_beyond_the_most_in_24_hours_is_refused_and_says_when_the_next_may_go()
    {
        // Four-hourly at the least, four doses in 24 hours at the most: 07:00 is five hours after the 02:00 dose, but the fifth.
        DateTimeOffset[] given = [Morning, Morning.AddHours(6), Morning.AddHours(12), Morning.AddHours(18)];

        var refused = PrnLimits.Refusal(Sos(hours: 4), given, Morning.AddHours(23));

        refused!.Code.ShouldBe(PrnLimits.DailyMaximumCode);
        refused.Message.ShouldContain("4 doses in 24 hours");
        refused.Message.ShouldContain("08:00", Case.Sensitive, "the first of them drops out of the 24 hours at 08:00 the next morning");
        PrnLimits.Refusal(Sos(hours: 4), given, Morning.AddHours(24)).ShouldBeNull("the 08:00 dose is more than 24 hours before");
    }

    [Fact]
    public void A_dose_recorded_late_that_would_put_a_later_24_hours_over_the_most_is_refused()
    {
        DateTimeOffset[] given = [Morning.AddHours(6), Morning.AddHours(12), Morning.AddHours(18), Morning.AddHours(24)];

        PrnLimits.Refusal(Sos(hours: null), given, Morning.AddHours(2))!.Code.ShouldBe(PrnLimits.DailyMaximumCode);
    }

    [Theory]
    [InlineData("TDS")]
    [InlineData("STAT")]
    [InlineData("As directed")]
    public void An_order_that_is_not_given_when_required_is_not_judged(string frequency)
    {
        var order = Sos();
        order.Frequency = frequency;

        PrnLimits.Refusal(order, [Morning], Morning.AddMinutes(30)).ShouldBeNull();
    }

    [Fact]
    public void An_order_without_limits_is_not_judged() =>
        PrnLimits.Refusal(Sos(hours: null, max: null), [Morning, Morning.AddMinutes(10)], Morning.AddMinutes(20)).ShouldBeNull();

    [Fact]
    public void A_dose_two_days_apart_is_kept_two_days_apart() =>
        PrnLimits.Refusal(Sos(hours: 48, max: null), [Morning], Morning.AddHours(30))!.Code.ShouldBe(PrnLimits.TooSoonCode);

    [Theory]
    [InlineData(6, 24)]
    [InlineData(24, 24)]
    [InlineData(48, 48)]
    [InlineData(72, 72)]
    public void The_doses_that_judge_one_are_those_of_24_hours_or_of_the_least_time_either_side(double hours, double reach) =>
        PrnLimits.Reach(Sos(hours: ExactDecimal.From(hours))).ShouldBe(TimeSpan.FromHours(reach), "the chart reads the doses given this far either side");

    [Theory]
    [InlineData(4, 6)]
    [InlineData(5, 5)]
    [InlineData(7, 4)]
    [InlineData(0.5, 48)]
    public void The_most_doses_in_24_hours_an_interval_allows(double hours, int doses) =>
        PrnLimits.MostIn24Hours(ExactDecimal.From(hours)).ShouldBe(doses);

    [Fact]
    public void Medication_safety_3_a_second_dose_of_a_weekly_order_a_day_later_is_refused()
    {
        var weekly = new MedicationOrder { DrugName = "Methotrexate 2.5 mg Tablet", Dose = "15 mg", Frequency = "Weekly" };

        PrnLimits.Refusal(weekly, [Morning], Morning.AddDays(1)).ShouldNotBeNull();
    }
}
