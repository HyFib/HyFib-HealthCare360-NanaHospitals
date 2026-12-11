using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Support;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.BloodBank;

/// <summary>
/// A blood request made from a doctor's EMR order tells the EMR how far its line has got: In progress when the first unit is
/// issued, and completed, with the request as the line's reference, when the last of the units requested is issued or the blood
/// bank closes the request with some of them issued. A request cancelled with none issued withdraws its line.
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
    public void Cancelling_a_request_with_no_unit_issued_withdraws_its_line_with_the_reason()
    {
        var request = Request(units: 2);

        request.Cancel(" Duplicate request ", TestData.Now).IsSuccess.ShouldBeTrue();

        (request.Status, request.CancelReason, request.ClosedAt, request.UnitsReserved)
            .ShouldBe((BloodRequestStatus.Cancelled, "Duplicate request", (DateTimeOffset?)TestData.Now, 0));
        var withdrawn = request.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ServiceOrderWithdrawn>();
        (withdrawn.OrderItemId, withdrawn.PatientId, withdrawn.Reason)
            .ShouldBe((request.OrderItemId!.Value, request.PatientId, "Blood request cancelled: Duplicate request"));
    }

    [Fact]
    public void A_request_part_of_which_was_issued_is_closed_not_cancelled_and_completes_its_line()
    {
        var request = Request(units: 3);
        request.OnUnitIssued(wasReserved: true, TestData.Now);
        request.ClearDomainEvents();

        request.Cancel("Bleeding stopped", TestData.Now).Error!.Code.ShouldBe("bloodbank.request_partly_issued");
        request.DomainEvents.ShouldBeEmpty();

        // The blood bank closes it: the unit issued stays on it, those reserved no longer do, and the line is done.
        request.Close(" Bleeding stopped ", TestData.Now.AddHours(3)).IsSuccess.ShouldBeTrue();
        (request.Status, request.IsOpen, request.CancelReason, request.ClosedAt, request.UnitsIssued, request.UnitsReserved)
            .ShouldBe((BloodRequestStatus.Closed, false, "Bleeding stopped", (DateTimeOffset?)TestData.Now.AddHours(3), 1, 0));
        var completed = request.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ServiceOrderCompleted>();
        (completed.OrderItemId, completed.PatientId, completed.CompletedAt, completed.Reference)
            .ShouldBe((request.OrderItemId!.Value, request.PatientId, TestData.Now.AddHours(3), request.Id.ToString()));

        // Nothing more happens to it: it is neither closed nor cancelled again, and the EMR is told nothing more.
        request.Close("Again", TestData.Now.AddHours(4)).Error!.Code.ShouldBe("bloodbank.request_closed");
        request.Cancel("Again", TestData.Now.AddHours(4)).Error!.Code.ShouldBe("bloodbank.request_closed");
        request.DomainEvents.Count.ShouldBe(1);
    }

    [Fact]
    public void Only_an_open_request_with_a_unit_issued_is_closed()
    {
        var untouched = Request(units: 2);
        untouched.Close("No longer needed", TestData.Now).Error!.Code.ShouldBe("bloodbank.request_not_issued");

        var issued = Request(units: 1);
        issued.OnUnitIssued(wasReserved: true, TestData.Now);
        issued.Close("No longer needed", TestData.Now).Error!.Code.ShouldBe("bloodbank.request_closed");

        // A unit sent back unused reopens a request fully issued: with one still out, the blood bank may close it for good.
        var returned = Request(units: 2);
        returned.OnUnitIssued(wasReserved: true, TestData.Now);
        returned.OnUnitIssued(wasReserved: true, TestData.Now.AddMinutes(20));
        returned.OnUnitReturned();
        returned.Close("Hb 9.8 after the first unit", TestData.Now.AddHours(1)).IsSuccess.ShouldBeTrue();
        (returned.Status, returned.UnitsIssued).ShouldBe((BloodRequestStatus.Closed, 1));
    }

    [Fact]
    public void A_closed_request_stays_closed_whatever_becomes_of_its_units()
    {
        var request = Request(units: 3);
        request.OnUnitIssued(wasReserved: true, TestData.Now);
        request.Close("Patient transferred out", TestData.Now.AddHours(1)).IsSuccess.ShouldBeTrue();

        // The unit comes back unused, and a reservation it no longer has is let go: the request does not reopen.
        request.OnUnitReturned();
        request.OnReservationReleased();
        request.OnReservationsReleased();

        (request.Status, request.UnitsIssued, request.ClosedAt).ShouldBe((BloodRequestStatus.Closed, 0, (DateTimeOffset?)TestData.Now.AddHours(1)));
        request.EnsureOpen().Error!.Code.ShouldBe("bloodbank.request_closed");
    }

    [Fact]
    public void A_request_not_made_from_an_emr_order_tells_the_emr_nothing()
    {
        var request = Request(units: 2, fromEmr: false);

        request.OnUnitIssued(wasReserved: true, TestData.Now);
        request.OnUnitIssued(wasReserved: true, TestData.Now.AddMinutes(20));

        request.Status.ShouldBe(BloodRequestStatus.Issued);
        request.DomainEvents.ShouldBeEmpty();

        var closed = Request(units: 2, fromEmr: false);
        closed.OnUnitIssued(wasReserved: true, TestData.Now);
        closed.Close("No longer needed", TestData.Now).IsSuccess.ShouldBeTrue();
        closed.DomainEvents.ShouldBeEmpty();

        var cancelled = Request(units: 2, fromEmr: false);
        cancelled.Cancel("Requested by mistake", TestData.Now).IsSuccess.ShouldBeTrue();
        cancelled.DomainEvents.ShouldBeEmpty();
    }
}
