using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;
using HyFib.HealthCare360.Modules.SupportServices.Features.Dietary;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A diet changed ahead of the day it starts (SC-1): "nil by mouth from the day of surgery". The diet in force is still
/// served until the day before, and the meal plan the kitchen cooks from keeps those meals, both when the change is
/// written and when the hourly job plans the day again. Before, the change closed the current diet at once: the meals
/// still to come that day, and the next day's already planned, were cancelled, and the hourly job never planned them
/// again. The change here starts the day after tomorrow, the last day the kitchen plans ahead, so the test does not depend
/// on the hour it runs at; the meals still to come today are checked the same way.
/// </summary>
public sealed class DietChangeAheadTests(HospitalServer server)
{
    [Fact]
    public async Task The_diet_in_force_is_served_until_the_day_before_a_change_and_the_hourly_plan_agrees()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var pantry = await server.SignInAsync(HospitalServer.Users.Nurse);
        var (admissionId, _) = await DietStays.AdmitAsync(server, "GWM");
        var (today, tomorrow, surgeryDay) = (server.Today, server.Today.AddDays(1), server.Today.AddDays(2));
        var normal = await DietStays.DietAsync(doctor, "NORMAL");
        var fasting = await DietStays.DietAsync(doctor, "NPO");

        var current = await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, normal));
        await DietStays.GenerateAsync(pantry, today);
        await DietStays.GenerateAsync(pantry, tomorrow);
        var todaysRest = await DietStays.MealsAsync(pantry, today, admissionId);
        var tomorrows = await DietStays.MealsAsync(pantry, tomorrow, admissionId);
        tomorrows.Select(m => m.Slot).ShouldBe(MealSlots.Split(normal.DefaultMealSlots), "every round of the normal diet tomorrow");

        // The surgeon orders nil by mouth from the day of surgery.
        var change = await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, fasting, surgeryDay));

        (await DietStays.MealsAsync(pantry, today, admissionId)).Select(m => m.Id).ShouldBe(todaysRest.Select(m => m.Id), "today's meals still to come are served");
        (await DietStays.MealsAsync(pantry, tomorrow, admissionId)).Select(m => m.Id).ShouldBe(tomorrows.Select(m => m.Id), "tomorrow is still a normal diet day");

        // The hourly job plans the days again from the orders in force: it keeps them, and plans nothing on the day of surgery.
        (await DietStays.GenerateAsync(pantry, today)).Date.ShouldBe(today);
        await DietStays.GenerateAsync(pantry, tomorrow);
        await DietStays.GenerateAsync(pantry, surgeryDay);
        (await DietStays.MealsAsync(pantry, today, admissionId)).Select(m => m.Id).ShouldBe(todaysRest.Select(m => m.Id));
        (await DietStays.MealsAsync(pantry, tomorrow, admissionId)).Select(m => m.Id).ShouldBe(tomorrows.Select(m => m.Id));
        (await DietStays.MealsAsync(pantry, surgeryDay, admissionId)).ShouldBeEmpty("the patient is nil by mouth from the day of surgery");

        // The normal diet is in force until the day before the change, which waits for its day; both are active until then.
        var orders = await pantry.GetAsync<List<DietOrderDto>>($"/api/v1/dietary/admissions/{admissionId}/orders");
        orders.Single(o => o.Id == current.Id).ShouldSatisfyAllConditions(
            o => o.Status.ShouldBe(DietOrderStatus.Active),
            o => o.EndDate.ShouldBe(tomorrow),
            o => o.StopReason.ShouldNotBeNull().ShouldContain(surgeryDay.ToString("dd-MM-yyyy", System.Globalization.CultureInfo.InvariantCulture)));
        orders.Single(o => o.Id == change.Id).ShouldSatisfyAllConditions(
            o => o.Status.ShouldBe(DietOrderStatus.Active),
            o => o.StartDate.ShouldBe(surgeryDay));
        var active = await pantry.GetAsync<List<DietOrderDto>>("/api/v1/dietary/orders");
        active.Where(o => o.AdmissionId == admissionId).Select(o => o.Id).ShouldBe([current.Id, change.Id], ignoreOrder: true);
    }

    [Fact]
    public async Task Stopping_the_change_before_its_day_leaves_the_diet_in_force_served_until_then()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var pantry = await server.SignInAsync(HospitalServer.Users.Nurse);
        var (admissionId, _) = await DietStays.AdmitAsync(server, "GWM");
        var tomorrow = server.Today.AddDays(1);
        var normal = await DietStays.DietAsync(doctor, "NORMAL");
        var soft = await DietStays.DietAsync(doctor, "SOFT");

        await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, normal));
        await DietStays.GenerateAsync(pantry, tomorrow);
        var tomorrows = await DietStays.MealsAsync(pantry, tomorrow, admissionId);
        var change = await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, soft, server.Today.AddDays(2)));

        // The change is withdrawn before its day: the normal diet's meals are not touched by it.
        await doctor.PostAsync<DietOrderDto>($"{DietStays.Orders}/{change.Id}/stop", new StopDietOrderRequest("Surgery postponed"));

        (await DietStays.MealsAsync(pantry, tomorrow, admissionId)).Select(m => m.Id).ShouldBe(tomorrows.Select(m => m.Id));
        tomorrows.ShouldAllBe(m => m.DietCode == "NORMAL");
    }
}
