using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Support;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Dialysis;

/// <summary>
/// A doctor's EMR order for dialysis on the dialysis board: sessions are booked for it up to the number ordered, its line in
/// the EMR goes In progress when the first session starts and is completed once the sessions ordered are done, and a
/// cancellation in the EMR closes it.
/// </summary>
public sealed class DialysisOrderTests
{
    private static DialysisOrder Order(int sessions = 3) => new()
    {
        FacilityId = Guid.CreateVersion7(),
        PatientId = Guid.CreateVersion7(),
        OrderItemId = Guid.CreateVersion7(),
        OrderNumber = "NHOR260000042",
        ServiceItemId = Guid.CreateVersion7(),
        ServiceName = "Haemodialysis session",
        SessionsOrdered = sessions,
        OrderedAt = TestData.Now,
        Status = DialysisOrderStatus.Open,
    };

    [Fact]
    public void Sessions_are_booked_for_an_order_up_to_the_number_ordered()
    {
        var order = Order(sessions: 3);

        order.CanBook(0).IsSuccess.ShouldBeTrue();
        order.CanBook(2).IsSuccess.ShouldBeTrue();
        var full = order.CanBook(3);
        full.Error!.Code.ShouldBe("dialysis.order_fully_booked");
        full.Error.Message.ShouldContain("All 3 session(s) ordered on NHOR260000042");
    }

    [Fact]
    public void The_first_session_started_puts_the_order_line_in_progress_once()
    {
        var order = Order();

        order.SessionStarted(TestData.Now);
        order.SessionStarted(TestData.Now.AddDays(2));

        order.StartedAt.ShouldBe(TestData.Now);
        var started = order.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ServiceOrderStarted>();
        (started.OrderItemId, started.PatientId, started.StartedAt).ShouldBe((order.OrderItemId, order.PatientId, TestData.Now));
        order.Status.ShouldBe(DialysisOrderStatus.Open, "sessions are still to be given");
    }

    [Fact]
    public void The_order_is_complete_once_the_sessions_ordered_are_done()
    {
        var order = Order(sessions: 2);

        order.SessionCompleted(1, "NHDS260000001", TestData.Now);
        order.Status.ShouldBe(DialysisOrderStatus.Open);
        order.DomainEvents.ShouldBeEmpty();

        order.SessionCompleted(2, "NHDS260000002", TestData.Now.AddDays(2));

        (order.Status, order.ClosedAt).ShouldBe((DialysisOrderStatus.Completed, TestData.Now.AddDays(2)));
        var completed = order.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ServiceOrderCompleted>();
        (completed.OrderItemId, completed.PatientId, completed.CompletedAt, completed.Reference)
            .ShouldBe((order.OrderItemId, order.PatientId, TestData.Now.AddDays(2), "NHDS260000002"));
        order.CanBook(0).Error!.Code.ShouldBe("dialysis.order_closed", "a further session needs a new order");
    }

    [Fact]
    public void A_cancelled_order_takes_no_booking_and_tells_the_emr_nothing_more()
    {
        var order = Order();

        order.Cancel("  Order cancelled: shifted to CAPD  ", TestData.Now).ShouldBeTrue();
        order.Cancel("Order cancelled: again", TestData.Now.AddHours(1)).ShouldBeFalse("only an open order is cancelled");

        (order.Status, order.CancelReason, order.ClosedAt).ShouldBe((DialysisOrderStatus.Cancelled, "Order cancelled: shifted to CAPD", TestData.Now));
        order.CanBook(0).Error!.Message.ShouldContain("was cancelled in the EMR");

        // A session running when the line was cancelled is still given and charged, but the line stays cancelled.
        order.SessionStarted(TestData.Now);
        order.SessionCompleted(3, "NHDS260000003", TestData.Now);
        order.DomainEvents.ShouldBeEmpty();
        order.Status.ShouldBe(DialysisOrderStatus.Cancelled);
    }

    [Fact]
    public void A_long_cancellation_reason_is_cut_to_what_the_order_keeps()
    {
        var order = Order();

        order.Cancel(new string('r', DialysisOrder.MaxCancelReason + 40), TestData.Now).ShouldBeTrue();

        order.CancelReason!.Length.ShouldBe(DialysisOrder.MaxCancelReason);
    }
}
