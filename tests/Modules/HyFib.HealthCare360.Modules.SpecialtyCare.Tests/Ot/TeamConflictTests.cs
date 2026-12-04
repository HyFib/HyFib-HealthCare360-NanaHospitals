using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Support;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Ot;

/// <summary>
/// A slot ties up the whole operating team, not only the surgeon and the anaesthetist: an assisting surgeon or the assisting
/// nurse already in another operation at the same time is a clash, and so is anyone of the team in another operation in a
/// different part (the surgeon booked to assist elsewhere, the anaesthetist booked as an assistant).
/// </summary>
public sealed class TeamConflictTests
{
    private static readonly DateTimeOffset Nine = TestData.Now.AddHours(-1);

    private static SurgerySlot Slot(
        Guid? surgeon = null, Guid? anaesthetist = null, IReadOnlyList<Guid>? assistants = null, Guid? nurse = null, int startHour = 0) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), surgeon ?? Guid.CreateVersion7(), Guid.CreateVersion7(), anaesthetist,
            Nine.AddHours(startHour), Nine.AddHours(startHour + 2), assistants, nurse);

    [Fact]
    public void An_assistant_already_assisting_at_the_same_time_is_a_clash()
    {
        var assistant = Guid.CreateVersion7();

        SurgeryScheduling.FindConflicts(Slot(assistants: [assistant], startHour: 1), [Slot(assistants: [assistant])])
            .ShouldHaveSingleItem().Kind.ShouldBe(ConflictKind.Assistant);
    }

    [Fact]
    public void The_assisting_nurse_already_in_another_theatre_at_the_same_time_is_a_clash()
    {
        var nurse = Guid.CreateVersion7();

        SurgeryScheduling.FindConflicts(Slot(nurse: nurse, startHour: 1), [Slot(nurse: nurse)])
            .ShouldHaveSingleItem().Kind.ShouldBe(ConflictKind.Nurse);
    }

    [Fact]
    public void A_surgeon_booked_to_assist_elsewhere_at_the_same_time_is_a_clash_and_so_is_the_reverse()
    {
        var doctor = Guid.CreateVersion7();

        SurgeryScheduling.FindConflicts(Slot(surgeon: doctor, startHour: 1), [Slot(assistants: [doctor])])
            .ShouldHaveSingleItem().Kind.ShouldBe(ConflictKind.Surgeon);
        SurgeryScheduling.FindConflicts(Slot(assistants: [doctor], startHour: 1), [Slot(surgeon: doctor)])
            .ShouldHaveSingleItem().Kind.ShouldBe(ConflictKind.Assistant);
    }

    [Fact]
    public void An_anaesthetist_booked_as_an_assistant_elsewhere_at_the_same_time_is_a_clash()
    {
        var doctor = Guid.CreateVersion7();

        SurgeryScheduling.FindConflicts(Slot(anaesthetist: doctor, startHour: 1), [Slot(assistants: [doctor])])
            .ShouldHaveSingleItem().Kind.ShouldBe(ConflictKind.Anaesthetist);
    }

    [Fact]
    public void The_same_team_back_to_back_or_at_other_times_does_not_clash()
    {
        var surgeon = Guid.CreateVersion7();
        var assistant = Guid.CreateVersion7();
        var nurse = Guid.CreateVersion7();

        SurgeryScheduling.FindConflicts(Slot(surgeon, assistants: [assistant], nurse: nurse, startHour: 2), [Slot(surgeon, assistants: [assistant], nurse: nurse)])
            .ShouldBeEmpty();
    }

    [Fact]
    public void A_booking_slot_ties_up_its_assistants_and_nurse()
    {
        var booking = TestData.NewBooking();
        var assistant = Guid.CreateVersion7();
        var nurse = Guid.CreateVersion7();
        booking.TheatreId = Guid.CreateVersion7();
        booking.SurgeonId ??= Guid.CreateVersion7();
        booking.ScheduledStart = Nine;
        booking.ScheduledEnd = Nine.AddHours(2);
        booking.AssistantIds = [assistant];
        booking.NurseId = nurse;

        var slot = booking.ToSlot().ShouldNotBeNull();

        slot.Team.ShouldContain(assistant);
        slot.Team.ShouldContain(nurse);
        slot.Team.ShouldContain(booking.SurgeonId!.Value);
        SurgeryScheduling.Describe([new SchedulingConflict(Guid.CreateVersion7(), ConflictKind.Nurse, Nine, Nine.AddHours(1))])
            .ShouldContain("the assisting nurse is already in another operation");
    }
}
