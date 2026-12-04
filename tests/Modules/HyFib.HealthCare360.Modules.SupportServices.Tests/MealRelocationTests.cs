using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;

namespace HyFib.HealthCare360.Modules.SupportServices.Tests;

/// <summary>
/// Meals follow a transferred patient (SC-2): a meal still to be served goes to the ward and bed the patient moved to, as
/// the transfer happens (<see cref="MealPlanner.StillToServe"/>) and whenever the plan is regenerated
/// (<see cref="MealPlanner.Reconcile"/>). Before, meals stayed planned, listed and delivered at the old bed, now another
/// patient's, for about a day and a half.
/// </summary>
public sealed class MealRelocationTests
{
    private static readonly DateOnly Today = new(2026, 12, 2);
    private static readonly Guid OldWard = Guid.NewGuid();
    private static readonly Guid NewWard = Guid.NewGuid();
    private static readonly Guid Order = Guid.NewGuid();
    private static readonly Guid Admission = Guid.NewGuid();

    private static DateTimeOffset At(int hour, int minute = 0, int days = 0) => IndiaClock.AtLocal(Today.AddDays(days), new TimeOnly(hour, minute));

    private static DietForPlanning Diet(Guid? ward, string? bed) =>
        new(Order, Admission, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "NORMAL", "Normal", false, MealSlots.Standard, FoodPreference.Vegetarian,
            [], "Peanuts", null, ward, bed);

    private static PlannedMealSnapshot Meal(MealSlot slot, MealDeliveryStatus status = MealDeliveryStatus.Planned, int days = 0) =>
        new(Guid.NewGuid(), Order, Admission, Today.AddDays(days), slot, status, OldWard, "GWM-03");

    [Fact]
    public void Regenerating_the_plan_takes_the_meals_still_to_come_to_the_new_bed()
    {
        var breakfast = Meal(MealSlot.Breakfast, MealDeliveryStatus.Delivered);
        var lunch = Meal(MealSlot.Lunch);
        var evening = Meal(MealSlot.Evening);
        var dinner = Meal(MealSlot.Dinner);

        var changes = MealPlanner.Reconcile(Today, [Diet(NewWard, "ICU-02")], [breakfast, lunch, evening, dinner], At(14));

        changes.ToMove.ShouldBe([new MealMove(evening.Id, NewWard, "ICU-02"), new MealMove(dinner.Id, NewWard, "ICU-02")], ignoreOrder: true);
        changes.ToAdd.ShouldBeEmpty();
        changes.ToCancel.ShouldBeEmpty();
    }

    [Fact]
    public void A_new_bed_in_the_same_ward_moves_the_meals_too()
    {
        var dinner = Meal(MealSlot.Dinner);

        MealPlanner.Reconcile(Today, [Diet(OldWard, "GWM-09")], [dinner], At(14)).ToMove.ShouldBe([new MealMove(dinner.Id, OldWard, "GWM-09")]);
    }

    [Fact]
    public void Meals_already_where_the_patient_lies_or_with_no_bed_known_stay()
    {
        var dinner = Meal(MealSlot.Dinner);

        MealPlanner.Reconcile(Today, [Diet(OldWard, "GWM-03")], [dinner], At(14)).ToMove.ShouldBeEmpty();
        MealPlanner.Reconcile(Today, [Diet(null, null)], [dinner], At(14)).ToMove.ShouldBeEmpty();
    }

    [Fact]
    public void A_transfer_takes_along_the_meals_served_after_it_today_and_tomorrow()
    {
        var lunch = Meal(MealSlot.Lunch);
        var dinner = Meal(MealSlot.Dinner);
        var tomorrowsBreakfast = Meal(MealSlot.Breakfast, days: 1);
        var servedEvening = Meal(MealSlot.Evening, MealDeliveryStatus.Delivered);
        var cancelledDinner = Meal(MealSlot.Dinner, MealDeliveryStatus.Cancelled);

        var moving = MealPlanner.StillToServe([lunch, dinner, tomorrowsBreakfast, servedEvening, cancelledDinner], At(15, 10));

        moving.ShouldBe([dinner.Id, tomorrowsBreakfast.Id], ignoreOrder: true);
    }

    [Fact]
    public void A_back_dated_transfer_takes_along_a_meal_not_yet_marked_served_after_it()
    {
        var lunch = Meal(MealSlot.Lunch);

        MealPlanner.StillToServe([lunch], At(12, 30)).ShouldBe([lunch.Id], "the patient was in the new bed at lunch");
    }

    [Fact]
    public void Only_a_meal_still_planned_changes_its_bed()
    {
        var planned = new PlannedMeal { Status = MealDeliveryStatus.Planned, WardId = OldWard, BedLabel = "GWM-03" };
        var delivered = new PlannedMeal { Status = MealDeliveryStatus.Delivered, WardId = OldWard, BedLabel = "GWM-03" };

        planned.MoveTo(NewWard, "ICU-02");
        delivered.MoveTo(NewWard, "ICU-02");

        (planned.WardId, planned.BedLabel).ShouldBe((NewWard, "ICU-02"));
        (delivered.WardId, delivered.BedLabel).ShouldBe((OldWard, "GWM-03"), "a served meal stays where it was served");
    }
}
