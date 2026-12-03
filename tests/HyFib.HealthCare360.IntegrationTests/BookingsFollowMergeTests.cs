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

    [Fact]
    public async Task A_kept_booking_already_checked_in_stays_and_an_offered_request_is_kept_over_a_waiting_one()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (duplicate, _) = await RegisterAsync(desk, "Chellammal");
        var (kept, _) = await RegisterAsync(desk, "Chellammal");
        var slot = (await FreeSlotsAsync(desk, doctor, daysAhead: 30)).Single();
        var checkedIn = await BookAsync(desk, kept.Id, doctor, slot.StartsAt);
        var paid = await BookAsync(desk, duplicate.Id, doctor, slot.StartsAt, overbook: true);
        var from = slot.Date.AddDays(2);
        var keptWaits = await desk.PostAsync<WaitlistEntryDto>("/api/v1/scheduling/waitlist",
            new AddToWaitlistRequest(kept.Id, doctor, from, from.AddDays(5), PreferredSession.Any, false, AppointmentChannel.Phone, null));
        var duplicateOffered = await desk.PostAsync<WaitlistEntryDto>("/api/v1/scheduling/waitlist",
            new AddToWaitlistRequest(duplicate.Id, doctor, from, from.AddDays(5), PreferredSession.Any, false, AppointmentChannel.Phone, null));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<Appointment>().IgnoreQueryFilters().Where(a => a.Id == checkedIn.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, AppointmentStatus.CheckedIn), Ct);
            await db.Set<Appointment>().IgnoreQueryFilters().Where(a => a.Id == paid.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.PaymentStatus, AppointmentPaymentStatus.PaidOnline), Ct);
            await db.Set<WaitlistEntry>().IgnoreQueryFilters().Where(w => w.Id == duplicateOffered.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, WaitlistStatus.Offered), Ct);
        }

        await MakerChecker.MergeAsync(
            await server.SignInAsync(Users.MrdOfficer), await server.SignInAsync(Users.MrdVerifier), duplicate.Id, kept.Id, "Registered twice");

        // The patient is already at the hospital for the kept booking: the duplicate's goes, though it was paid online.
        (await AppointmentAsync(server, checkedIn.Id)).Status.ShouldBe(AppointmentStatus.CheckedIn);
        (await AppointmentAsync(server, paid.Id)).Status.ShouldBe(AppointmentStatus.Cancelled);

        // A slot was offered on the duplicate's request: that one stays, and the kept record's, still waiting, goes.
        (await WaitlistEntryAsync(server, duplicateOffered.Id)).ShouldSatisfyAllConditions(
            w => w.Status.ShouldBe(WaitlistStatus.Offered),
            w => w.PatientId.ShouldBe(kept.Id));
        (await WaitlistEntryAsync(server, keptWaits.Id)).Status.ShouldBe(WaitlistStatus.Cancelled);
    }

    [Fact]
    public async Task Bookings_moved_onto_a_record_whose_patient_has_died_are_cancelled()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (duplicate, _) = await RegisterAsync(desk, "Ponnammal");
        var (kept, _) = await RegisterAsync(desk, "Ponnammal");
        var slot = (await FreeSlotsAsync(desk, doctor, daysAhead: 31)).Single();
        var booking = await BookAsync(desk, duplicate.Id, doctor, slot.StartsAt);
        var from = slot.Date.AddDays(2);
        var waits = await desk.PostAsync<WaitlistEntryDto>("/api/v1/scheduling/waitlist",
            new AddToWaitlistRequest(duplicate.Id, doctor, from, from.AddDays(5), PreferredSession.Any, false, AppointmentChannel.Phone, null));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Modules.Patients.Domain.Patient>().Where(p => p.Id == kept.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDeceased, true).SetProperty(p => p.DeceasedAt, DateTimeOffset.UtcNow.AddDays(-1)), Ct);
        }

        await MakerChecker.MergeAsync(
            await server.SignInAsync(Users.MrdOfficer), await server.SignInAsync(Users.MrdVerifier), duplicate.Id, kept.Id, "Registered twice");

        (await AppointmentAsync(server, booking.Id)).ShouldSatisfyAllConditions(
            a => a.PatientId.ShouldBe(kept.Id),
            a => a.Status.ShouldBe(AppointmentStatus.Cancelled),
            a => a.CancelReason.ShouldBe(PatientDeceasedHandler.CancelledReason));
        (await WaitlistEntryAsync(server, waits.Id)).Status.ShouldBe(WaitlistStatus.Cancelled);
    }

    private async Task<List<AuditEvent>> AuditAsync(Guid patientId, string action)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.PatientId == patientId && e.Action == action)
            .ToListAsync(Ct);
    }
}
