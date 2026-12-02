using HyFib.HealthCare360.Modules.Scheduling.Domain;
using static HyFib.HealthCare360.Modules.Scheduling.Tests.TestSchedules;

namespace HyFib.HealthCare360.Modules.Scheduling.Tests;

/// <summary>
/// A booking moved before its online payment went through (FO-6): the gateway can still take money on the orders it had
/// (a checkout left open, a UPI request approved late). They go with it to the booking that replaces it, so that money
/// pays the booking the patient has, or is a second payment refunded, and never stays on the booking that moved.
/// </summary>
public sealed class RescheduleOpenOrdersTests
{
    private static readonly DateTimeOffset Start = Ist(Monday, 10, 0);
    private static readonly DateTimeOffset Opened = Start.AddDays(-3);
    private static readonly DateTimeOffset Moved = Start.AddDays(-2);

    [Fact]
    public void An_unpaid_booking_hands_its_open_orders_to_the_booking_that_replaces_it()
    {
        var old = Booked(Start, AppointmentChannel.Portal);
        old.AttachPaymentOrder("razorpay", "order_A", Opened);
        old.AttachPaymentOrder("razorpay", "order_B", Opened.AddMinutes(5));
        var replacement = Booked(Start.AddDays(1), AppointmentChannel.Portal);

        old.MarkRescheduled(replacement, null, null, Moved).IsSuccess.ShouldBeTrue();

        old.GatewayOrderId.ShouldBeNull("the open order is the replacement's now: a payment on it pays the replacement");
        old.ReplacedOrders.ShouldBeEmpty();
        replacement.GatewayOrderId.ShouldBeNull("the replacement starts a payment of its own, at its own fee");
        replacement.PaymentStatus.ShouldBe(AppointmentPaymentStatus.Unpaid);
        replacement.ReplacedOrders.Select(o => o.OrderId).ShouldBe(["order_A", "order_B"], ignoreOrder: true);
        replacement.ReplacedOrders.ShouldAllBe(o => o.AppointmentId == replacement.Id && o.FacilityId == old.FacilityId && o.GatewayPaymentId == null);
        replacement.ReplacedOrders.Single(o => o.OrderId == "order_B").ShouldSatisfyAllConditions(
            o => o.Provider.ShouldBe("razorpay"),
            o => o.ReplacedAt.ShouldBe(Moved));
    }

    [Fact]
    public void Money_taken_later_on_the_old_bookings_order_pays_the_replacement()
    {
        var old = Booked(Start, AppointmentChannel.Portal);
        old.AttachPaymentOrder("razorpay", "order_A", Opened);
        var replacement = Booked(Start.AddDays(1), AppointmentChannel.Portal);
        old.MarkRescheduled(replacement, null, null, Moved);
        replacement.ClearDomainEvents();

        var taken = replacement.TakeReplacedOrderPayment(replacement.ReplacedOrders.Single(), "pay_A", 600m, Moved.AddMinutes(3), Moved.AddMinutes(4));

        taken.Value.ShouldBe(ReplacedOrderPayment.PaidTheBooking);
        replacement.ShouldSatisfyAllConditions(
            b => b.PaymentStatus.ShouldBe(AppointmentPaymentStatus.PaidOnline),
            b => b.GatewayOrderId.ShouldBe("order_A"),
            b => b.GatewayPaymentId.ShouldBe("pay_A"),
            b => b.Status.ShouldBe(AppointmentStatus.Confirmed));
        replacement.DomainEvents.OfType<AppointmentPaymentCaptured>().ShouldHaveSingleItem().AppointmentId.ShouldBe(replacement.Id);
    }

    [Fact]
    public void Money_taken_on_the_old_order_after_the_replacement_was_paid_is_a_second_payment()
    {
        var old = Booked(Start, AppointmentChannel.Portal);
        old.AttachPaymentOrder("razorpay", "order_A", Opened);
        var replacement = Booked(Start.AddDays(1), AppointmentChannel.Portal);
        old.MarkRescheduled(replacement, null, null, Moved);
        replacement.AttachPaymentOrder("razorpay", "order_C", Moved.AddMinutes(1));
        replacement.MarkPaidOnline("order_C", "pay_C", 700m, Moved.AddMinutes(2));
        replacement.ClearDomainEvents();

        var taken = replacement.TakeReplacedOrderPayment(
            replacement.ReplacedOrders.Single(o => o.OrderId == "order_A"), "pay_A", 600m, Moved.AddMinutes(3), Moved.AddMinutes(4));

        taken.Value.ShouldBe(ReplacedOrderPayment.PaidTwice);
        replacement.GatewayPaymentId.ShouldBe("pay_C");
        replacement.DomainEvents.OfType<AppointmentPaidTwice>().ShouldHaveSingleItem().GatewayPaymentId.ShouldBe("pay_A");
    }

    [Fact]
    public void An_order_a_second_payment_was_found_on_stays_with_the_booking_that_moved()
    {
        var old = Booked(Start, AppointmentChannel.Portal);
        old.AttachPaymentOrder("razorpay", "order_A", Opened);
        old.AttachPaymentOrder("razorpay", "order_B", Opened.AddMinutes(5));
        old.ReplacedOrders.Single().GatewayPaymentId = "pay_A";
        var replacement = Booked(Start.AddDays(1), AppointmentChannel.Portal);

        old.MarkRescheduled(replacement, null, null, Moved);

        old.ReplacedOrders.ShouldHaveSingleItem().OrderId.ShouldBe("order_A", "its payment is already recorded: history stays");
        replacement.ReplacedOrders.ShouldHaveSingleItem().OrderId.ShouldBe("order_B");
    }

    [Fact]
    public void A_paid_booking_hands_on_its_payment_as_before()
    {
        var old = Booked(Start, AppointmentChannel.Portal);
        old.AttachPaymentOrder("razorpay", "order_A", Opened);
        old.MarkPaidOnline("order_A", "pay_A", 600m, Opened.AddMinutes(1));
        var replacement = Booked(Start.AddDays(1), AppointmentChannel.Portal);

        old.MarkRescheduled(replacement, null, null, Moved);

        replacement.ShouldSatisfyAllConditions(
            b => b.PaymentStatus.ShouldBe(AppointmentPaymentStatus.PaidOnline),
            b => b.GatewayOrderId.ShouldBe("order_A"),
            b => b.GatewayPaymentId.ShouldBe("pay_A"),
            b => b.ReplacedOrders.ShouldBeEmpty());
        old.GatewayOrderId.ShouldBe("order_A", "the paid booking keeps its record of the order");
    }

    [Fact]
    public void A_booking_with_no_order_hands_on_nothing_and_keeps_pay_at_hospital()
    {
        var old = Booked(Start, AppointmentChannel.Portal);
        old.ChoosePayAtHospital();
        var replacement = Booked(Start.AddDays(1), AppointmentChannel.Portal);

        old.MarkRescheduled(replacement, null, null, Moved);

        replacement.ReplacedOrders.ShouldBeEmpty();
        replacement.PaymentStatus.ShouldBe(AppointmentPaymentStatus.PayAtHospital);
    }
}
