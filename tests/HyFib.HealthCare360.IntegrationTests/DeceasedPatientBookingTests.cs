using HyFib.HealthCare360.Modules.Engagement.Domain;
using HyFib.HealthCare360.Modules.Engagement.Features.FollowUps;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Waitlist;
using HyFib.HealthCare360.Modules.Scheduling.Services;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.FrontOfficeTestKit;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A patient's bookings end when their death is recorded (FO-4): left open, the reminders and waitlist offers went to the
/// family's phone. And nothing about a booking goes to a patient who has died, whichever way the mark was made.
/// </summary>
public sealed class DeceasedPatientBookingTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Recording_the_death_cancels_the_bookings_to_come_and_closes_the_waitlist_requests_with_no_message()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (patient, phone) = await RegisterAsync(desk, "Muthulakshmi");
        var slots = await FreeSlotsAsync(desk, doctor, daysAhead: 19, count: 2);
        var first = await BookAsync(desk, patient.Id, doctor, slots[0].StartsAt);
        var second = await BookAsync(desk, patient.Id, doctor, slots[1].StartsAt);
        var from = DateOnly.FromDateTime(slots[1].StartsAt.UtcDateTime).AddDays(3);
        var waits = await desk.PostAsync<WaitlistEntryDto>("/api/v1/scheduling/waitlist",
            new AddToWaitlistRequest(patient.Id, doctor, from, from.AddDays(5), PreferredSession.Any, false, AppointmentChannel.Phone, null));
        var since = DateTimeOffset.UtcNow;

        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PatientDeaths>().MarkDeceasedAsync(patient.Id, DateTimeOffset.UtcNow.AddHours(-2), "a death certificate", Ct);
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().SaveChangesAsync(Ct);
        }

        foreach (var booking in new[] { first.Id, second.Id })
        {
            (await AppointmentAsync(server, booking)).ShouldSatisfyAllConditions(
                a => a.Status.ShouldBe(AppointmentStatus.Cancelled),
                a => a.CancelledBy.ShouldBe(CancellationSource.System),
                a => a.CancelReason.ShouldBe(PatientDeceasedHandler.CancelledReason));
        }

        (await WaitlistEntryAsync(server, waits.Id)).Status.ShouldBe(WaitlistStatus.Cancelled);
        (await MessagesToAsync(phone, since)).ShouldBeEmpty("the family is sent nothing about the cancelled bookings");
    }

    [Fact]
    public async Task No_reminder_or_notice_goes_for_a_patient_who_has_died_however_the_mark_was_made()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (patient, phone) = await RegisterAsync(desk, "Alamelu");
        var slot = (await FreeSlotsAsync(desk, doctor, daysAhead: 20)).Single();
        var booking = await BookAsync(desk, patient.Id, doctor, slot.StartsAt);

        // Marked without telling anyone (as a record restored, or one marked before this was handled): the booking stays open.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>().Where(p => p.Id == patient.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDeceased, true).SetProperty(p => p.DeceasedAt, DateTimeOffset.UtcNow), Ct);
        }

        var since = DateTimeOffset.UtcNow;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var notifier = scope.ServiceProvider.GetRequiredService<AppointmentNotifier>();
            var open = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Appointment>().IgnoreQueryFilters().SingleAsync(a => a.Id == booking.Id, Ct);
            await notifier.ReminderAsync(open, Ct);
            await notifier.ConfirmedAsync(open, Ct);
            (await notifier.DoctorUnavailableAsync(open, [NotificationChannel.Sms], Ct)).ShouldBeNull();
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().SaveChangesAsync(Ct);
        }

        (await MessagesToAsync(phone, since)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_freed_slot_is_not_offered_to_a_patient_who_has_died()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (waiting, _) = await RegisterAsync(desk, "Kasthuri");
        var (booked, _) = await RegisterAsync(desk, "Nagammal");
        var slot = (await FreeSlotsAsync(desk, doctor, daysAhead: 28)).Single();
        var day = slot.Date;
        var entry = await desk.PostAsync<WaitlistEntryDto>("/api/v1/scheduling/waitlist",
            new AddToWaitlistRequest(waiting.Id, doctor, day, day, PreferredSession.Any, false, AppointmentChannel.Phone, null));
        var booking = await BookAsync(desk, booked.Id, doctor, slot.StartsAt);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<Patient>().Where(p => p.Id == waiting.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDeceased, true).SetProperty(p => p.DeceasedAt, DateTimeOffset.UtcNow), Ct);

            // The oldest request waiting for the doctor that day, so it is the one a freed slot would be offered to.
            await db.Set<WaitlistEntry>().IgnoreQueryFilters().Where(w => w.Id == entry.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.CreatedAt, new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)), Ct);
        }

        await desk.PostAsync<Modules.Scheduling.Features.Appointments.AppointmentDetail>(
            $"/api/v1/scheduling/appointments/{booking.Id}/cancel",
            new Modules.Scheduling.Features.Appointments.CancelAppointmentRequest(CancellationReason.PatientRequest, null, NotifyPatient: false));

        var after = await WaitlistEntryAsync(server, entry.Id);
        (after.Status, after.OfferCount).ShouldBe((WaitlistStatus.Waiting, 0), "the slot is not offered to the family's phone");
    }

    [Fact]
    public async Task Recording_the_death_closes_the_open_follow_up_calls()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var (patient, _) = await RegisterAsync(desk, "Rukkumani");
        var due = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromMinutes(330)).DateTime).AddDays(5);
        var call = await admin.PostAsync<Guid>("/api/v1/crm/follow-ups",
            new CreateFollowUpRequest(patient.Id, null, FollowUpType.ChronicReview, due, null, FollowUpPriority.Normal, null));

        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PatientDeaths>().MarkDeceasedAsync(patient.Id, DateTimeOffset.UtcNow.AddHours(-1), "a death certificate", Ct);
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().SaveChangesAsync(Ct);
        }

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var task = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<FollowUpTask>().IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(t => t.Id == call, Ct);
            (task.Status, task.CancelReason).ShouldBe((FollowUpStatus.Cancelled, "Closed when the patient's death was recorded."));
        }
    }

    private async Task<List<NotificationDelivery>> MessagesToAsync(string phone, DateTimeOffset since)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var to = Phone.Normalize(phone);
        var messages = await db.Set<OutboxMessage>().AsNoTracking()
            .Where(m => (m.Type == NotificationService.SmsType || m.Type == NotificationService.WhatsAppType) && m.CreatedAt >= since)
            .ToListAsync(Ct);
        return [.. messages.Select(m => m.Read<NotificationDelivery>()).Where(d => d.To == to)];
    }
}
