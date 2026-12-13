using HyFib.HealthCare360.SharedKernel;
using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>
/// An extra dose of an order the round schedules keeps to the order's count and spacing (review of 9 December 2026; SRS
/// revision 2.7): in any 24 hours that hold it, no more doses of the order given than it gives a day, round and extra doses
/// together, and none nearer another than the shortest gap between its round times, less the ward's grace period. The round's
/// own doses are not judged here, and neither is a STAT order. An order "as directed" with limits is kept to them as one given
/// when required is.
/// </summary>
public sealed class PrnLimitsRoundTests
{
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(30);

    private static MedicationOrder Order(string frequency, decimal? hours = null, int? max = null) =>
        new() { DrugName = "Ceftriaxone 1 g Injection", Dose = "1 g", Frequency = frequency, MinIntervalHours = hours, MaxDosesPer24Hours = max };

    /// <summary>A time in December 2026 in India.</summary>
    private static DateTimeOffset On(int day, int hour, int minute = 0) => IndiaClock.AtLocal(new DateOnly(2026, 12, day), new TimeOnly(hour, minute));

    private static Error? Extra(MedicationOrder order, IReadOnlyCollection<DateTimeOffset> given, DateTimeOffset at) =>
        PrnLimits.Refusal(order, given, at, extraDose: true, Grace);

    [Theory]
    [InlineData("OD", 1, 24)]
    [InlineData("BD", 2, 12)]
    [InlineData("TDS", 3, 6)]
    [InlineData("QID", 4, 4)]
    [InlineData("HS", 1, 24)]
    [InlineData("Q6H", 4, 6)]
    [InlineData("Q8H", 3, 8)]
    [InlineData("Q12H", 2, 12)]
    [InlineData("Twice a day", 2, 12)]
    [InlineData("three times a day", 3, 6)]
    public void A_round_orders_doses_a_day_and_shortest_gap_come_from_its_round_times(string frequency, int perDay, int gapHours)
    {
        PrnLimits.RoundDosesPerDay(Order(frequency)).ShouldBe(perDay);
        PrnLimits.ShortestRoundGap(PrnLimits.Rounds(Order(frequency))).ShouldBe(TimeSpan.FromHours(gapHours));
    }

    [Fact]
    public void A_round_order_judges_an_extra_dose_and_not_its_own_round_dose()
    {
        PrnLimits.Applies(Order("BD"), extraDose: true).ShouldBeTrue();
        PrnLimits.Applies(Order("BD")).ShouldBeFalse("a dose on the round keeps to the grace period alone");
        PrnLimits.Applies(Order("Twice daily"), extraDose: true).ShouldBeTrue("a frequency in words has round times");
    }

    [Theory]
    [InlineData("STAT")]
    [InlineData("As directed")]
    [InlineData("SOS")]
    public void An_order_the_round_does_not_schedule_is_not_judged_by_its_round(string frequency) =>
        PrnLimits.Applies(Order(frequency), extraDose: true).ShouldBeFalse();

    [Fact]
    public void An_extra_dose_too_near_a_dose_given_is_refused_and_says_when_the_next_may_go()
    {
        // BD goes at 9 and 21: its round times are 12 hours apart, and 11 hours 30 minutes with the grace period.
        var refused = Extra(Order("BD"), [On(2, 9)], On(2, 10));

        refused!.Code.ShouldBe(PrnLimits.ExtraTooSoonCode);
        refused.Message.ShouldContain("at least 11 hours 30 minutes");
        refused.Message.ShouldContain("last given at 02-12-2026 09:00");
        refused.Message.ShouldContain("from 02-12-2026 20:30");
        refused.Message.ShouldContain("the doctor's change to the order");
    }

    [Fact]
    public void An_extra_dose_the_right_distance_from_the_doses_given_goes()
    {
        Extra(Order("BD"), [On(2, 9)], On(2, 21)).ShouldBeNull();
        Extra(Order("BD"), [On(2, 9)], On(2, 20, 30)).ShouldBeNull("12 hours less the 30 minutes of grace");
        Extra(Order("BD"), [On(2, 9)], On(2, 20, 29))!.Code.ShouldBe(PrnLimits.ExtraTooSoonCode);
        Extra(Order("BD"), [], On(2, 15)).ShouldBeNull("nothing given yet");
    }

    [Fact]
    public void The_spacing_is_kept_after_a_dose_given_and_the_gap_across_midnight_counts()
    {
        // QID goes at 6, 12, 18 and 22: the shortest gap is 4 hours (18 to 22); 22 to 6 the next morning is 8.
        Extra(Order("QID"), [On(2, 22)], On(3, 1))!.Code.ShouldBe(PrnLimits.ExtraTooSoonCode);
        Extra(Order("QID"), [On(2, 22)], On(3, 2)).ShouldBeNull("4 hours, less 30 minutes of grace, across midnight");
    }

