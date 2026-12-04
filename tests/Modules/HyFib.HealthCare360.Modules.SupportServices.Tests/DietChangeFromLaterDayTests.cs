using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;

namespace HyFib.HealthCare360.Modules.SupportServices.Tests;

/// <summary>
/// A diet changed from a later day (SC-1, "nil by mouth for surgery tomorrow"): the order in force stays in force until
/// the day before the new one starts, so the rest of today's meals are served as ordered, and the meal plan, which plans
/// the orders in force on a day, agrees. Before, the change closed the order at once and today's remaining meals were
/// cancelled, with nothing to plan them again.
/// </summary>
public sealed class DietChangeFromLaterDayTests
{
    private static readonly DateOnly Today = new(2026, 12, 2);
    private static readonly DateOnly Tomorrow = Today.AddDays(1);
    private static readonly DateTimeOffset Now = IndiaClock.AtLocal(Today, new TimeOnly(10, 0));
    private static readonly Guid Ward = Guid.NewGuid();
    private const string Bed = "GWM-07";

    private static DietOrder Active(DateOnly? start = null) =>
        new() { Status = DietOrderStatus.Active, StartDate = start ?? Today.AddDays(-3), MealSlots = MealSlots.Standard };

    [Fact]
    public void A_change_from_tomorrow_leaves_the_order_in_force_until_tonight()
    {
        var order = Active();

        order.Supersede(Tomorrow, Today, Now);

        order.Status.ShouldBe(DietOrderStatus.Active);
        order.EndDate.ShouldBe(Today);
        order.IsEffectiveOn(Today).ShouldBeTrue("the rest of today's meals are still served under it");
        order.IsEffectiveOn(Tomorrow).ShouldBeFalse("from tomorrow the new order is served");
        order.StopReason.ShouldBe("Superseded by a new diet order from 03-12-2026.");
    }

    [Fact]
    public void A_change_from_today_still_closes_the_order_at_once()
    {
        var order = Active();

        order.Supersede(Today, Today, Now);

        order.Status.ShouldBe(DietOrderStatus.Stopped);
        order.IsEffectiveOn(Today).ShouldBeFalse();
    }

    [Fact]
    public void The_order_is_closed_once_its_last_day_has_passed()
    {
        var order = Active();
        order.Supersede(Tomorrow, Today, Now);

        order.CloseIfEnded(Today, Now).ShouldBeFalse("its last day has not passed");
        order.Status.ShouldBe(DietOrderStatus.Active);

        var nextMorning = IndiaClock.AtLocal(Tomorrow, new TimeOnly(0, 30));
        order.CloseIfEnded(Tomorrow, nextMorning).ShouldBeTrue();

        order.Status.ShouldBe(DietOrderStatus.Stopped);
        order.EndDate.ShouldBe(Today);
        order.StoppedAt.ShouldBe(nextMorning);
        order.StopReason.ShouldBe("Superseded by a new diet order from 03-12-2026.");
    }

    [Fact]
    public void A_second_change_from_a_later_day_keeps_the_first_change()
    {
        var order = Active();
        order.Supersede(Tomorrow, Today, Now);

        order.Supersede(Today.AddDays(3), Today, Now);

        order.Status.ShouldBe(DietOrderStatus.Active);
        order.EndDate.ShouldBe(Today, "the order replaced from tomorrow is not served again on the days after");
        order.StopReason.ShouldBe("Superseded by a new diet order from 03-12-2026.");
    }

    [Fact]
    public void An_order_waiting_for_tomorrow_ends_the_day_before_a_change_from_a_day_after_it()
    {
        var waiting = Active(Tomorrow);

        waiting.Supersede(Today.AddDays(3), Today, Now);

        waiting.Status.ShouldBe(DietOrderStatus.Active);
        waiting.EndDate.ShouldBe(Today.AddDays(2));
        waiting.IsEffectiveOn(Tomorrow).ShouldBeTrue();
        waiting.IsEffectiveOn(Today.AddDays(3)).ShouldBeFalse();
    }

