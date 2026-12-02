using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Appointments;
using HyFib.HealthCare360.Modules.Scheduling.Features.Waitlist;
using HyFib.HealthCare360.Modules.Scheduling.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.FrontOfficeTestKit;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Merging a duplicate record moves its appointments and waitlist requests to the record kept (FO-2): left behind, the
/// duplicate's booking could not be checked in (<c>patient.merged</c>), a prepaid one vanished from the portal, and its
/// reminders went on. The patient never holds two bookings at one time, nor waits twice for one doctor.
/// </summary>
public sealed class BookingsFollowMergeTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_duplicates_bookings_and_requests_move_and_a_second_booking_at_the_same_time_is_cancelled()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (duplicate, _) = await RegisterAsync(desk, "Gowri");
        var (kept, _) = await RegisterAsync(desk, "Gowri");
        var slots = await FreeSlotsAsync(desk, doctor, daysAhead: 15, count: 2);
        var keptBooking = await BookAsync(desk, kept.Id, doctor, slots[0].StartsAt);
        var clashing = await BookAsync(desk, duplicate.Id, doctor, slots[0].StartsAt, overbook: true);
        var later = await BookAsync(desk, duplicate.Id, doctor, slots[1].StartsAt);
        var from = DateOnly.FromDateTime(slots[1].StartsAt.UtcDateTime).AddDays(2);
        var keptWaits = await desk.PostAsync<WaitlistEntryDto>("/api/v1/scheduling/waitlist",
            new AddToWaitlistRequest(kept.Id, doctor, from, from.AddDays(5), PreferredSession.Any, false, AppointmentChannel.Phone, null));
        var duplicateWaits = await desk.PostAsync<WaitlistEntryDto>("/api/v1/scheduling/waitlist",
            new AddToWaitlistRequest(duplicate.Id, doctor, from, from.AddDays(5), PreferredSession.Any, false, AppointmentChannel.Phone, null));

        await MakerChecker.MergeAsync(
            await server.SignInAsync(Users.MrdOfficer), await server.SignInAsync(Users.MrdVerifier), duplicate.Id, kept.Id, "Registered twice");

        // The second booking at the same time is the duplicate's: cancelled, as a duplicate booking, and now the kept record's.
        var cancelled = await AppointmentAsync(server, clashing.Id);
        cancelled.ShouldSatisfyAllConditions(
            a => a.PatientId.ShouldBe(kept.Id),
            a => a.Status.ShouldBe(AppointmentStatus.Cancelled),
            a => a.CancelReasonCode.ShouldBe(CancellationReason.Duplicate),
            a => a.CancelledBy.ShouldBe(CancellationSource.System),
            a => a.CancelReason.ShouldBe(PatientsMergedHandler.CancelledReason));
        (await AppointmentAsync(server, keptBooking.Id)).Status.ShouldBe(AppointmentStatus.Booked, "the kept record's own booking stands");

        // The other moves as it is, and is the kept record's to check in, cancel or move.
        var moved = await AppointmentAsync(server, later.Id);
        (moved.PatientId, moved.Status).ShouldBe((kept.Id, AppointmentStatus.Booked));
        var keptList = await desk.GetAsync<PagedResult<AppointmentListItem>>($"/api/v1/scheduling/appointments?patientId={kept.Id}&pageSize=50");
        keptList.Items.Select(a => a.Id).ShouldBe([keptBooking.Id, clashing.Id, later.Id], ignoreOrder: true);
        await desk.PostAsync<AppointmentDetail>($"/api/v1/scheduling/appointments/{later.Id}/confirm");

        // The patient waits once for the doctor: the duplicate's request goes.
        var closed = await WaitlistEntryAsync(server, duplicateWaits.Id);
        (closed.PatientId, closed.Status).ShouldBe((kept.Id, WaitlistStatus.Cancelled));
        (await WaitlistEntryAsync(server, keptWaits.Id)).Status.ShouldBe(WaitlistStatus.Waiting);

        var moves = await AuditAsync(kept.Id, PatientsMergedHandler.BookingsMovedAction);
        moves.ShouldHaveSingleItem().EntityId.ShouldBe(duplicate.Id.ToString());
    }

    [Fact]
    public async Task When_only_the_duplicates_booking_was_paid_online_the_kept_records_booking_at_that_time_is_cancelled()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (duplicate, _) = await RegisterAsync(desk, "Lalitha");
        var (kept, _) = await RegisterAsync(desk, "Lalitha");
        var slot = (await FreeSlotsAsync(desk, doctor, daysAhead: 16)).Single();
        var keptBooking = await BookAsync(desk, kept.Id, doctor, slot.StartsAt);
        var paid = await BookAsync(desk, duplicate.Id, doctor, slot.StartsAt, overbook: true);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            // As the gateway would have it: the duplicate's booking paid online.
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Appointment>().Where(a => a.Id == paid.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.PaymentStatus, AppointmentPaymentStatus.PaidOnline)
                    .SetProperty(a => a.GatewayOrderId, "order_" + Letters(10))
                    .SetProperty(a => a.GatewayPaymentId, "pay_" + Letters(10))
                    .SetProperty(a => a.AmountPaid, 500m)
                    .SetProperty(a => a.PaidAt, DateTimeOffset.UtcNow), Ct);
        }

        await MakerChecker.MergeAsync(
            await server.SignInAsync(Users.MrdOfficer), await server.SignInAsync(Users.MrdVerifier), duplicate.Id, kept.Id, "Registered twice");

        (await AppointmentAsync(server, keptBooking.Id)).ShouldSatisfyAllConditions(
            a => a.Status.ShouldBe(AppointmentStatus.Cancelled, "the paid booking stays, so the patient is not refunded and charged again"),
            a => a.CancelReasonCode.ShouldBe(CancellationReason.Duplicate));
        var stays = await AppointmentAsync(server, paid.Id);
        (stays.PatientId, stays.Status, stays.PaymentStatus).ShouldBe((kept.Id, AppointmentStatus.Booked, AppointmentPaymentStatus.PaidOnline));
    }

    private async Task<List<AuditEvent>> AuditAsync(Guid patientId, string action)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.PatientId == patientId && e.Action == action)
            .ToListAsync(Ct);
    }
}
