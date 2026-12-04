using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Support;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Ot;

/// <summary>
/// A case signed in for one slot and moved to another starts the WHO checklist again, as a postponement does: the old Sign-in
/// no longer stands, so it no longer holds the stay's discharge (TheatreDischargeHolds).
/// </summary>
public sealed class RescheduleChecklistTests
{
    private static readonly Guid Theatre = Guid.CreateVersion7();

    [Theory]
    [InlineData(false, 24)]
    [InlineData(true, 0)]
    public void Moving_a_signed_in_case_to_another_slot_or_theatre_clears_its_checklist(bool otherTheatre, int laterHours)
    {
        var booking = SignedIn();

        booking.Schedule(otherTheatre ? Guid.CreateVersion7() : Theatre, TestData.Now.AddHours(1 + laterHours), TestData.Now.AddHours(2 + laterHours),
            TestData.Now).IsSuccess.ShouldBeTrue();

        booking.SignInCompletedAt.ShouldBeNull();
        booking.InRoomAt.ShouldBeNull();
        booking.Status.ShouldBe(SurgeryStatus.Scheduled);
    }

    [Fact]
    public void Scheduling_the_same_slot_again_keeps_the_sign_in()
    {
        var booking = SignedIn();

        booking.Schedule(Theatre, TestData.Now.AddHours(1), TestData.Now.AddHours(3), TestData.Now).IsSuccess.ShouldBeTrue();

        booking.SignInCompletedAt.ShouldNotBeNull();
    }

    private static SurgeryBooking SignedIn()
    {
        var booking = TestData.NewBooking();
        booking.Schedule(Theatre, TestData.Now.AddHours(1), TestData.Now.AddHours(2), TestData.Now).IsSuccess.ShouldBeTrue();
        booking.InRoomAt = TestData.Now;
        booking.SignInCompletedAt = TestData.Now;
        return booking;
    }
}
