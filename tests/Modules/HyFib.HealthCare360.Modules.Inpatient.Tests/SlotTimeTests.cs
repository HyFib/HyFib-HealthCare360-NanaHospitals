using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>
/// A dose of a slot the chart made, of any medicine, is not charted as given more than the ward's grace period before the slot,
/// or before its order was written (review medication-safety-6; SRS revision 2.5): an 8 pm dose charted as given at 7:50 am was
/// the defect. A dose given early in a round is charted with its true time inside the grace period, and late as late as it
/// was given. An extra dose, and a dose held, refused or missed, are not bounded this way.
/// </summary>
public sealed class SlotTimeTests
{
    /// <summary>The 8 pm round on Wednesday 2 December 2026, in India.</summary>
    private static readonly DateTimeOffset Evening = At(2, 20, 0);

    /// <summary>The ward's grace period when the hospital sets none (<c>inpatient.marGraceMinutes</c>).</summary>
    private static readonly TimeSpan Grace = MarRules.DefaultGrace;

    private static DateTimeOffset At(int day, int hour, int minute) => IndiaClock.AtLocal(new DateOnly(2026, 12, day), new TimeOnly(hour, minute));

    private static MedicationAdministration Slot(DateTimeOffset scheduledAt, bool extra = false) =>
        new() { DrugName = "Paracetamol 650 mg Tablet", Dose = "1 tab", Route = "Oral", ScheduledAt = scheduledAt, Status = MarStatus.Due, IsAdHoc = extra };

    private static MarOutcome Given(DateTimeOffset? at = null) => new(MarStatus.Given, at, null, null, null, null);

    [Fact]
    public void The_evening_dose_is_not_charted_as_given_in_the_morning_and_the_nurse_is_told_when_it_is_due()
    {
        var dose = Slot(Evening);

        var refused = dose.Record(Given(), Guid.NewGuid(), "Sr. Anitha", requiresWitness: false, At(2, 7, 50), Grace);

        refused.Error!.Code.ShouldBe("mar.too_early");
        refused.Error.Message.ShouldBe(
            "This dose is due at 02-12-2026 20:00: it can be charted as given from 02-12-2026 19:30. If the patient needs it sooner, ask the doctor.");
        (dose.Status, dose.AdministeredAt, dose.RecordedAt).ShouldBe((MarStatus.Due, null, null), "nothing is charted");
    }

    [Theory]
    [InlineData(30, true)]
    [InlineData(31, false)]
    [InlineData(45, false)]
    [InlineData(5, true)]
    [InlineData(0, true)]
    [InlineData(-180, true)]
    public void A_dose_is_charted_as_given_from_the_default_grace_period_before_its_slot_and_any_time_after(int minutesEarly, bool charted)
    {
        var dose = Slot(Evening);
        var given = Evening.AddMinutes(-minutesEarly);

        var recorded = dose.Record(Given(given), null, null, requiresWitness: false, Evening.AddHours(4), Grace);

        recorded.IsSuccess.ShouldBe(charted);
        dose.AdministeredAt.ShouldBe(charted ? given : (DateTimeOffset?)null);
    }

    [Fact]
    public void A_dose_charted_by_the_clock_is_judged_at_the_time_it_is_charted()
    {
        Slot(Evening).Record(Given(), null, null, false, Evening.AddMinutes(-31), Grace).Error!.Code.ShouldBe("mar.too_early");

        var dose = Slot(Evening);
        dose.Record(Given(), null, null, false, Evening.AddMinutes(-30), Grace).IsSuccess.ShouldBeTrue();
        dose.AdministeredAt.ShouldBe(Evening.AddMinutes(-30));
    }

    [Fact]
    public void A_ward_with_a_longer_grace_period_charts_a_dose_that_much_earlier()
    {
        var twoHours = TimeSpan.FromHours(2);

        Slot(Evening).Record(Given(), null, null, false, Evening.AddMinutes(-120), twoHours).IsSuccess.ShouldBeTrue();

        var refused = Slot(Evening).Record(Given(), null, null, false, Evening.AddMinutes(-121), twoHours);
        refused.Error!.Code.ShouldBe("mar.too_early");
        refused.Error.Message.ShouldContain("it can be charted as given from 02-12-2026 18:00");
    }

    [Fact]
    public void A_dose_is_not_charted_as_given_before_its_order_was_written_even_inside_the_grace_period()
    {
        var ordered = Evening.AddMinutes(-10);

        var refused = Slot(Evening).Record(Given(Evening.AddMinutes(-20)), null, null, false, Evening, Grace, ordered);

        refused.Error!.Fields!.Keys.Single().ShouldBe("administeredAt");
        refused.Error.Message.ShouldBe("The dose cannot be given before it was ordered.");
        Slot(Evening).Record(Given(ordered), null, null, false, Evening, Grace, ordered).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void An_extra_dose_or_one_back_entered_from_paper_is_not_bounded_by_a_slot()
    {
        // Put on the chart for this evening and given in the morning: an extra dose is recorded at the time the nurse gives.
        var extra = Slot(Evening, extra: true);
        extra.Record(Given(), null, null, false, At(2, 7, 50), Grace).IsSuccess.ShouldBeTrue();
        extra.AdministeredAt.ShouldBe(At(2, 7, 50));

        // Given on paper during a downtime, before the order was entered afterwards: recorded with the paper's time.
        var paper = At(2, 6, 0);
        var backEntered = Slot(paper, extra: true);
        backEntered.Record(Given(paper), null, null, false, At(2, 9, 0), Grace, orderedAt: At(2, 8, 30)).IsSuccess.ShouldBeTrue();
        backEntered.AdministeredAt.ShouldBe(paper);
    }

    [Theory]
    [InlineData(MarStatus.Held)]
    [InlineData(MarStatus.Refused)]
    [InlineData(MarStatus.Missed)]
    public void A_dose_held_refused_or_missed_is_recorded_whenever_the_nurse_records_it(MarStatus outcome)
    {
        var dose = Slot(Evening);

        dose.Record(new MarOutcome(outcome, null, "Nil by mouth for surgery tonight", null, null, null), null, null, false, At(2, 7, 50), Grace)
            .IsSuccess.ShouldBeTrue();
        dose.Status.ShouldBe(outcome);
    }
}