    [Fact]
    public void A_dose_written_up_late_is_kept_apart_from_the_doses_given_after_it()
    {
        // The 9 o'clock dose of a BD order written up from paper, with the 10 o'clock dose already charted.
        var refused = Extra(Order("BD"), [On(2, 10)], On(2, 9));

        refused!.Code.ShouldBe(PrnLimits.ExtraTooSoonCode);
        refused.Message.ShouldContain("It was given at 02-12-2026 10:00, too near 02-12-2026 09:00");
        Extra(Order("BD"), [On(2, 21)], On(2, 9)).ShouldBeNull("12 hours before the dose given");
    }

    [Fact]
    public void An_extra_dose_that_would_make_more_doses_in_24_hours_than_the_order_gives_a_day_is_refused()
    {
        // OD, given at 9 am: a second dose 23 hours 40 minutes later is spaced as an extra dose may be (24 hours less 30
        // minutes), but 9 am and 8:40 am the next day are two doses in 24 hours.
        var refused = Extra(Order("OD"), [On(2, 9)], On(3, 8, 40));

        refused!.Code.ShouldBe(PrnLimits.ExtraDailyMaximumCode);
        refused.Message.ShouldContain("at most 1 dose in 24 hours, the round's doses and extra ones together");
        refused.Message.ShouldContain("from 03-12-2026 09:00");
        refused.Message.ShouldContain("the doctor's change to the order");
    }

    [Fact]
    public void Round_doses_and_extra_doses_count_together_in_the_day()
    {
        // TDS: three doses a day. Two on the round, one extra a long way from both, and a fourth is the day's fourth.
        var given = new[] { On(2, 8), On(2, 14), On(2, 20) };

        Extra(Order("TDS"), given, On(3, 1, 30))!.Code.ShouldBe(PrnLimits.ExtraDailyMaximumCode);
        Extra(Order("TDS"), given, On(3, 8)).ShouldBeNull("a day after the first, the day has room again");
        Extra(Order("TDS"), [On(2, 8), On(2, 14)], On(2, 20)).ShouldBeNull("the third dose of the day");
    }

    [Fact]
    public void A_dose_written_up_late_is_counted_in_the_24_hours_that_hold_it()
    {
        // BD, with the 9 pm dose of the 2nd and the 9 am dose of the 3rd given: a dose of 9 pm on the 2nd... is the one already given.
        Extra(Order("BD"), [On(2, 9), On(2, 21)], On(3, 8, 30))!.Code.ShouldBe(PrnLimits.ExtraDailyMaximumCode);
        Extra(Order("BD"), [On(2, 9), On(2, 21)], On(3, 9)).ShouldBeNull("24 hours after the first");
    }

    [Fact]
    public void A_ward_with_no_grace_period_keeps_the_whole_gap()
    {
        PrnLimits.Refusal(Order("BD"), [On(2, 9)], On(2, 20, 59), extraDose: true)!.Code.ShouldBe(PrnLimits.ExtraTooSoonCode);
        PrnLimits.Refusal(Order("BD"), [On(2, 9)], On(2, 21), extraDose: true).ShouldBeNull();
    }

    // ------------------------------------------------------------------ "as directed", with limits

    [Fact]
    public void An_order_as_directed_with_limits_is_kept_to_them_as_one_given_when_required_is()
    {
        var directed = Order("As directed", hours: 6m, max: 3);

        PrnLimits.Applies(directed).ShouldBeTrue();
        PrnLimits.Refusal(directed, [On(2, 9)], On(2, 12))!.Code.ShouldBe(PrnLimits.TooSoonCode);
        PrnLimits.Refusal(directed, [On(2, 9)], On(2, 15)).ShouldBeNull();
        PrnLimits.Refusal(directed, [On(2, 1), On(2, 7), On(2, 13)], On(2, 19))!.Code.ShouldBe(PrnLimits.DailyMaximumCode);
    }

    [Fact]
    public void An_order_as_directed_with_one_limit_is_kept_to_that_one()
    {
        PrnLimits.Refusal(Order("as directed", max: 2), [On(2, 9), On(2, 10)], On(2, 11))!.Code.ShouldBe(PrnLimits.DailyMaximumCode);
        PrnLimits.Refusal(Order("As directed", hours: 4m), [On(2, 9)], On(2, 10))!.Code.ShouldBe(PrnLimits.TooSoonCode);
    }

    [Fact]
    public void An_order_as_directed_charted_before_limits_were_asked_for_is_not_judged() =>
        PrnLimits.Applies(Order("As directed"), extraDose: true).ShouldBeFalse();
}
