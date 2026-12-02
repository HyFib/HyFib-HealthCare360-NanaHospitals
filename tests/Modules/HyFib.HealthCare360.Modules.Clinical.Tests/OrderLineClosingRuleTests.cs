using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Organization;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// Which clinical order lines a clinician marks in progress or done by hand: the work no department closes on the order.
/// A test is completed by its released report, and therapy and blood are given as their departments' sessions and units.
/// </summary>
public sealed class OrderLineClosingRuleTests
{
    [Fact]
    public void A_clinician_closes_by_hand_only_the_work_no_department_closes_on_the_order()
    {
        ClinicalOrderService.ClinicianClosedCategories.ShouldBe(
            [ServiceCategory.Procedure, ServiceCategory.Surgery, ServiceCategory.Dietary, ServiceCategory.Consultation], ignoreOrder: true);
        foreach (var departments in new[]
                 {
                     ServiceCategory.Laboratory, ServiceCategory.Radiology, ServiceCategory.Cardiology, ServiceCategory.Physiotherapy, ServiceCategory.Dialysis,
                     ServiceCategory.BloodBank,
                 })
        {
            ClinicalOrderService.ClinicianClosedCategories.ShouldNotContain(departments);
        }
    }
}
