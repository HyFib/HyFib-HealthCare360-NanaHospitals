using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;

namespace HyFib.HealthCare360.Modules.SupportServices.Tests;

/// <summary>
/// A diet change scheduled for a later day is never lost (review of SC-1). Nil by mouth is scheduled from the day of
/// surgery; a diabetic diet ordered today, before it, ends the day before surgery, and the patient is still nil by mouth
/// that day. Before, the diet ordered today closed the scheduled change, which then never started, and the patient was
/// fed on the day of surgery with no warning. A change withdrawn before its day gives the days back to the diet it was to
/// replace: before, that diet kept the end the change had given it, and the stay had no diet, and no meals, from then on.
/// </summary>
public sealed class DietScheduleTests
{
    private static readonly DateOnly Today = new(2026, 12, 2);
    private static readonly DateOnly Tomorrow = Today.AddDays(1);
    private static readonly DateOnly SurgeryDay = Today.AddDays(2);
    private static readonly DateTimeOffset Now = IndiaClock.AtLocal(Today, new TimeOnly(10, 0));

    private static DietOrder Order(DateOnly start) =>
        new() { Status = DietOrderStatus.Active, StartDate = start, MealSlots = MealSlots.Standard };

    [Fact]
    public void A_diet_ordered_before_a_scheduled_change_ends_the_day_before_it_and_the_change_still_starts()
    {
        var normal = Order(Today.AddDays(-3));
        var nilByMouth = Order(SurgeryDay);
        DietSchedule.Fit([normal], nilByMouth, Today, Now);

        var diabetic = Order(Tomorrow);
        DietSchedule.Fit([normal, nilByMouth], diabetic, Today, Now);

        nilByMouth.ShouldSatisfyAllConditions(
            o => o.Status.ShouldBe(DietOrderStatus.Active),
            o => o.EndDate.ShouldBeNull(),
            o => o.IsEffectiveOn(SurgeryDay).ShouldBeTrue("the patient is still nil by mouth on the day of surgery"));
        diabetic.EndDate.ShouldBe(Tomorrow, "the diabetic diet ends the day before the scheduled change");
        diabetic.StopReason.ShouldBe("Ends before the diet change scheduled from 04-12-2026.");
        diabetic.IsEffectiveOn(SurgeryDay).ShouldBeFalse();
        normal.IsEffectiveOn(Today).ShouldBeTrue("today's meals stay the normal diet's");
        normal.EndDate.ShouldBe(Today);
        Served(SurgeryDay, normal, nilByMouth, diabetic).ShouldBe([nilByMouth]);
        Served(Tomorrow, normal, nilByMouth, diabetic).ShouldBe([diabetic]);
    }

    [Fact]
    public void A_diet_ordered_from_today_also_ends_before_a_change_scheduled_from_tomorrow()
    {
        var normal = Order(Today.AddDays(-3));
        var nilByMouth = Order(Tomorrow);
        DietSchedule.Fit([normal], nilByMouth, Today, Now);

        var diabetic = Order(Today);
        DietSchedule.Fit([normal, nilByMouth], diabetic, Today, Now);

        normal.Status.ShouldBe(DietOrderStatus.Stopped, "from today the diabetic diet is served");
        diabetic.EndDate.ShouldBe(Today);
        Served(Tomorrow, normal, nilByMouth, diabetic).ShouldBe([nilByMouth]);
    }

    [Fact]
    public void A_diet_from_the_day_a_change_is_scheduled_is_one_the_caller_refuses()
    {
        var nilByMouth = Order(SurgeryDay);

        DietSchedule.ScheduledOn([nilByMouth], SurgeryDay, Today).ShouldBeSameAs(nilByMouth);
        DietSchedule.ScheduledOn([nilByMouth], Tomorrow, Today).ShouldBeNull();
        DietSchedule.ScheduledOn([Order(Today)], Today, Today).ShouldBeNull("an order in force today is replaced from today as before");
    }

