using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using static HyFib.HealthCare360.Modules.Scheduling.Tests.TestSchedules;

namespace HyFib.HealthCare360.Modules.Scheduling.Tests;

/// <summary>
/// ROS-07: a doctor's OPD slots follow HR's duty. Approved leave always takes them away; on a day a facility's published roster
/// has the doctor in it, only the slots inside duty that allows OPD remain; a doctor HR does not roster keeps every slot.
/// </summary>
public sealed class DoctorDutySlotTests
{
    private static DutyInterval Between(DateOnly date, int fromHour, int toHour) =>
        new(Ist(date, fromHour), toHour == 24 ? Ist(date.AddDays(1), 0) : Ist(date, toHour));

    private static DoctorDuty Rostered(DateOnly date, params DutyInterval[] opd) =>
        new(new HashSet<RosteredDay> { new(Facility, date) }, opd, []);

    private static IReadOnlyList<Slot> Slots(DoctorDuty? duty) =>
        SlotEngine.Compute([MondayMorning()], [], [], Query(Monday), Calendar, duty);

    [Fact]
    public void A_doctor_hr_does_not_roster_keeps_every_slot_of_the_session()
    {
        Slots(null).Count.ShouldBe(16);
        Slots(DoctorDuty.None).Count.ShouldBe(16);
    }

    [Fact]
    public void Approved_leave_takes_away_the_slots_it_overlaps_rostered_or_not()
    {
        var halfDay = new DoctorDuty(new HashSet<RosteredDay>(), [], [Between(Monday, 11, 24)]);

        Slots(halfDay).Select(s => s.LocalStart).ShouldBe(Enumerable.Range(0, 8).Select(i => new TimeOnly(9, 0).AddMinutes(15 * i)));
    }

    [Fact]
    public void On_a_rostered_day_only_the_slots_inside_opd_duty_remain()
    {
        var slots = Slots(Rostered(Monday, Between(Monday, 10, 12)));

        slots.Count.ShouldBe(8);
        slots[0].LocalStart.ShouldBe(new TimeOnly(10, 0));
        slots[^1].LocalEnd.ShouldBe(new TimeOnly(12, 0));
    }

    [Fact]
    public void A_rostered_day_without_opd_duty_has_no_slots()
    {
        Slots(Rostered(Monday)).ShouldBeEmpty();
    }

    [Fact]
    public void Another_facilitys_roster_leaves_this_facilitys_session_to_its_schedule()
    {
        var elsewhere = new DoctorDuty(new HashSet<RosteredDay> { new(OtherFacility, Monday) }, [], []);

        Slots(elsewhere).Count.ShouldBe(16);
    }

    [Fact]
    public void A_roster_of_another_day_leaves_this_day_to_the_schedule()
    {
        Slots(Rostered(Tuesday)).Count.ShouldBe(16);
    }

    [Fact]
    public void Leave_inside_a_rostered_duty_still_takes_its_slots_away()
    {
        var duty = new DoctorDuty(new HashSet<RosteredDay> { new(Facility, Monday) }, [Between(Monday, 9, 13)], [Between(Monday, 9, 10)]);

        Slots(duty).Count.ShouldBe(12);
    }

    [Fact]
    public void A_booking_outside_duty_is_stranded_by_the_timetable()
    {
        var booking = new BookedSlot(Doctor, Facility, Ist(Monday, 9, 0), Ist(Monday, 9, 15), AppointmentStatus.Booked);
        var timetable = new Timetable([MondayMorning()], [], new Dictionary<Guid, DoctorDuty> { [Doctor] = Rostered(Monday, Between(Monday, 10, 12)) });

        timetable.Strands(booking, Calendar).ShouldBeTrue();
        new Timetable([MondayMorning()], []).Strands(booking, Calendar).ShouldBeFalse();
        StrandedBookings.OffDuty(booking with { Status = AppointmentStatus.Cancelled }, Rostered(Monday), Calendar).ShouldBeFalse();
    }
}
