using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Appointments;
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
}
