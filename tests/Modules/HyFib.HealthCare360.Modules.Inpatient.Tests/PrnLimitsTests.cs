using HyFib.HealthCare360.Tests;
using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>
/// A medicine ordered only when required (SOS, PRN) is given no sooner than its order's least time between doses, and no more
/// often in 24 hours than its order allows (MAR-1, review of 2 December 2026). An order without limits, a scheduled one and a
/// dose with no order are not judged here.
/// </summary>
public sealed class PrnLimitsTests
{
    private static readonly DateTimeOffset Morning = IndiaClock.AtLocal(new DateOnly(2026, 12, 2), new TimeOnly(8, 0));

    private static MedicationOrder Sos(decimal? hours = 6m, int? max = 4) =>
        new() { DrugName = "Paracetamol 650 mg Tablet", Dose = "650 mg", Frequency = "SOS", MinIntervalHours = hours, MaxDosesPer24Hours = max };

    private static MedicationOrder Every(string frequency) =>
        new() { DrugName = "Methotrexate 7.5 mg Tablet", Dose = "7.5 mg", Frequency = frequency };

    [Theory]
    [InlineData("Weekly", 168)]
    [InlineData("once a week", 168)]
    [InlineData("Alternate days", 48)]
    [InlineData("QOD", 48)]
    [InlineData("Q48H", 48)]
    [InlineData("q72h", 72)]
    [InlineData("Q3D", 72)]
    public void A_frequency_longer_than_a_day_has_its_interval(string frequency, int hours) =>
        DoseSchedule.LongIntervalHours(frequency).ShouldBe(hours);

    [Theory]
    [InlineData("OD")]
    [InlineData("Q24H")]
    [InlineData("Q6H")]
    [InlineData("As directed")]
    [InlineData("SOS")]
    [InlineData("STAT")]
    public void A_daily_or_shorter_or_unscheduled_frequency_has_none(string frequency) =>
        DoseSchedule.LongIntervalHours(frequency).ShouldBeNull();

    [Fact]
    public void A_second_dose_of_a_weekly_order_a_day_later_is_refused_and_says_when_the_next_may_go()
    {
        // Weekly methotrexate charted daily is a fatal error: an order given less often than daily has no schedule, so every dose
        // of it is an extra one, and those had no limit (medication-safety-3).
        var refused = PrnLimits.Refusal(Every("Weekly"), [Morning], Morning.AddDays(1));

        refused!.Code.ShouldBe(PrnLimits.LongIntervalCode);
        refused.Message.ShouldContain("Weekly");
        refused.Message.ShouldContain("02-12-2026 08:00");
        refused.Message.ShouldContain("08-12-2026 08:00");
    }

    [Fact]
    public void Next_weeks_dose_may_go_a_little_earlier_in_the_day()
    {
        PrnLimits.Refusal(Every("Weekly"), [Morning], Morning.AddDays(7).AddHours(-3)).ShouldBeNull();
        PrnLimits.Refusal(Every("Weekly"), [Morning], Morning.AddDays(6)).ShouldBeNull();
        PrnLimits.Refusal(Every("Weekly"), [Morning], Morning.AddDays(6).AddMinutes(-1))!.Code.ShouldBe(PrnLimits.LongIntervalCode);
    }

    [Fact]
    public void A_weekly_dose_recorded_late_before_one_already_given_is_refused() =>
        PrnLimits.Refusal(Every("Weekly"), [Morning.AddDays(3)], Morning)!.Code.ShouldBe(PrnLimits.LongIntervalCode);

    [Fact]
    public void An_alternate_day_order_keeps_three_quarters_of_its_interval()
    {
        PrnLimits.Refusal(Every("Alternate days"), [Morning], Morning.AddHours(24))!.Code.ShouldBe(PrnLimits.LongIntervalCode);
        PrnLimits.Refusal(Every("Alternate days"), [Morning], Morning.AddHours(36)).ShouldBeNull();
        PrnLimits.Reach(Every("Weekly")).ShouldBe(TimeSpan.FromDays(6));
    }

    [Theory]
    [InlineData("OD")]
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
