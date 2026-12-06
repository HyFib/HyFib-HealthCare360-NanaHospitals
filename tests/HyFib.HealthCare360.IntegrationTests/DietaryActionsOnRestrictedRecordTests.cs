using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.SupportServices;
using HyFib.HealthCare360.Modules.SupportServices.Features.Dietary;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The dietitian and the kitchen work from the diet orders and the ward's meal plan, and serve the diet by the bed, the UHID,
/// the diet and the allergies. A restricted (VIP) patient shows there, and in each answer that names an order or a meal
/// (the order by its number, the stay's orders, the worklist, the board), by initials to a user who may not open the record
/// (R-3), as patient search does; a break-the-glass grant, or the restricted-read permission, shows the name. The dietitian,
/// the canteen manager and billing may not open a restricted record; ordering, reviewing, stopping and delivering a meal
/// are not refused to them, and whether they should be is the hospital's to decide (SECURITY.md, Left to the hospital):
/// their lists name the patient by initials, and the meal is still served. The lists named the patient in full when the
/// check reached main (PatientAccessGuardTests, the baseline).
/// </summary>
public sealed class DietaryActionsOnRestrictedRecordTests(HospitalServer server)
{
    [Fact]
    public async Task The_orders_and_the_meal_plan_show_a_restricted_patient_as_initials_until_the_glass_is_broken_and_by_name_to_one_who_may_open_the_record()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var (today, tomorrow) = (server.Today, server.Today.AddDays(1));
        var (admissionId, patientId) = await AdmitAsync();
        var diet = await DietStays.DietAsync(doctor, "NORMAL");
        var order = await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, diet, today));

        // Tomorrow's meals, which the kitchen plans ahead: a day's plan adds no round whose time has passed, so today's has
        // none for the diet once dinner is served (19:30, India time).
        await DietStays.GenerateAsync(nurse, tomorrow);
        await RestrictedRecords.MakeVipAsync(server, patientId);
        var fullName = await RestrictedRecords.FullNameAsync(server, patientId);

        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "dietary lists", SupportServicesPermissions.DietOrdersRead, SupportServicesPermissions.DietMeals);
        (await NamesShownAsync(user, order, admissionId, tomorrow)).ShouldAllBe(name => name == PatientNames.Restricted(fullName));

        await RestrictedRecordActors.BreakGlassAsync(user, patientId);
        (await NamesShownAsync(user, order, admissionId, tomorrow)).ShouldAllBe(name => name == fullName);

        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "dietary lists", SupportServicesPermissions.DietOrdersRead, SupportServicesPermissions.DietMeals);
        (await NamesShownAsync(mayOpen, order, admissionId, tomorrow)).ShouldAllBe(name => name == fullName);
    }

    /// <summary>The name each read shows for the patient: the order, the stay's orders, the worklist, the ward's meals on <paramref name="date"/>.</summary>
    private static async Task<List<string?>> NamesShownAsync(ApiClient user, DietOrderDto order, Guid admissionId, DateOnly date)
    {
        var names = new List<string?>
        {
            (await user.GetAsync<DietOrderDto>($"{DietStays.Orders}/{order.Id}")).PatientName,
            (await user.GetAsync<List<DietOrderDto>>($"/api/v1/dietary/admissions/{admissionId}/orders")).ShouldHaveSingleItem().PatientName,
            (await user.GetAsync<List<DietOrderDto>>(DietStays.Orders)).Single(o => o.Id == order.Id).PatientName,
        };
        var meals = await DietStays.MealsAsync(user, date, admissionId);
        meals.ShouldNotBeEmpty();
        names.AddRange(meals.Select(m => m.PatientName));
        return names;
    }

    private async Task<(Guid AdmissionId, Guid PatientId)> AdmitAsync()
    {
        var (admission, patientId, _) = await DietStays.AdmitPatientAsync(server, "GWM");
        return (admission.Id, patientId);
    }
}
