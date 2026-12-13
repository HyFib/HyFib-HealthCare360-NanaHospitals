using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// A stay's bill lines go under the cashless request form's heads by service code first, then by category; a day's nursing
/// goes under ICU when that day's bed was in critical care.
/// </summary>
public sealed class ClaimHeadsTests
{
    /// <summary>21 Sep 2026, midnight in India: where Inpatient dates a day's bed and nursing.</summary>
    private static readonly DateTimeOffset Day = new(2026, 9, 20, 18, 30, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("BED-GEN", ServiceCategory.BedCharge, ClaimHead.RoomNursingAndDiet)]
    [InlineData("BED-SEMI", ServiceCategory.BedCharge, ClaimHead.RoomNursingAndDiet)]
    [InlineData("BED-PVT", ServiceCategory.BedCharge, ClaimHead.RoomNursingAndDiet)]
    [InlineData("BED-DLX", ServiceCategory.BedCharge, ClaimHead.RoomNursingAndDiet)]
    [InlineData("BED-ICU", ServiceCategory.BedCharge, ClaimHead.IntensiveCare)]
    [InlineData("BED-NICU", ServiceCategory.BedCharge, ClaimHead.IntensiveCare)]
    [InlineData("NURS-DAY", ServiceCategory.Nursing, ClaimHead.RoomNursingAndDiet)]
    [InlineData("DIET-STD", ServiceCategory.Dietary, ClaimHead.RoomNursingAndDiet)]
    [InlineData("DIET-DIABETIC", ServiceCategory.Miscellaneous, ClaimHead.RoomNursingAndDiet)]
    [InlineData("OT-MAJOR-HR", ServiceCategory.Surgery, ClaimHead.TheatreAndProcedure)]
    [InlineData("OT-MINOR-HR", ServiceCategory.Surgery, ClaimHead.TheatreAndProcedure)]
    [InlineData("PROC-TKR", ServiceCategory.Surgery, ClaimHead.TheatreAndProcedure)]
    [InlineData("OT-SURGEON-FEE", ServiceCategory.Surgery, ClaimHead.ProfessionalFees)]
    [InlineData("OT-ANAES-FEE", ServiceCategory.Surgery, ClaimHead.ProfessionalFees)]
    [InlineData("VISIT-DR", ServiceCategory.DoctorVisit, ClaimHead.ProfessionalFees)]
    [InlineData("VISIT-DR-ICU", ServiceCategory.DoctorVisit, ClaimHead.ProfessionalFees)]
    [InlineData("CONS-NEW", ServiceCategory.Consultation, ClaimHead.ProfessionalFees)]
    [InlineData("CONS-ER", ServiceCategory.Consultation, ClaimHead.ProfessionalFees)]
    [InlineData("LAB-CBC", ServiceCategory.Laboratory, ClaimHead.Investigations)]
    [InlineData("RAD-XRAY-CHEST", ServiceCategory.Radiology, ClaimHead.Investigations)]
    [InlineData("CARD-ECG", ServiceCategory.Cardiology, ClaimHead.Investigations)]
    [InlineData("PHARM-MED", ServiceCategory.Consumable, ClaimHead.Medicines)]
    [InlineData("PHARM-CONS", ServiceCategory.Consumable, ClaimHead.Consumables)]
    [InlineData("OT-CONSUMABLE", ServiceCategory.Surgery, ClaimHead.Consumables)]
    [InlineData("STORE-GLOVES", ServiceCategory.Consumable, ClaimHead.Consumables)]
    [InlineData("PHARM-IMPL", ServiceCategory.Consumable, ClaimHead.Implants)]
    [InlineData("OT-IMPLANT", ServiceCategory.Surgery, ClaimHead.Implants)]
    [InlineData("PROC-DRESS", ServiceCategory.Procedure, ClaimHead.OtherHospitalExpenses)]
    [InlineData("BB-PRBC", ServiceCategory.BloodBank, ClaimHead.OtherHospitalExpenses)]
    [InlineData("PHYSIO-SESSION", ServiceCategory.Physiotherapy, ClaimHead.OtherHospitalExpenses)]
    [InlineData("DIALYSIS", ServiceCategory.Dialysis, ClaimHead.OtherHospitalExpenses)]
    [InlineData("AMB-BLS", ServiceCategory.Ambulance, ClaimHead.OtherHospitalExpenses)]
    [InlineData("REG-IP", ServiceCategory.Registration, ClaimHead.OtherHospitalExpenses)]
    [InlineData("MISC-ATTENDANT", ServiceCategory.Miscellaneous, ClaimHead.OtherHospitalExpenses)]
    [InlineData("PKG-LSCS", ServiceCategory.Package, ClaimHead.Package)]
    public void A_line_goes_under_the_head_of_its_code_then_its_category(string code, ServiceCategory category, ClaimHead head) =>
        ClaimHeads.Assign([Line(code, category)]).ShouldBe([head]);

