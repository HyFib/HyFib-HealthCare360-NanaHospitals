using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>The heads of the family's provisional bill, as the hospital gave them (Nana Hospitals, 22 Dec 2026).</summary>
public sealed class BillHeadsTests
{
    [Theory]
    [InlineData("BED-GEN", ServiceCategory.BedCharge, RoomCharge.Room, BillHead.Rooms)]
    [InlineData("BED-PVT", ServiceCategory.BedCharge, null, BillHead.Rooms)]
    [InlineData("BED-GEN", ServiceCategory.BedCharge, RoomCharge.IntensiveCare, BillHead.General)]
    [InlineData("BED-ICU", ServiceCategory.BedCharge, null, BillHead.General)]
    [InlineData("OT-MAJOR-HR", ServiceCategory.Surgery, null, BillHead.General)]
    [InlineData("OT-CONSUMABLE", ServiceCategory.Consumable, null, BillHead.General)]
    [InlineData("VISIT-DR", ServiceCategory.DoctorVisit, null, BillHead.General)]
    [InlineData("DIET-NORMAL", ServiceCategory.Dietary, null, BillHead.General)]
    [InlineData("NURS-DAY", ServiceCategory.Nursing, null, BillHead.General)]
    [InlineData("CBC", ServiceCategory.Laboratory, null, BillHead.Laboratory)]
    [InlineData("XR-CHEST", ServiceCategory.Radiology, null, BillHead.Imaging)]
    [InlineData("PHARM-MED", ServiceCategory.Consumable, null, BillHead.Pharmacy)]
    [InlineData("pharm-cons", ServiceCategory.Consumable, null, BillHead.Pharmacy)]
    [InlineData("AMB-KM", ServiceCategory.Ambulance, null, BillHead.General)]
    public void Each_service_goes_under_the_hospitals_head(string code, ServiceCategory category, RoomCharge? room, BillHead head) =>
        BillHeads.For(code, category, room).ShouldBe(head);
}
