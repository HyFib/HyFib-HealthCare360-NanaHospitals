using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;
using HyFib.HealthCare360.Modules.SupportServices.Features.Dietary;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A patient's meals follow him to another ward (SC-2). The kitchen plans today's and tomorrow's meals ahead, each with the
/// ward and bed it is taken to; a transfer (PatientTransferred) moves the meals still to be served to the new ward and bed
/// in the transfer's own transaction, and the hourly plan leaves them there. Before, only Billing heard of the transfer:
/// the meals stayed on the old ward's round, at the old bed, for its next patient, who may be on another diet or allergic
/// to them, and the pantry's one-tap round delivered them there.
/// </summary>
public sealed class MealsAfterTransferTests(HospitalServer server)
{
    [Fact]
    public async Task The_meals_still_to_be_served_go_to_the_new_ward_and_bed()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var wards = await admin.GetAsync<List<WardDto>>("/api/v1/inpatient/wards");
        var (generalWard, semiPrivateWard) = (wards.Single(w => w.Code == "GWM").Id, wards.Single(w => w.Code == "SPW").Id);
        var (admissionId, firstBed) = await DietStays.AdmitAsync(server, "GWM");
        var (today, tomorrow) = (server.Today, server.Today.AddDays(1));

        // The diet is ordered: the rest of today's meals are planned at once, tomorrow's by the kitchen's plan for the day.
        var normal = await DietStays.DietAsync(doctor, "NORMAL");
        await doctor.PostAsync<DietOrderDto>(DietStays.Orders, DietStays.Order(admissionId, normal));
        await DietStays.GenerateAsync(nurse, tomorrow);
        var planned = await DietStays.MealsAsync(nurse, tomorrow, admissionId);
        planned.Select(m => m.Slot).ShouldBe(MealSlots.Split(normal.DefaultMealSlots));
        planned.ShouldAllBe(m => m.WardId == generalWard && m.BedLabel == firstBed.Label);

        // He moves to a semi-private room.
        var secondBed = await TestBeds.AddAsync(server, "SPW");
        var movedFrom = TimeProvider.System.GetUtcNow().AddMinutes(1);
        await TestTransfers.MoveAsync(server, nurse, admissionId, secondBed.BedId, "Moved to a semi-private room at the family's request");

        var moved = await DietStays.MealsAsync(nurse, tomorrow, admissionId);
        moved.Select(m => m.Id).ShouldBe(planned.Select(m => m.Id), "the same meals, not cancelled and planned again");
        moved.ShouldAllBe(m => m.WardId == semiPrivateWard && m.BedLabel == secondBed.Label);
        (await DietStays.MealsAsync(nurse, tomorrow, admissionId, generalWard)).ShouldBeEmpty("nothing of his is left on the old ward's round");
        (await DietStays.MealsAsync(nurse, tomorrow, admissionId, semiPrivateWard)).Count.ShouldBe(planned.Count);

        // Today's meals still to come went with him too; a round already due before the move stays where he was then.
        (await DietStays.MealsAsync(nurse, today, admissionId))
            .Where(m => ServedAt(today, m.ServiceTime) > movedFrom)
            .ShouldAllBe(m => m.WardId == semiPrivateWard && m.BedLabel == secondBed.Label);

        // The hourly job plans the day again: the meals stay at the new bed, with nothing added or cancelled for him.
        await DietStays.GenerateAsync(nurse, tomorrow);
        (await DietStays.MealsAsync(nurse, tomorrow, admissionId)).Select(m => (m.Id, m.WardId, m.BedLabel))
            .ShouldBe(moved.Select(m => (m.Id, m.WardId, m.BedLabel)));
    }

    private static DateTimeOffset ServedAt(DateOnly date, TimeOnly time)
    {
        var local = date.ToDateTime(time);
        return new DateTimeOffset(local, HospitalTimeZone.Zone.GetUtcOffset(local));
    }
}
