using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Gateway;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Appointments;
using HyFib.HealthCare360.Modules.Scheduling.Features.Portal;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.FrontOfficeTestKit;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A booking moved before its online payment went through (FO-6). The gateway can still take money on its orders (a
/// checkout left open, a UPI request approved late): they go with it to the new booking, so a payment on one pays the
/// booking the patient has, or is refunded as a second payment. A payment that reached the old booking all the same, which
/// the new one does not carry, is refunded: the new booking's bill would never use it.
/// </summary>
public sealed class RescheduledPaymentOrderTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Moving_an_unpaid_booking_hands_its_open_gateway_orders_to_the_new_booking()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (patient, _) = await RegisterAsync(desk, "Jayanthi");
        var slots = await FreeSlotsAsync(desk, doctor, daysAhead: 23, count: 2);
        var old = await BookAsync(desk, patient.Id, doctor, slots[0].StartsAt);
        var (first, second) = ("order_" + Letters(12), "order_" + Letters(12));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            // The patient started the online payment twice and paid neither yet.
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var booking = await db.Set<Appointment>().IgnoreQueryFilters().SingleAsync(a => a.Id == old.Id, Ct);
            booking.AttachPaymentOrder("training", first, DateTimeOffset.UtcNow.AddMinutes(-20));
            booking.AttachPaymentOrder("training", second, DateTimeOffset.UtcNow.AddMinutes(-10));
            await db.SaveChangesAsync(Ct);
        }

        var moved = await desk.PostAsync<AppointmentDetail>($"/api/v1/scheduling/appointments/{old.Id}/reschedule",
            new RescheduleAppointmentRequest(slots[1].StartsAt, null, null, "Patient asked for a later day"));

        (await AppointmentAsync(server, old.Id)).ShouldSatisfyAllConditions(
            a => a.Status.ShouldBe(AppointmentStatus.Rescheduled),
            a => a.GatewayOrderId.ShouldBeNull("a payment on it now finds the new booking"));
        moved.GatewayOrderId.ShouldBeNull("the new booking starts its own payment, at its own fee");
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var orders = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<ReplacedPaymentOrder>().IgnoreQueryFilters().AsNoTracking()
                .Where(o => o.OrderId == first || o.OrderId == second)
                .ToListAsync(Ct);
            orders.Select(o => o.OrderId).ShouldBe([first, second], ignoreOrder: true);
            orders.ShouldAllBe(o => o.AppointmentId == moved.Id && o.GatewayPaymentId == null);
        }
    }

    [Fact]
    public async Task A_payment_recorded_on_a_booking_after_it_moved_is_refunded_when_the_new_booking_does_not_carry_it()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (patient, _) = await RegisterAsync(desk, "Pankajam");
        var slots = await FreeSlotsAsync(desk, doctor, daysAhead: 24, count: 2);
        var old = await BookAsync(desk, patient.Id, doctor, slots[0].StartsAt);
        var moved = await desk.PostAsync<AppointmentDetail>($"/api/v1/scheduling/appointments/{old.Id}/reschedule",
            new RescheduleAppointmentRequest(slots[1].StartsAt, null, null, null));
        var paymentId = "pay_" + Letters(14);

        await using (var scope = server.Services.CreateAsyncScope())
        {
            // The gateway's word on the old booking's payment, as an earlier version could record it after the move.
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await scope.ServiceProvider.GetRequiredService<AdvanceService>().SyncAppointmentAsync(
                new AppointmentPrepayment(old.Id, old.Number, patient.Id, old.FacilityId, old.FeeAmount, "training", "order_" + Letters(12), paymentId,
                    DateTimeOffset.UtcNow.AddMinutes(-5)),
                Ct);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var advance = await db.Set<PatientAdvance>().IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.GatewayPaymentId == paymentId, Ct);
            var refund = await db.Set<Refund>().IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.AdvanceId == advance.Id, Ct);
            refund.ShouldSatisfyAllConditions(
                r => r.Status.ShouldBe(RefundStatus.Requested),
                r => r.Amount.ShouldBe(advance.Amount),
                r => r.Reason.ShouldContain($"was rescheduled to {moved.Number}"));
        }
    }

    [Fact]
    public async Task The_checkout_left_open_on_a_moved_booking_pays_the_new_booking_by_its_webhook()
    {
        await using var gateway = await BookingPaidTwiceTests.PaymentsToSimulatorAsync(server);
        var (portal, booked, order) = await PortalBookingStartedAsync("Sivakami", daysAhead: 11);
        var moved = await MoveAsync(booked.Id, daysAhead: 12);

        // The patient pays the checkout still open on their phone, after the desk moved the booking.
        var payment = await PayAsync(order);
        (await DeliverAsync(OrderPaid(order, payment))).ShouldBe(new WebhookAck(true));

        var now = await AppointmentAsync(server, moved.Id);
        (now.PaymentStatus, now.GatewayOrderId, now.GatewayPaymentId).ShouldBe((AppointmentPaymentStatus.PaidOnline, order, payment));
        (await AppointmentAsync(server, booked.Id)).GatewayPaymentId.ShouldBeNull("the payment is the new booking's, not the moved one's");
        (await portal.GetAsync<List<PortalAppointment>>("/api/v1/portal/appointments")).Single(a => a.Id == moved.Id).PaymentStatus
            .ShouldBe(AppointmentPaymentStatus.PaidOnline);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var advance = await db.Set<PatientAdvance>().IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.GatewayPaymentId == payment, Ct);
        (await db.Set<Refund>().IgnoreQueryFilters().AnyAsync(r => r.AdvanceId == advance.Id, Ct)).ShouldBeFalse("it paid the booking, nothing to refund");
    }

    [Fact]
    public async Task Checking_the_payment_of_a_moved_booking_answers_for_the_booking_it_was_moved_to()
    {
        await using var gateway = await BookingPaidTwiceTests.PaymentsToSimulatorAsync(server);
        var (portal, booked, order) = await PortalBookingStartedAsync("Thangam", daysAhead: 13);
        var moved = await MoveAsync(booked.Id, daysAhead: 14);
        var payment = await PayAsync(order);

        // The portal comes back to the booking it opened the checkout from: it is told the payment went through, for the
        // booking the patient now has, not "no online payment was started" (which would have them pay again).
        var answer = await portal.PostAsync<PortalAppointment>($"/api/v1/portal/appointments/{booked.Id}/payment/verify");
        (answer.Id, answer.PaymentStatus).ShouldBe((moved.Id, AppointmentPaymentStatus.PaidOnline));
        (await AppointmentAsync(server, moved.Id)).GatewayPaymentId.ShouldBe(payment);
    }

    [Fact]
    public async Task Money_that_reaches_a_booking_already_missed_is_asked_back()
    {
        await using var gateway = await BookingPaidTwiceTests.PaymentsToSimulatorAsync(server);
        var (_, booked, order) = await PortalBookingStartedAsync("Sornam", daysAhead: 15);
        var moved = await MoveAsync(booked.Id, daysAhead: 16);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            // The patient never came: the new booking is a no-show before the checkout left open was paid.
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Appointment>().IgnoreQueryFilters().Where(a => a.Id == moved.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, AppointmentStatus.NoShow), Ct);
        }

        var payment = await PayAsync(order);
        (await DeliverAsync(OrderPaid(order, payment))).ShouldBe(new WebhookAck(true));

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var advance = await db.Set<PatientAdvance>().IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.GatewayPaymentId == payment, Ct);
            var refund = await db.Set<Refund>().IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.AdvanceId == advance.Id, Ct);
            refund.ShouldSatisfyAllConditions(
                r => r.Status.ShouldBe(RefundStatus.Requested, "a second person approves it, and may keep the money on account"),
                r => r.Amount.ShouldBe(advance.Amount),
                r => r.Reason.ShouldContain("after it was marked a no-show"));
        }
    }

    private const string SimulatorSecret = "integration-test-simulator-key";

    /// <summary>A patient's portal booking, paid online, whose checkout the patient opened and has not paid yet.</summary>
    private async Task<(ApiClient Portal, PortalAppointment Booked, string OrderId)> PortalBookingStartedAsync(string firstName, int daysAhead)
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (patient, phone) = await RegisterAsync(desk, firstName);
        var slot = (await FreeSlotsAsync(desk, doctor, daysAhead)).Single();
        var portal = await server.SignInToPortalAsync(phone);
        var booked = await portal.PostAsync<PortalBookingResult>("/api/v1/portal/appointments", new PortalBookAppointmentRequest(
            patient.Id, doctor, slot.StartsAt, AppointmentVisitType.New, IsTelehealth: false, "Knee pain", PayOnline: true));
        var order = booked.Payment.ShouldNotBeNull("the training gateway takes online payments").OrderId;
        await BookingPaidTwiceTests.SetSimulatorAsync(server, order, SimulatorTransactionStatus.Created);
        return (portal, booked.Appointment, order);
    }

    /// <summary>The desk moves the booking to another day, before its payment went through.</summary>
    private async Task<AppointmentDetail> MoveAsync(Guid appointmentId, int daysAhead)
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var slot = (await FreeSlotsAsync(desk, await DoctorIdAsync(server), daysAhead)).Single();
        return await desk.PostAsync<AppointmentDetail>($"/api/v1/scheduling/appointments/{appointmentId}/reschedule",
            new RescheduleAppointmentRequest(slot.StartsAt, null, null, "Patient asked for another day"));
    }

    /// <summary>The patient pays the order on the training gateway; the payment the gateway took.</summary>
    private async Task<string> PayAsync(string orderId)
    {
        await BookingPaidTwiceTests.SetSimulatorAsync(server, orderId, SimulatorTransactionStatus.Captured);
        await using var scope = server.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<SimulatorTransaction>().AsNoTracking()
            .Where(t => t.ExternalId == orderId)
            .Select(t => t.PaymentId)
            .SingleAsync(Ct)).ShouldNotBeNull();
    }

    /// <summary>Razorpay's <c>order.paid</c> event for a payment on an order.</summary>
    private static string OrderPaid(string orderId, string paymentId) => new JsonObject
    {
        ["entity"] = "event",
        ["event"] = "order.paid",
        ["payload"] = new JsonObject
        {
            ["payment"] = new JsonObject { ["entity"] = new JsonObject { ["id"] = paymentId, ["order_id"] = orderId, ["status"] = "captured" } },
            ["order"] = new JsonObject { ["entity"] = new JsonObject { ["id"] = orderId, ["status"] = "paid" } },
        },
    }.ToJsonString();

    private async Task<WebhookAck?> DeliverAsync(string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/webhooks/payment-gateway")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Razorpay-Signature", Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(SimulatorSecret), Encoding.UTF8.GetBytes(body))));
        request.Headers.Add("X-Razorpay-Event-Id", "evt" + Guid.NewGuid().ToString("N")[..20]);
        using var response = await server.Anonymous(ownAddress: true).Http.SendAsync(request, Ct);
        return response.StatusCode == HttpStatusCode.Unauthorized ? null : await ApiClient.ReadAsync<WebhookAck>(response, HttpMethod.Post, "webhook");
    }
}