    [Fact]
    public void A_change_from_today_closes_the_order_replaced_from_tomorrow_at_once()
    {
        var order = Active();
        order.Supersede(Tomorrow, Today, Now);

        order.Supersede(Today, Today, Now);

        order.Status.ShouldBe(DietOrderStatus.Stopped);
        order.IsEffectiveOn(Today).ShouldBeFalse();
        order.EndDate.ShouldBe(Today.AddDays(-1));
    }

    [Fact]
    public void An_order_that_has_ended_cannot_be_stopped_again()
    {
        var order = Active();
        order.Supersede(Tomorrow, Today, Now);

        order.Stop(Guid.NewGuid(), "Discharged", Tomorrow, IndiaClock.AtLocal(Tomorrow, new TimeOnly(9, 0))).Error!.Code.ShouldBe("diet.not_active");
        order.Stop(Guid.NewGuid(), "Nil by mouth from now", Today, Now).IsSuccess.ShouldBeTrue("on its last day it is still in force");
        order.EndDate.ShouldBe(Today);
    }

    [Fact]
    public void A_discharge_after_the_change_does_not_complete_the_order_it_replaced()
    {
        var order = Active();
        order.Supersede(Tomorrow, Today, Now);

        order.CompleteOnDischarge(Today.AddDays(2), IndiaClock.AtLocal(Today.AddDays(2), new TimeOnly(11, 0)));

        order.Status.ShouldBe(DietOrderStatus.Stopped);
        order.EndDate.ShouldBe(Today);
        order.StopReason!.ShouldStartWith("Superseded");
    }

    [Fact]
    public void Today_s_remaining_meals_stay_and_tomorrow_s_are_the_new_diet_s()
    {
        var current = Active();
        var change = new DietOrder { Status = DietOrderStatus.Active, StartDate = Tomorrow, MealSlots = MealSlots.Standard };
        current.Supersede(Tomorrow, Today, Now);
        DietOrder[] orders = [current, change];
        PlannedMealSnapshot[] rest = [Meal(current, MealSlot.Lunch, Today), Meal(current, MealSlot.Evening, Today), Meal(current, MealSlot.Dinner, Today)];
        var tomorrowsBreakfast = Meal(current, MealSlot.Breakfast, Tomorrow);

        var today = MealPlanner.Reconcile(Today, Diets(orders, Today), rest, Now);
        var tomorrow = MealPlanner.Reconcile(Tomorrow, Diets(orders, Tomorrow), [tomorrowsBreakfast], Now);

        today.IsEmpty.ShouldBeTrue("lunch, the evening snack and dinner today are still the current diet's");
        tomorrow.ToCancel.ShouldBe([tomorrowsBreakfast.Id]);
        tomorrow.ToAdd.ShouldAllBe(a => a.Diet.DietOrderId == change.Id);
        tomorrow.ToAdd.Select(a => a.Slot).ShouldBe(MealSlots.Split(MealSlots.Standard));
    }

    /// <summary>The orders in force on the date, as the meal plan reads them, all in one ward and bed.</summary>
    private static List<DietForPlanning> Diets(IEnumerable<DietOrder> orders, DateOnly date) =>
        [.. orders.Where(o => o.IsEffectiveOn(date)).Select(o => new DietForPlanning(o.Id, o.AdmissionId, o.PatientId, o.FacilityId, o.DietTypeId,
            "NORMAL", "Normal", false, o.MealSlots, o.Preference, o.Restrictions, null, null, Ward, Bed))];

    private static PlannedMealSnapshot Meal(DietOrder order, MealSlot slot, DateOnly date) =>
        new(Guid.NewGuid(), order.Id, order.AdmissionId, date, slot, MealDeliveryStatus.Planned, Ward, Bed);
}
