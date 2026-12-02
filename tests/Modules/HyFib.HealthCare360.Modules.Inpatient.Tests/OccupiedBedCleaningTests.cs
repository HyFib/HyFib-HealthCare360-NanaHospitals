using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>
/// A bed a patient is in is not sent for cleaning (IP-2, review of 2 December 2026): the discharge, transfer or cancellation
/// of the stay releases it. A bed that was sent for cleaning with its patient in it, before that was refused, is still
/// released by its stay, and is not returned to service while it is the stay's bed.
/// </summary>
public sealed class OccupiedBedCleaningTests
{
    private static readonly DateTimeOffset Now = IndiaClock.AtLocal(new DateOnly(2026, 12, 2), new TimeOnly(10, 0));

    private static Bed NewBed(BedStatus status = BedStatus.Vacant) =>
        new() { FacilityId = Guid.NewGuid(), WardId = Guid.NewGuid(), Label = "GWM-07", Status = status };

    [Fact]
    public void An_occupied_bed_is_not_sent_for_cleaning()
    {
        var bed = NewBed();
        var stay = Guid.NewGuid();
        bed.Occupy(stay, Guid.NewGuid(), Now).IsSuccess.ShouldBeTrue();

        var refused = bed.MarkForCleaning("Spill on the mattress", Now.AddHours(1));

        refused.Error!.Code.ShouldBe("bed.occupied");
        refused.Error.Message.ShouldContain("GWM-07");
        (bed.Status, bed.CurrentAdmissionId, bed.StatusChangedAt).ShouldBe((BedStatus.Occupied, stay, Now));
    }

    [Theory]
    [InlineData(BedStatus.Vacant)]
    [InlineData(BedStatus.Blocked)]
    [InlineData(BedStatus.Maintenance)]
    public void A_bed_no_patient_is_in_is_sent_for_cleaning(BedStatus status)
    {
        var bed = NewBed(status);

        bed.MarkForCleaning("Cleaning requested", Now).IsSuccess.ShouldBeTrue();

        (bed.Status, bed.CurrentAdmissionId).ShouldBe((BedStatus.Cleaning, (Guid?)null));
    }

    [Fact]
    public void The_stay_releases_a_bed_sent_for_cleaning_with_its_patient_in_it()
    {
        var stay = Guid.NewGuid();
        var bed = NewBed(BedStatus.Cleaning);
        bed.CurrentAdmissionId = stay;

        bed.Release("Cleaning after discharge", Now, Guid.NewGuid()).Error!.Code.ShouldBe("bed.other_stay", "another stay does not release it");
        bed.Release("Cleaning after discharge", Now, stay).IsSuccess.ShouldBeTrue();

        (bed.Status, bed.CurrentAdmissionId).ShouldBe((BedStatus.Cleaning, (Guid?)null));
    }

    [Fact]
    public void A_stay_does_not_release_a_bed_another_patient_is_in_now()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var bed = NewBed();
        bed.Occupy(second, Guid.NewGuid(), Now).IsSuccess.ShouldBeTrue();

        // The first stay, whose patient the bed was sent for cleaning with before that was refused, ends now: the second
        // patient's bed is left as it is.
        bed.Release("Cleaning after discharge", Now.AddHours(2), first).Error!.Code.ShouldBe("bed.other_stay");
        (bed.Status, bed.CurrentAdmissionId).ShouldBe((BedStatus.Occupied, (Guid?)second));
    }

    [Fact]
    public void A_bed_still_the_bed_of_a_stay_is_not_returned_to_service_by_its_cleaning()
    {
        var stay = Guid.NewGuid();
        var bed = NewBed(BedStatus.Cleaning);
        bed.CurrentAdmissionId = stay;

        bed.CompleteCleaning(Now).Error!.Code.ShouldBe("bed.in_use");
        bed.Status.ShouldBe(BedStatus.Cleaning);

        bed.Release("Cleaning after transfer", Now, stay).IsSuccess.ShouldBeTrue();
        bed.CompleteCleaning(Now.AddMinutes(40)).IsSuccess.ShouldBeTrue();
        bed.Status.ShouldBe(BedStatus.Vacant);
    }
}