    [Fact]
    public void A_bed_charged_as_a_critical_care_room_is_icu_whatever_its_code() =>
        ClaimHeads.Assign([Line("BED-HDU", ServiceCategory.BedCharge, RoomCharge.IntensiveCare)]).ShouldBe([ClaimHead.IntensiveCare]);

    [Fact]
    public void A_days_nursing_goes_under_icu_when_that_days_bed_was_in_critical_care()
    {
        var heads = ClaimHeads.Assign(
        [
            Line("BED-GEN", ServiceCategory.BedCharge, RoomCharge.Room, Day),
            Line("NURS-DAY", ServiceCategory.Nursing, at: Day),
            Line("BED-ICU", ServiceCategory.BedCharge, RoomCharge.IntensiveCare, Day.AddDays(1)),
            Line("NURS-DAY", ServiceCategory.Nursing, at: Day.AddDays(1)),
            Line("NURS-ICU-EXTRA", ServiceCategory.Nursing, at: Day.AddDays(1).AddHours(15)),
            Line("NURS-DAY", ServiceCategory.Nursing, at: Day.AddDays(2)),
        ]);

        heads.ShouldBe(
        [
            ClaimHead.RoomNursingAndDiet, ClaimHead.RoomNursingAndDiet,
            ClaimHead.IntensiveCare, ClaimHead.IntensiveCare, ClaimHead.IntensiveCare,
            ClaimHead.RoomNursingAndDiet,
        ]);
    }

    [Fact]
    public void A_critical_care_day_is_the_indian_calendar_day_of_its_bed()
    {
        // The ICU bed of 21 Sep is dated 18:30 UTC on 20 Sep; nursing at 23:00 that night in India is the same day, and nursing
        // at 00:30 on 22 Sep is not.
        var heads = ClaimHeads.Assign(
        [
            Line("BED-ICU", ServiceCategory.BedCharge, RoomCharge.IntensiveCare, Day),
            Line("NURS-DAY", ServiceCategory.Nursing, at: Day.AddHours(23)),
            Line("NURS-DAY", ServiceCategory.Nursing, at: Day.AddHours(24.5)),
        ]);

        heads.ShouldBe([ClaimHead.IntensiveCare, ClaimHead.IntensiveCare, ClaimHead.RoomNursingAndDiet]);
    }

    [Fact]
    public void Every_head_has_one_name_and_pricing_in_the_forms_order()
    {
        ClaimHeads.All.Select(h => h.Head).ShouldBe(Enum.GetValues<ClaimHead>());
        ClaimHeads.All.Select(h => h.Name).Distinct().Count().ShouldBe(ClaimHeads.All.Count);
        ClaimHeads.Info(ClaimHead.IntensiveCare).ShouldBe(new ClaimHeadInfo(ClaimHead.IntensiveCare, "ICU", "Compared with the ICU limit"));
        ClaimHeads.Info(ClaimHead.Medicines).RoomPricing.ShouldBe("No");
    }

    private static ClaimLine Line(string code, ServiceCategory category, RoomCharge? room = null, DateTimeOffset? at = null) =>
        new(code, category, room, at ?? Day);
}
