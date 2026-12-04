using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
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
        var (tomorrow, changeDay) = (server.Today.AddDays(1), server.Today.AddDays(2));
        var normal = await DietStays.DietAsync(doctor, "NORMAL");
        var soft = await DietStays.DietAsync(doctor, "SOFT");

        var current = await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, normal));
        await DietStays.GenerateAsync(pantry, tomorrow);
        var tomorrows = await DietStays.MealsAsync(pantry, tomorrow, admissionId);
        var change = await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, soft, changeDay));

        // The change is withdrawn before its day: the normal diet's meals are not touched by it.
        await doctor.PostAsync<DietOrderDto>($"{DietStays.Orders}/{change.Id}/stop", new StopDietOrderRequest("Surgery postponed"));

        (await DietStays.MealsAsync(pantry, tomorrow, admissionId)).Select(m => m.Id).ShouldBe(tomorrows.Select(m => m.Id));
        tomorrows.ShouldAllBe(m => m.DietCode == "NORMAL");

        // The normal diet is in force again on the days the change would have had: the hourly job plans them. Before, it kept
        // the end the change gave it, the job closed it, and the stay had no diet and no meals from the change's day.
        var reopened = await pantry.GetAsync<DietOrderDto>($"{DietStays.Orders}/{current.Id}");
        (reopened.Status, reopened.EndDate, reopened.StopReason).ShouldBe((DietOrderStatus.Active, (DateOnly?)null, (string?)null));
        await DietStays.GenerateAsync(pantry, changeDay);
        var changeDays = await DietStays.MealsAsync(pantry, changeDay, admissionId);
        changeDays.Select(m => m.Slot).ShouldBe(MealSlots.Split(normal.DefaultMealSlots), "every round of the normal diet on the change's day");
        changeDays.ShouldAllBe(m => m.DietCode == "NORMAL");
    }

    [Fact]
    public async Task A_diet_ordered_before_a_scheduled_change_ends_the_day_before_it_and_one_from_its_day_is_refused()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var pantry = await server.SignInAsync(HospitalServer.Users.Nurse);
        var (admissionId, _) = await DietStays.AdmitAsync(server, "GWM");
        var (tomorrow, surgeryDay) = (server.Today.AddDays(1), server.Today.AddDays(2));
        var normal = await DietStays.DietAsync(doctor, "NORMAL");
        var fasting = await DietStays.DietAsync(doctor, "NPO");
        var diabetic = await DietStays.DietAsync(doctor, "DIABETIC");
        await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, normal));
        var nilByMouth = await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, fasting, surgeryDay));

        // A diabetic diet from tomorrow: it runs until the day before surgery, and the patient is still nil by mouth that day.
        var sugarFree = await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, diabetic, tomorrow));

        sugarFree.EndDate.ShouldBe(tomorrow);
        (await pantry.GetAsync<DietOrderDto>($"{DietStays.Orders}/{nilByMouth.Id}")).ShouldSatisfyAllConditions(
            o => o.Status.ShouldBe(DietOrderStatus.Active),
            o => o.StartDate.ShouldBe(surgeryDay),
            o => o.EndDate.ShouldBeNull());
        await DietStays.GenerateAsync(pantry, tomorrow);
        await DietStays.GenerateAsync(pantry, surgeryDay);
        var tomorrows = await DietStays.MealsAsync(pantry, tomorrow, admissionId);
        tomorrows.Select(m => m.Slot).ShouldBe(MealSlots.Split(diabetic.DefaultMealSlots), "every round of the diabetic diet tomorrow");
        tomorrows.ShouldAllBe(m => m.DietCode == "DIABETIC");
        (await DietStays.MealsAsync(pantry, surgeryDay, admissionId)).ShouldBeEmpty("the patient is nil by mouth on the day of surgery");

        // From the day of surgery itself, it would replace nil by mouth without anyone deciding so: refused, naming the change.
        using var refused = await doctor.SendRawAsync(HttpMethod.Post, DietStays.Orders, DietStays.Order(admissionId, diabetic, surgeryDay));
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, TestContext.Current.CancellationToken);
        problem.GetProperty("code").GetString().ShouldBe("diet.change_scheduled");
        problem.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain(fasting.Name);
    }

    [Fact]
    public async Task Nil_by_mouth_ordered_today_replaces_a_feeding_change_scheduled_for_tomorrow()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var pantry = await server.SignInAsync(HospitalServer.Users.Nurse);
        var (admissionId, _) = await DietStays.AdmitAsync(server, "GWM");
        var tomorrow = server.Today.AddDays(1);
        var (normal, soft, fasting) = (await DietStays.DietAsync(doctor, "NORMAL"), await DietStays.DietAsync(doctor, "SOFT"), await DietStays.DietAsync(doctor, "NPO"));
        await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, normal));
        var softFromTomorrow = await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, soft, tomorrow));
        await DietStays.GenerateAsync(pantry, tomorrow);
        (await DietStays.MealsAsync(pantry, tomorrow, admissionId)).ShouldNotBeEmpty("tomorrow's soft diet is planned");

        // Nil by mouth from now (theatre in the morning): the soft diet scheduled for tomorrow never starts, and is not served.
        var nilByMouth = await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, fasting));

        (nilByMouth.EndDate, nilByMouth.NeedsReview).ShouldBe(((DateOnly?)null, true), "it stays until a dietitian plans the feeding again");
        (await pantry.GetAsync<DietOrderDto>($"{DietStays.Orders}/{softFromTomorrow.Id}")).Status.ShouldBe(DietOrderStatus.Stopped);
        (await DietStays.MealsAsync(pantry, tomorrow, admissionId)).ShouldBeEmpty("breakfast is not taken to a patient who is nil by mouth");
        await DietStays.GenerateAsync(pantry, tomorrow);
        (await DietStays.MealsAsync(pantry, tomorrow, admissionId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_clinical_nil_by_mouth_order_replaces_a_feeding_change_scheduled_for_tomorrow()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var pantry = await server.SignInAsync(HospitalServer.Users.Nurse);
        var (admission, patientId, _) = await DietStays.AdmitPatientAsync(server, "GWM");
        var tomorrow = server.Today.AddDays(1);
        var (normal, soft) = (await DietStays.DietAsync(doctor, "NORMAL"), await DietStays.DietAsync(doctor, "SOFT"));
        await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admission.Id, normal));
        var softFromTomorrow = await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admission.Id, soft, tomorrow));
        await DietStays.GenerateAsync(pantry, tomorrow);
        (await DietStays.MealsAsync(pantry, tomorrow, admission.Id)).ShouldNotBeEmpty("tomorrow's soft diet is planned");

        // At night the surgeon orders nil by mouth from the EMR. Before, it ended tonight, before the soft diet, which was
        // still served at breakfast to a patient going to theatre.
        await DietStays.ClinicalDietOrderAsync(server, doctor, admission, patientId, "NPO");

        var orders = await pantry.GetAsync<List<DietOrderDto>>($"/api/v1/dietary/admissions/{admission.Id}/orders");
        orders.Single(o => o.Source == DietOrderSource.ClinicalOrder).ShouldSatisfyAllConditions(
            o => o.DietCode.ShouldBe("NPO"),
            o => o.EndDate.ShouldBeNull(),
            o => o.NeedsReview.ShouldBeTrue());
        orders.Single(o => o.Id == softFromTomorrow.Id).Status.ShouldBe(DietOrderStatus.Stopped);
        (await DietStays.MealsAsync(pantry, tomorrow, admission.Id)).ShouldBeEmpty("tomorrow's meal plan for the patient is empty");
        await DietStays.GenerateAsync(pantry, tomorrow);
        (await DietStays.MealsAsync(pantry, tomorrow, admission.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_cancelled_clinical_diet_order_gives_the_stay_back_the_diets_it_replaced()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var pantry = await server.SignInAsync(HospitalServer.Users.Nurse);
        var (admission, patientId, _) = await DietStays.AdmitPatientAsync(server, "GWM");
        var tomorrow = server.Today.AddDays(1);
        var (normal, soft) = (await DietStays.DietAsync(doctor, "NORMAL"), await DietStays.DietAsync(doctor, "SOFT"));
        var current = await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admission.Id, normal));
        var softFromTomorrow = await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admission.Id, soft, tomorrow));
        var clinical = await DietStays.ClinicalDietOrderAsync(server, doctor, admission, patientId, "NPO");

        // The clinician cancels the order (entered for the wrong patient's surgery): the stay's diets come back, as they were,
        // for the dietitian to review. Before, the stay was left with no diet, and no meals.
        await doctor.PostAsync($"/api/v1/clinical/orders/items/{clinical.Items.Single().Id}/cancel", new CancelOrderRequest("Ordered for the wrong patient"));

        var orders = await pantry.GetAsync<List<DietOrderDto>>($"/api/v1/dietary/admissions/{admission.Id}/orders");
        orders.Single(o => o.Source == DietOrderSource.ClinicalOrder).Status.ShouldBe(DietOrderStatus.Stopped);
        orders.Single(o => o.Id == current.Id).ShouldSatisfyAllConditions(
            o => o.Status.ShouldBe(DietOrderStatus.Active),
            o => o.EndDate.ShouldBe(server.Today, "the soft diet still starts tomorrow"),
            o => o.NeedsReview.ShouldBeTrue());
        orders.Single(o => o.Id == softFromTomorrow.Id).ShouldSatisfyAllConditions(
            o => o.Status.ShouldBe(DietOrderStatus.Active),
            o => o.EndDate.ShouldBeNull(),
            o => o.NeedsReview.ShouldBeTrue());
        await DietStays.GenerateAsync(pantry, tomorrow);
        var tomorrows = await DietStays.MealsAsync(pantry, tomorrow, admission.Id);
        tomorrows.ShouldNotBeEmpty();
        tomorrows.ShouldAllBe(m => m.DietCode == "SOFT");
    }
}