    [Fact]
    public void Withdrawing_a_change_before_its_day_gives_the_days_back_to_the_diet_it_was_to_replace()
    {
        var normal = Order(Today.AddDays(-3));
        var soft = Order(SurgeryDay);
        DietSchedule.Fit([normal], soft, Today, Now);
        normal.EndDate.ShouldBe(Tomorrow);

        soft.Stop(Guid.NewGuid(), "Surgery postponed", Today, Now).IsSuccess.ShouldBeTrue();
        var reopened = DietSchedule.Withdraw([normal, soft], soft, Today);

        reopened.ShouldBe([normal]);
        normal.ShouldSatisfyAllConditions(
            o => o.Status.ShouldBe(DietOrderStatus.Active),
            o => o.EndDate.ShouldBeNull(),
            o => o.StopReason.ShouldBeNull(),
            o => o.IsEffectiveOn(SurgeryDay).ShouldBeTrue("the normal diet is served on the days the soft diet would have had"));
        normal.CloseIfEnded(SurgeryDay, IndiaClock.AtLocal(SurgeryDay, new TimeOnly(0, 30))).ShouldBeFalse("the hourly job leaves it in force");
    }

    [Fact]
    public void Withdrawing_a_change_between_two_others_ends_the_diet_before_the_next_change_still_scheduled()
    {
        var normal = Order(Today.AddDays(-3));
        var nilByMouth = Order(Tomorrow);
        DietSchedule.Fit([normal], nilByMouth, Today, Now);
        var liquid = Order(SurgeryDay);
        DietSchedule.Fit([normal, nilByMouth], liquid, Today, Now);

        nilByMouth.Stop(Guid.NewGuid(), "Surgery moved", Today, Now).IsSuccess.ShouldBeTrue();
        DietSchedule.Withdraw([normal, nilByMouth, liquid], nilByMouth, Today).ShouldBe([normal]);

        normal.EndDate.ShouldBe(Tomorrow, "the liquid diet still starts on its day");
        normal.StopReason.ShouldBe("Ends before the diet change scheduled from 04-12-2026.");
        Served(Tomorrow, normal, nilByMouth, liquid).ShouldBe([normal]);
        Served(SurgeryDay, normal, nilByMouth, liquid).ShouldBe([liquid]);
    }

    [Fact]
    public void Withdrawing_a_change_gives_the_days_back_to_a_diet_ordered_before_it()
    {
        var nilByMouth = Order(Tomorrow);
        var diabetic = Order(Today);
        DietSchedule.Fit([nilByMouth], diabetic, Today, Now);

        nilByMouth.Stop(Guid.NewGuid(), "Procedure cancelled", Today, Now).IsSuccess.ShouldBeTrue();
        DietSchedule.Withdraw([nilByMouth, diabetic], nilByMouth, Today).ShouldBe([diabetic]);

        diabetic.EndDate.ShouldBeNull();
        diabetic.IsEffectiveOn(Tomorrow).ShouldBeTrue();
    }

    [Fact]
    public void A_diet_stopped_once_it_has_started_gives_nothing_back()
    {
        var normal = Order(Today.AddDays(-3));
        var soft = Order(Today);
        DietSchedule.Fit([normal], soft, Today, Now);

        soft.Stop(Guid.NewGuid(), "Nil by mouth from now", Today, Now).IsSuccess.ShouldBeTrue();

        DietSchedule.Withdraw([normal, soft], soft, Today).ShouldBeEmpty();
        normal.Status.ShouldBe(DietOrderStatus.Stopped, "stopped from now, the stay has no diet until a new one is ordered");
    }

    /// <summary>The orders the kitchen serves on the day.</summary>
    private static List<DietOrder> Served(DateOnly date, params DietOrder[] orders) => [.. orders.Where(o => o.IsEffectiveOn(date))];
}
