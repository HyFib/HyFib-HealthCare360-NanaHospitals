using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Support;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.BloodBank;

/// <summary>
/// A blood request made from a doctor's EMR order tells the EMR how far its line has got: In progress when the first unit is
/// issued, and completed, with the request as the line's reference, when the last of the units requested is issued.
/// </summary>
public sealed class BloodRequestOrderTests
{
    private static BloodRequest Request(int units, bool fromEmr = true) => new()
    {
        FacilityId = Guid.CreateVersion7(),
        RequestNumber = "NHBR260000007",
        PatientId = Guid.CreateVersion7(),
        OrderItemId = fromEmr ? Guid.CreateVersion7() : null,
        ComponentType = BloodComponentType.PRBC,
        UnitsRequested = units,
        UnitsReserved = units,
        Status = BloodRequestStatus.Ready,
    };

    [Fact]
    public void The_first_unit_issued_puts_the_line_in_progress_and_the_last_completes_it()
    {
        var request = Request(units: 3);

        request.OnUnitIssued(wasReserved: true, TestData.Now);
        var started = request.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ServiceOrderStarted>();
        (started.OrderItemId, started.PatientId, started.StartedAt).ShouldBe((request.OrderItemId!.Value, request.PatientId, TestData.Now));

        request.OnUnitIssued(wasReserved: true, TestData.Now.AddMinutes(30));
        request.DomainEvents.Count.ShouldBe(1, "a unit between the first and the last changes nothing in the EMR");

        request.OnUnitIssued(wasReserved: true, TestData.Now.AddHours(2));
        request.Status.ShouldBe(BloodRequestStatus.Issued);
        var completed = request.DomainEvents.Last().ShouldBeOfType<ServiceOrderCompleted>();
        (completed.OrderItemId, completed.PatientId, completed.CompletedAt, completed.Reference)
            .ShouldBe((request.OrderItemId!.Value, request.PatientId, TestData.Now.AddHours(2), request.Id.ToString()));
        request.DomainEvents.Count.ShouldBe(2);
    }

    [Fact]
    public void A_single_unit_request_completes_its_line_when_the_unit_is_issued()
    {
        // FFP, platelets and cryoprecipitate go out without a cross-match: the issue alone marks the work.
        var request = Request(units: 1);
        request.ComponentType = BloodComponentType.FFP;

        request.OnUnitIssued(wasReserved: false, TestData.Now);

        request.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ServiceOrderCompleted>().Reference.ShouldBe(request.Id.ToString());
    }

    [Fact]
    public void A_unit_returned_unused_leaves_a_completed_line_completed()
    {
        var request = Request(units: 2);
        request.OnUnitIssued(wasReserved: true, TestData.Now);
        request.OnUnitIssued(wasReserved: true, TestData.Now.AddMinutes(20));
        request.ClearDomainEvents();

        request.OnUnitReturned();

        request.Status.ShouldBe(BloodRequestStatus.PartiallyIssued, "the blood bank may issue it again");
        request.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_request_not_made_from_an_emr_order_tells_the_emr_nothing()
    {
        var request = Request(units: 2, fromEmr: false);

        request.OnUnitIssued(wasReserved: true, TestData.Now);
        request.OnUnitIssued(wasReserved: true, TestData.Now.AddMinutes(20));

        request.Status.ShouldBe(BloodRequestStatus.Issued);
        request.DomainEvents.ShouldBeEmpty();
    }
}
