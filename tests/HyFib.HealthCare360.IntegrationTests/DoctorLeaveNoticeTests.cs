using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Appointments;
using HyFib.HealthCare360.Modules.Scheduling.Features.Availability;
using HyFib.HealthCare360.Modules.Scheduling.Features.Schedules;
using HyFib.HealthCare360.Modules.Scheduling.Features.Waitlist;
using HyFib.HealthCare360.Modules.Scheduling.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A doctor's leave or block, or a change to the doctor's sessions, that strands bookings: saving it tells the patients by
/// SMS and WhatsApp that the doctor is not available, with a link to choose another time on the portal (the notices claimed
/// in the save, their messages queued by the outbox: a leave's moments later, a session change's after a ten-minute wait,
/// so that a replacement session saved meanwhile keeps the patients from being told), and the front office's list shows
/// every booking stranded, page by page, its time passed or not, with who was told and each booking's own messages, until
/// each is rebooked or cancelled. A patient is told once each time their booking becomes stranded, however often the leave
/// is saved; their reminders stop while it is stranded and resume once it is not, and a later stranding tells them again.
/// Every change to the doctor's sessions finds every booking of theirs no session covers any more, whichever session it was
/// taken from (one another session covered for a while, or an extra session's). Nothing is rebooked or cancelled for them,
/// and a slot freed inside the leave is offered to nobody on the waitlist. Where SMS needs the template's DLT id and it has
/// none, the patients are told on WhatsApp alone, and the list says why. A session's list keeps every booking taken from it
/// that a change left without a session, whichever change it was, the doctor's extra sessions have such a list too, the
/// sessions with such bookings are listed, a deleted one's too, and no list reaches another branch's session, leave or block.
/// A booking, or a freed slot offered to the waitlist, and a leave saved at the same moment take turns on the doctor's lock.
/// A notice's messages are kept on it only once they are queued, so a delivery that fails on the way leaves the patient to be
/// told by the outbox's next try, once, and one patient who cannot be told holds up none of the others.
/// </summary>
public sealed class DoctorLeaveNoticeTests(HospitalServer server)
{
    private const string PortalBase = "https://portal.leave-test.example.org";

    private static readonly TimeSpan IndiaOffset = TimeSpan.FromMinutes(330);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_patients_a_block_strands_are_told_once_when_it_is_saved_with_a_link_to_rebook_and_nothing_is_moved()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        await using var portal = await SettingAsync(PortalAddress.BaseUrlSetting, PortalBase);

        var (patient, phone) = await RegisterAsync(frontOffice);
        var slot = await FreeSlotAsync(frontOffice, doctor.Id, daysAhead: 9);
        var appointment = await BookAsync(frontOffice, patient.Id, doctor.Id, slot.StartsAt, "Knee pain");

        // The doctor is blocked for the hour of the booking: saving the block lists the booking and claims the patient's
        // notice at once; the outbox queues the SMS and WhatsApp moments later, with the link to choose another time.
        var saved = await BlockAsync(admin, doctor.Id, slot.StartsAt);
        try
        {
            saved.AffectedAppointments.ShouldContain(a => a.Id == appointment.Id);
            saved.PatientsToTell.ShouldBeGreaterThanOrEqualTo(1);
            var listed = await frontOffice.GetAsync<StrandedPatients>($"/api/v1/scheduling/exceptions/{saved.Id}/stranded");
            (listed.ExceptionId, listed.ScheduleId).ShouldBe((saved.Id, (Guid?)null));
            listed.SmsReady.ShouldBeTrue();
            var claimed = listed.Patients.Single(p => p.AppointmentId == appointment.Id);
            (claimed.ToldAt ?? claimed.TellAt).ShouldNotBeNull("claimed with the save: told, or to be told at once");
            claimed.TellAt?.ShouldBeLessThanOrEqualTo(DateTimeOffset.UtcNow, "a leave's patients are told at once, with no wait");
            await NoticesSentAsync();
            var row = (await frontOffice.GetAsync<StrandedPatients>($"/api/v1/scheduling/exceptions/{saved.Id}/stranded"))
                .Patients.Single(p => p.AppointmentId == appointment.Id);
            row.Notices.Select(n => n.Channel).ShouldBe([NotificationChannel.Sms, NotificationChannel.WhatsApp], ignoreOrder: true);
            row.TimePassed.ShouldBeFalse();
            var sms = (await MessagesAsync(phone, NotificationService.SmsType)).ShouldHaveSingleItem();
            sms.Values["link"].ShouldBe($"{PortalBase}/portal/doctors/{doctor.Id}?reschedule={appointment.Id}");
            sms.Values["reference"].ShouldBe(appointment.Number);
            (await MessagesAsync(phone, NotificationService.WhatsAppType)).ShouldHaveSingleItem();

            // Asked again, or the block saved again, nobody is told twice; the booking stays as it was for the patient or
            // the desk to move.
            (await frontOffice.PostAsync<StrandedPatients>($"/api/v1/scheduling/exceptions/{saved.Id}/notify-patients"))
                .Patients.Single(p => p.AppointmentId == appointment.Id).ToldAt.ShouldBe(row.ToldAt);
            await admin.PutAsync<ScheduleSaved>($"/api/v1/scheduling/exceptions/{saved.Id}",
                BlockRequest(doctor.Id, slot.StartsAt, minutes: 60) with { Version = await VersionAsync(admin, doctor.Id, saved.Id, slot.StartsAt) });
            await NoticesSentAsync();
            (await MessagesAsync(phone, NotificationService.SmsType)).Count.ShouldBe(1);
            (await MessagesAsync(phone, NotificationService.WhatsAppType)).Count.ShouldBe(1);
            var kept = await frontOffice.GetAsync<AppointmentDetail>($"/api/v1/scheduling/appointments/{appointment.Id}");
            (kept.Status, kept.StartsAt).ShouldBe((AppointmentStatus.Booked, appointment.StartsAt));

            // Staff who may not manage bookings cannot tell the patients.
            var lab = await server.SignInAsync(HospitalServer.Users.Lab);
            using var refused = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/scheduling/exceptions/{saved.Id}/notify-patients");
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }
        finally
        {
            await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{saved.Id}");
            await CancelAsync(frontOffice, appointment.Id);
        }
    }

    [Fact]
    public async Task Without_a_dlt_template_id_the_patients_are_told_on_whatsapp_alone_and_the_list_says_why()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var (patient, phone) = await RegisterAsync(frontOffice);
        var slot = await FreeSlotAsync(frontOffice, doctor.Id, daysAhead: 10);
        var appointment = await BookAsync(frontOffice, patient.Id, doctor.Id, slot.StartsAt, "Back pain");

        // MSG91 sends only SMS registered on DLT; the seeded template has no DLT id. The block is saved, and its messages
        // queued, with it in force.
        await using (await SettingAsync("integrations.sms", JsonSerializer.SerializeToElement(new { enabled = true, provider = "msg91" })))
        {
            var saved = await BlockAsync(admin, doctor.Id, slot.StartsAt);
            try
            {
                await NoticesSentAsync();
                var listed = await frontOffice.GetAsync<StrandedPatients>($"/api/v1/scheduling/exceptions/{saved.Id}/stranded");
                listed.SmsReady.ShouldBeFalse();
                listed.SmsNote.ShouldNotBeNull().ShouldContain("no DLT template id");
                listed.Patients.Single(p => p.AppointmentId == appointment.Id).Notices.ShouldHaveSingleItem().Channel.ShouldBe(NotificationChannel.WhatsApp);
                (await MessagesAsync(phone, NotificationService.SmsType)).ShouldBeEmpty();
                (await MessagesAsync(phone, NotificationService.WhatsAppType)).ShouldHaveSingleItem();
            }
            finally
            {
                await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{saved.Id}");
                await CancelAsync(frontOffice, appointment.Id);
            }
        }
    }

    /// <summary>
    /// Leave over two bookings, a third just after it: both patients are told once, the list pages through the two, and
    /// neither gets a reminder while the third does. Shortened to the first booking, the second leaves the list and its
    /// reminder goes; withdrawn, the first's goes too. Nobody is told twice.
    /// </summary>
    [Fact]
    public async Task Leave_over_two_bookings_tells_both_patients_once_stops_their_reminders_and_gives_them_back_when_shortened_or_withdrawn()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var slots = await FreeSlotsOneDayAsync(frontOffice, doctor.Id, daysAhead: 12, count: 3);
        var booked = new List<(AppointmentDetail Appointment, string Phone)>();
        foreach (var slot in slots)
        {
            var (patient, phone) = await RegisterAsync(frontOffice);
            booked.Add((await BookAsync(frontOffice, patient.Id, doctor.Id, slot.StartsAt, "Follow-up"), phone));
        }

        var (first, second, after) = (booked[0], booked[1], booked[2]);
        ScheduleSaved? saved = null;
        try
        {
            // The doctor's leave covers the first two bookings' hours; the third starts as it ends.
            saved = await admin.PostAsync<ScheduleSaved>("/api/v1/scheduling/exceptions", LeaveRequest(doctor.Id, slots[0], slots[1]));
            var affected = saved.AffectedAppointments.Select(a => a.Id).ToList();
            affected.ShouldContain(first.Appointment.Id);
            affected.ShouldContain(second.Appointment.Id);
            affected.ShouldNotContain(after.Appointment.Id);
            await NoticesSentAsync();
            foreach (var (_, phone) in new[] { first, second })
            {
                (await MessagesAsync(phone, NotificationService.SmsType)).ShouldHaveSingleItem();
            }

            (await MessagesAsync(after.Phone, NotificationService.SmsType)).ShouldBeEmpty();

            // The front office's list pages through every booking the leave strands.
            var listed = await AllStrandedAsync(frontOffice, $"/api/v1/scheduling/exceptions/{saved.Id}/stranded", pageSize: 1);
            listed.Select(p => p.AppointmentId).ShouldBe(affected, ignoreOrder: true);
            listed.Where(p => p.AppointmentId == first.Appointment.Id || p.AppointmentId == second.Appointment.Id).ShouldAllBe(p => p.ToldAt != null);

            // A day ahead, the reminder job reaches the third booking but sends the first two nothing, and marks nothing.
            var dayBefore = slots[0].StartsAt.AddHours(-20);
            await RemindAsync(dayBefore, after.Appointment.Id);
            (await RemindersAsync(first.Appointment.Id)).ShouldBeEmpty();
            (await RemindersAsync(second.Appointment.Id)).ShouldBeEmpty();

            // Shortened to the first booking: the second leaves the list, its reminder goes, and nobody is told again.
            var shortened = await admin.PutAsync<ScheduleSaved>($"/api/v1/scheduling/exceptions/{saved.Id}",
                LeaveRequest(doctor.Id, slots[0], slots[0]) with { Version = await VersionAsync(admin, doctor.Id, saved.Id, slots[0].StartsAt) });
            shortened.AffectedAppointments.Select(a => a.Id).ShouldContain(first.Appointment.Id);
            shortened.AffectedAppointments.Select(a => a.Id).ShouldNotContain(second.Appointment.Id);
            var stillListed = (await AllStrandedAsync(frontOffice, $"/api/v1/scheduling/exceptions/{saved.Id}/stranded", pageSize: 1))
                .Select(p => p.AppointmentId).ToList();
            (stillListed.Contains(first.Appointment.Id), stillListed.Contains(second.Appointment.Id)).ShouldBe((true, false));
            await RemindAsync(dayBefore, second.Appointment.Id);
            (await RemindersAsync(first.Appointment.Id)).ShouldBeEmpty();

            // Withdrawn: the first booking's reminder goes too, and neither booking is left without its doctor.
            var withdrawn = (await WithdrawExceptionAsync(admin, saved.Id)).AffectedAppointments.Select(a => a.Id).ToList();
            withdrawn.ShouldNotContain(first.Appointment.Id);
            withdrawn.ShouldNotContain(second.Appointment.Id);

            saved = null;
            await RemindAsync(dayBefore, first.Appointment.Id);
            await NoticesSentAsync();
            foreach (var (_, phone) in new[] { first, second })
            {
                (await MessagesAsync(phone, NotificationService.SmsType)).Count.ShouldBe(1, "told once, as no leave covered the booking again");
            }
        }
        finally
        {
            if (saved is not null)
            {
                await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{saved.Id}");
            }

            foreach (var (appointment, _) in booked)
            {
                await CancelAsync(frontOffice, appointment.Id);
            }
        }
    }

    /// <summary>
    /// The review's case, Monday to Friday shortened to Monday to Wednesday, on two days: leave over both bookings tells both;
    /// shortened to the first day, the second booking is stranded no longer, so its notice is forgotten and its reminder goes
    /// ("your appointment is on Thursday"); a new leave over the second day then tells its patient again, as the patient's
    /// last message said to come. Saving that leave again tells nobody a third time.
    /// </summary>
    [Fact]
    public async Task A_booking_the_leave_no_longer_covers_is_told_again_by_a_later_leave_over_it()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var (monday, thursday) = await TwoDaysAtTheSameTimeAsync(frontOffice, doctor.Id, daysAhead: 15);
        var (mondayPatient, mondayPhone) = await RegisterAsync(frontOffice);
        var (thursdayPatient, thursdayPhone) = await RegisterAsync(frontOffice);
        var mondayBooking = await BookAsync(frontOffice, mondayPatient.Id, doctor.Id, monday.StartsAt, "Follow-up");
        var thursdayBooking = await BookAsync(frontOffice, thursdayPatient.Id, doctor.Id, thursday.StartsAt, "Follow-up");
        var leaves = new List<Guid>();
        try
        {
            var week = await admin.PostAsync<ScheduleSaved>("/api/v1/scheduling/exceptions", LeaveRequest(doctor.Id, monday, thursday));
            leaves.Add(week.Id);
            week.AffectedAppointments.Select(a => a.Id).ShouldContain(mondayBooking.Id);
            week.AffectedAppointments.Select(a => a.Id).ShouldContain(thursdayBooking.Id);
            await NoticesSentAsync();
            (await MessagesAsync(thursdayPhone, NotificationService.SmsType)).ShouldHaveSingleItem();

            // Shortened to the first day: the second booking has its doctor again, and its day-before reminder goes.
            await admin.PutAsync<ScheduleSaved>($"/api/v1/scheduling/exceptions/{week.Id}",
                LeaveRequest(doctor.Id, monday, thursday) with { ToDate = monday.Date, Version = await VersionAsync(admin, doctor.Id, week.Id, monday.StartsAt) });
            (await NoticeAsync(thursdayBooking.Id)).ShouldBeNull("stranded no longer, its notice is forgotten");
            await RemindAsync(thursday.StartsAt.AddHours(-20), thursdayBooking.Id);

            // A new leave over the second day tells its patient again; the first day's patient is not told twice.
            var later = await admin.PostAsync<ScheduleSaved>("/api/v1/scheduling/exceptions", LeaveRequest(doctor.Id, thursday, thursday));
            leaves.Add(later.Id);
            later.AffectedAppointments.Select(a => a.Id).ShouldBe([thursdayBooking.Id]);
            await NoticesSentAsync();
            (await MessagesAsync(thursdayPhone, NotificationService.SmsType)).Count.ShouldBe(2, "told again by the leave that covers the booking again");
            (await MessagesAsync(mondayPhone, NotificationService.SmsType)).Count.ShouldBe(1);
            var row = (await frontOffice.GetAsync<StrandedPatients>($"/api/v1/scheduling/exceptions/{later.Id}/stranded")).Patients.ShouldHaveSingleItem();
            (row.AppointmentId, row.Notices.Count).ShouldBe((thursdayBooking.Id, 2));

            // Saved again, the same leave tells nobody a third time.
            await admin.PutAsync<ScheduleSaved>($"/api/v1/scheduling/exceptions/{later.Id}",
                LeaveRequest(doctor.Id, thursday, thursday) with { Version = await VersionAsync(admin, doctor.Id, later.Id, thursday.StartsAt) });
            await NoticesSentAsync();
            (await MessagesAsync(thursdayPhone, NotificationService.SmsType)).Count.ShouldBe(2);
        }
        finally
        {
            foreach (var id in leaves)
            {
                await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{id}");
            }

            await CancelAsync(frontOffice, mondayBooking.Id);
            await CancelAsync(frontOffice, thursdayBooking.Id);
        }
    }

    /// <summary>
    /// A patient with two bookings the leave strands: each row shows that booking's own SMS and WhatsApp message, not both
    /// bookings' messages; and the Told column has the date as well as the time.
    /// </summary>
    [Fact]
    public async Task Each_stranded_booking_of_one_patient_shows_its_own_messages()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var slots = await FreeSlotsOneDayAsync(frontOffice, doctor.Id, daysAhead: 18, count: 2);
        var (patient, phone) = await RegisterAsync(frontOffice);
        var bookings = new List<AppointmentDetail>();
        foreach (var slot in slots)
        {
            bookings.Add(await BookAsync(frontOffice, patient.Id, doctor.Id, slot.StartsAt, "Review"));
        }

        ScheduleSaved? saved = null;
        try
        {
            saved = await admin.PostAsync<ScheduleSaved>("/api/v1/scheduling/exceptions", LeaveRequest(doctor.Id, slots[0], slots[1]));
            await NoticesSentAsync();
            (await MessagesAsync(phone, NotificationService.SmsType)).Count.ShouldBe(2, "a message for each booking");

            var rows = (await frontOffice.GetAsync<StrandedPatients>($"/api/v1/scheduling/exceptions/{saved.Id}/stranded")).Patients
                .Where(p => p.PatientId == patient.Id).ToList();
            rows.Count.ShouldBe(2);
            rows.ShouldAllBe(r => r.Notices.Count == 2, "each booking's own SMS and WhatsApp message");
            rows.SelectMany(r => r.Notices.Select(n => n.Channel)).ShouldBe(
                [NotificationChannel.Sms, NotificationChannel.WhatsApp, NotificationChannel.Sms, NotificationChannel.WhatsApp], ignoreOrder: true);
            await using var scope = server.Services.CreateAsyncScope();
            var notices = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AppointmentReminderSent>().AsNoTracking()
                .Where(r => r.Kind == AppointmentReminder.DoctorUnavailable && (r.AppointmentId == bookings[0].Id || r.AppointmentId == bookings[1].Id))
                .ToListAsync(Ct);
            notices.SelectMany(n => n.NotificationLogIds ?? []).ShouldBeUnique("no message is shown on both rows");
        }
        finally
        {
            if (saved is not null)
            {
                await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{saved.Id}");
            }

            foreach (var booking in bookings)
            {
                await CancelAsync(frontOffice, booking.Id);
            }
        }
    }

    /// <summary>
    /// The doctor off for a time already gone (yesterday afternoon, recorded today): the booking nobody rebooked stays on the
    /// front office's list, its time passed, until it is rebooked or cancelled; its patient is not messaged, too late.
    /// </summary>
    [Fact]
    public async Task A_stranded_booking_whose_time_has_passed_stays_listed_until_it_is_cancelled()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var (patient, phone) = await RegisterAsync(frontOffice);
        var slot = await FreeSlotAsync(frontOffice, doctor.Id, daysAhead: 20);
        var appointment = await BookAsync(frontOffice, patient.Id, doctor.Id, slot.StartsAt, "Review");

        // The booking as it stands now: yesterday at 15:00 in India, when the doctor holds no session, so no other booking
        // shares its seat.
        var yesterday = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(IndiaOffset).DateTime).AddDays(-1);
        var startsAt = new DateTimeOffset(yesterday.ToDateTime(new TimeOnly(15, 0)), IndiaOffset).ToUniversalTime();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Appointment>().IgnoreQueryFilters()
                .Where(a => a.Id == appointment.Id)
                .ExecuteUpdateAsync(a => a.SetProperty(x => x.StartsAt, startsAt).SetProperty(x => x.EndsAt, startsAt.AddMinutes(15)), Ct);
        }

        var saved = await BlockAsync(admin, doctor.Id, startsAt);
        try
        {
            saved.AffectedAppointments.ShouldContain(a => a.Id == appointment.Id);
            var listed = await frontOffice.GetAsync<StrandedPatients>($"/api/v1/scheduling/exceptions/{saved.Id}/stranded");
            var row = listed.Patients.Single(p => p.AppointmentId == appointment.Id);
            (row.TimePassed, row.ToldAt, row.NotToldReason).ShouldBe((true, (DateTimeOffset?)null, (string?)null));
            listed.WaitingToBeTold.ShouldBe(0, "too late to tell");
            await NoticesSentAsync();
            (await MessagesAsync(phone, NotificationService.SmsType)).ShouldBeEmpty();

            // Cancelled, it leaves the list.
            await CancelAsync(frontOffice, appointment.Id);
            (await frontOffice.GetAsync<StrandedPatients>($"/api/v1/scheduling/exceptions/{saved.Id}/stranded")).Patients
                .ShouldNotContain(p => p.AppointmentId == appointment.Id);
        }
        finally
        {
            await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{saved.Id}");
            await CancelAsync(frontOffice, appointment.Id);
        }
    }

    /// <summary>
    /// The doctor's Sunday clinic, 14:00 to 16:00, cut to end at 15:00 and then deleted: each change strands the bookings no
    /// session covers any more, and their patients are told and listed exactly as a leave's, once each; the list of a deleted
    /// session stays until each booking is handled.
    /// </summary>
    [Fact]
    public async Task A_session_shortened_or_deleted_tells_and_lists_the_patients_it_leaves_without_a_session()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(IndiaOffset).DateTime);
        var sunday = today.AddDays(3);
        while (sunday.DayOfWeek != DayOfWeek.Sunday)
        {
            sunday = sunday.AddDays(1);
        }

        var created = await admin.PostAsync<SchedulesCreated>("/api/v1/scheduling/schedules", new CreateSchedulesRequest(
            doctor.Id, doctor.DepartmentId!.Value, [Weekday.Sunday], new TimeOnly(14, 0), new TimeOnly(16, 0), SlotMinutes: 15, CapacityPerSlot: 1,
            ConsultationMode.InPerson, Room: "OPD-IT", EffectiveFrom: today, EffectiveTo: null, Notes: "Sunday clinic of a test"));
        var sessionId = created.Ids.ShouldHaveSingleItem();
        var deleted = false;
        var (earlyPatient, earlyPhone) = await RegisterAsync(frontOffice);
        var (latePatient, latePhone) = await RegisterAsync(frontOffice);
        var early = await BookAsync(frontOffice, earlyPatient.Id, doctor.Id, IndiaTime(sunday, 14, 0), "Sunday clinic");
        var late = await BookAsync(frontOffice, latePatient.Id, doctor.Id, IndiaTime(sunday, 15, 30), "Sunday clinic");
        try
        {
            // Cut to end at 15:00: the 15:30 booking has no session now; its patient is told once the wait is over, as the
            // save says, and the session's list shows it.
            var session = await admin.GetAsync<ScheduleDto>($"/api/v1/scheduling/schedules/{sessionId}");
            var before = DateTimeOffset.UtcNow;
            var shortened = await admin.PutAsync<ScheduleSaved>($"/api/v1/scheduling/schedules/{sessionId}", new UpdateScheduleRequest(
                session.DepartmentId, Weekday.Sunday, new TimeOnly(14, 0), new TimeOnly(15, 0), 15, 1, ConsultationMode.InPerson, "OPD-IT",
                today, null, IsActive: true, "Sunday clinic of a test", session.Version));
            ToBeToldAfterTheWait(shortened, 1, before, DateTimeOffset.UtcNow);
            shortened.AffectedAppointments.Select(a => a.Id).ShouldBe([late.Id]);
            await WaitPassesAsync(late.Id);
            await NoticesSentAsync();
            (await MessagesAsync(latePhone, NotificationService.SmsType)).ShouldHaveSingleItem().Values["reference"].ShouldBe(late.Number);
            (await MessagesAsync(earlyPhone, NotificationService.SmsType)).ShouldBeEmpty();
            var listed = await frontOffice.GetAsync<StrandedPatients>($"/api/v1/scheduling/schedules/{sessionId}/stranded");
            (listed.ExceptionId, listed.ScheduleId).ShouldBe(((Guid?)null, sessionId));
            var row = listed.Patients.ShouldHaveSingleItem();
            (row.AppointmentId, row.ToldAt is not null, row.Notices.Count).ShouldBe((late.Id, true, 2));
            await RemindAsync(IndiaTime(sunday, 14, 0).AddHours(-20), early.Id);
            (await RemindersAsync(late.Id)).ShouldBeEmpty("no reminder while no session covers it");

            // Deleted: the 14:00 booking is stranded too, and told; the 15:30 one is not told twice.
            ScheduleSaved removed;
            using (var response = await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/schedules/{sessionId}"))
            {
                response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
                removed = (await response.Content.ReadFromJsonAsync<ScheduleSaved>(ApiClient.Json, Ct)).ShouldNotBeNull();
            }

            deleted = true;
            removed.AffectedAppointments.Select(a => a.Id).ShouldBe([early.Id, late.Id], ignoreOrder: true);
            removed.PatientsToTell.ShouldBe(1, "the 15:30 booking's patient was told already");
            await WaitPassesAsync(early.Id);
            await NoticesSentAsync();
            (await MessagesAsync(earlyPhone, NotificationService.SmsType)).ShouldHaveSingleItem();
            (await MessagesAsync(latePhone, NotificationService.SmsType)).Count.ShouldBe(1);
            (await AllStrandedAsync(frontOffice, $"/api/v1/scheduling/schedules/{sessionId}/stranded", pageSize: 25)).Select(p => p.AppointmentId)
                .ShouldBe([early.Id, late.Id], ignoreOrder: true);

            // Staff who may not manage bookings cannot see the list.
            var lab = await server.SignInAsync(HospitalServer.Users.Lab);
            using var refused = await lab.SendRawAsync(HttpMethod.Get, $"/api/v1/scheduling/schedules/{sessionId}/stranded");
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }
        finally
        {
            await CancelAsync(frontOffice, early.Id);
            await CancelAsync(frontOffice, late.Id);
            if (!deleted)
            {
                await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/schedules/{sessionId}");
            }
        }
    }

    /// <summary>
    /// A session's list keeps every booking a change to it left without a session, whichever change it was. The doctor's
    /// Sunday evening clinic, 19:00 to 21:00, cut to end at 20:00, strands the 20:30 booking; its time passes with nobody
    /// handling it; the session cut again, to end at 19:30, strands the 19:45 booking too, and the list keeps the first,
    /// marked "time passed", beside it. The schedules screen lists the session with its bookings to move, and still lists it
    /// once it is deleted, until each booking is handled; staff who manage neither bookings nor schedules cannot read it.
    /// </summary>
    [Fact]
    public async Task A_second_change_to_a_session_keeps_the_bookings_the_first_left_without_a_session_on_its_list()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(IndiaOffset).DateTime);
        var sunday = today.AddDays(10);
        while (sunday.DayOfWeek != DayOfWeek.Sunday)
        {
            sunday = sunday.AddDays(1);
        }

        var created = await admin.PostAsync<SchedulesCreated>("/api/v1/scheduling/schedules", new CreateSchedulesRequest(
            doctor.Id, doctor.DepartmentId!.Value, [Weekday.Sunday], new TimeOnly(19, 0), new TimeOnly(21, 0), SlotMinutes: 15, CapacityPerSlot: 1,
            ConsultationMode.InPerson, Room: "OPD-IT", EffectiveFrom: today, EffectiveTo: null, Notes: "Sunday evening clinic of a test"));
        var sessionId = created.Ids.ShouldHaveSingleItem();
        var deleted = false;
        var (earlyPatient, _) = await RegisterAsync(frontOffice);
        var (middlePatient, _) = await RegisterAsync(frontOffice);
        var (latePatient, _) = await RegisterAsync(frontOffice);
        var early = await BookAsync(frontOffice, earlyPatient.Id, doctor.Id, IndiaTime(sunday, 19, 0), "Sunday clinic");
        var middle = await BookAsync(frontOffice, middlePatient.Id, doctor.Id, IndiaTime(sunday, 19, 45), "Sunday clinic");
        var late = await BookAsync(frontOffice, latePatient.Id, doctor.Id, IndiaTime(sunday, 20, 30), "Sunday clinic");
        try
        {
            // The first change: cut to end at 20:00. The 20:30 booking has no session now.
            (await ChangeSessionAsync(admin, sessionId, new TimeOnly(20, 0))).AffectedAppointments.Select(a => a.Id).ShouldBe([late.Id]);
            await WaitPassesAsync(late.Id);
            await NoticesSentAsync();

            // Its time passes with nobody handling it: it stands now on a Sunday long past, at 20:30, when no session of the
            // doctor's was held, as the clinic began only today.
            var longPast = IndiaTime(new DateOnly(2026, 1, 4), 20, 30);
            await using (var scope = server.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Appointment>().IgnoreQueryFilters()
                    .Where(a => a.Id == late.Id)
                    .ExecuteUpdateAsync(a => a.SetProperty(x => x.StartsAt, longPast).SetProperty(x => x.EndsAt, longPast.AddMinutes(15)), Ct);
            }

            // The second change: cut to end at 19:30. It strands the 19:45 booking, and the list keeps the 20:30 one.
            (await ChangeSessionAsync(admin, sessionId, new TimeOnly(19, 30))).AffectedAppointments.Select(a => a.Id).ShouldBe([middle.Id]);
            await WaitPassesAsync(middle.Id);
            await NoticesSentAsync();
            var listed = await AllStrandedAsync(frontOffice, $"/api/v1/scheduling/schedules/{sessionId}/stranded", pageSize: 25);
            listed.Select(p => p.AppointmentId).ShouldBe([late.Id, middle.Id], "the oldest first; the first change's booking is kept");
            (listed[0].TimePassed, listed[0].ToldAt is not null).ShouldBe((true, true));
            (listed[1].TimePassed, listed[1].ToldAt is not null).ShouldBe((false, true));

            // The schedules screen lists the session with its two bookings to move, both patients told.
            var session = (await frontOffice.GetAsync<List<StrandedSession>>("/api/v1/scheduling/schedules/stranded")).Single(s => s.ScheduleId == sessionId);
            (session.Deleted, session.TotalCount, session.WaitingToBeTold, session.PractitionerId).ShouldBe((false, 2, 0, doctor.Id));

            // Deleted: the 19:00 booking is stranded too, and the deleted session is still listed, with all three.
            using (var response = await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/schedules/{sessionId}"))
            {
                response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
            }

            deleted = true;
            session = (await admin.GetAsync<List<StrandedSession>>("/api/v1/scheduling/schedules/stranded")).Single(s => s.ScheduleId == sessionId);
            (session.Deleted, session.TotalCount).ShouldBe((true, 3));
            (await AllStrandedAsync(frontOffice, $"/api/v1/scheduling/schedules/{sessionId}/stranded", pageSize: 2)).Select(p => p.AppointmentId)
                .ShouldBe([late.Id, early.Id, middle.Id]);

            // Each booking handled, the session leaves the list.
            await CancelAsync(frontOffice, early.Id);
            await CancelAsync(frontOffice, middle.Id);
            await CancelAsync(frontOffice, late.Id);
            (await frontOffice.GetAsync<List<StrandedSession>>("/api/v1/scheduling/schedules/stranded")).ShouldNotContain(s => s.ScheduleId == sessionId);

            // Staff who manage neither bookings nor schedules cannot read the list of sessions.
            var lab = await server.SignInAsync(HospitalServer.Users.Lab);
            using var refused = await lab.SendRawAsync(HttpMethod.Get, "/api/v1/scheduling/schedules/stranded");
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }
        finally
        {
            await CancelAsync(frontOffice, early.Id);
            await CancelAsync(frontOffice, middle.Id);
            await CancelAsync(frontOffice, late.Id);
            if (!deleted)
            {
                await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/schedules/{sessionId}");
            }
        }
    }

    /// <summary>
    /// A session of another branch, deleted with a booking still to tell, is not this branch's to list or to tell from:
    /// both its list and the telling answer 404, nobody is told and nothing is audited, as changing or deleting it would be
    /// refused. The same session, read as the system reads it (no branch), does list the booking: the 404 is the branch's.
    /// </summary>
    [Fact]
    public async Task Another_branchs_session_is_not_found_and_nobody_is_told_from_it()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await DoctorAsync();
        var (patient, _) = await RegisterAsync(frontOffice);
        var otherBranch = Guid.CreateVersion7();
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(IndiaOffset).DateTime);
        var sunday = today.AddDays(36);
        while (sunday.DayOfWeek != DayOfWeek.Sunday)
        {
            sunday = sunday.AddDays(1);
        }

        // The other branch's Sunday night clinic, deleted with a booking taken from it, marked stranded by the deletion and
        // not told yet; as its own desk would have it.
        var startsAt = IndiaTime(sunday, 22, 15);
        var session = new DoctorSchedule
        {
            FacilityId = otherBranch,
            PractitionerId = doctor.Id,
            DepartmentId = doctor.DepartmentId!.Value,
            Weekday = Weekday.Sunday,
            StartTime = new TimeOnly(22, 0),
            EndTime = new TimeOnly(23, 0),
            SlotMinutes = 15,
            Mode = ConsultationMode.InPerson,
            EffectiveFrom = today,
            Notes = "Another branch's clinic, for a test",
        };
        var appointment = Appointment.Book(
            new AppointmentBooking(
                otherBranch, patient.Id, doctor.Id, doctor.DepartmentId.Value, session.Id, startsAt, startsAt.AddMinutes(15), 1, AppointmentChannel.Phone,
                AppointmentVisitType.New, IsTelehealth: false, Room: null, FeeAmount: 0m, "Night clinic", Notes: null, BookedByUserId: null),
            "APT-T" + Guid.CreateVersion7().ToString("N")[..12].ToUpperInvariant(),
            DateTimeOffset.UtcNow);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            db.AddRange(session, appointment);
            await db.SaveChangesAsync(Ct);
            await db.Set<DoctorSchedule>().IgnoreQueryFilters().Where(s => s.Id == session.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true).SetProperty(x => x.DeletedAt, DateTimeOffset.UtcNow), Ct);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO scheduling.appointment_reminders (appointment_id, kind, sent_at) VALUES ({appointment.Id}, {AppointmentReminder.SessionStranded.ToString()}, {DateTimeOffset.UtcNow})",
                Ct);
        }

        try
        {
            using (var listed = await frontOffice.SendRawAsync(HttpMethod.Get, $"/api/v1/scheduling/schedules/{session.Id}/stranded"))
            {
                listed.StatusCode.ShouldBe(HttpStatusCode.NotFound, await listed.Content.ReadAsStringAsync(Ct));
            }

            using (var told = await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/scheduling/schedules/{session.Id}/notify-patients"))
            {
                told.StatusCode.ShouldBe(HttpStatusCode.NotFound, await told.Content.ReadAsStringAsync(Ct));
            }

            (await frontOffice.GetAsync<List<StrandedSession>>("/api/v1/scheduling/schedules/stranded")).ShouldNotContain(s => s.ScheduleId == session.Id);
            (await NoticeAsync(appointment.Id)).ShouldBeNull("nobody is told from another branch's session");
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                (await db.Set<AuditEvent>().AsNoTracking()
                        .AnyAsync(e => e.Action == StrandedPatientNotifier.NotifiedAction && e.EntityId == session.Id.ToString(), Ct))
                    .ShouldBeFalse();

                // Read with no branch, the deleted session's list holds the booking: it is the branch that hides it.
                var system = await scope.ServiceProvider.GetRequiredService<StrandedPatientNotifier>().ListForSessionAsync(session.Id, new PageRequest(), Ct);
                system.Value.Patients.ShouldHaveSingleItem().AppointmentId.ShouldBe(appointment.Id);
            }
        }
        finally
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Appointment>().IgnoreQueryFilters().Where(a => a.Id == appointment.Id)
                .ExecuteUpdateAsync(a => a.SetProperty(x => x.Status, AppointmentStatus.Cancelled), Ct);
        }
    }

    /// <summary>
    /// The desk cancels a booking the doctor's leave strands, its main action on the list: the freed time is inside the leave,
    /// so nobody on the doctor's waitlist is offered it ("a slot is free" for a doctor who is away).
    /// </summary>
    [Fact]
    public async Task A_slot_freed_inside_the_doctors_leave_is_offered_to_nobody_on_the_waitlist()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var slot = await FreeSlotAsync(frontOffice, doctor.Id, daysAhead: 24);
        var (waiting, _) = await RegisterAsync(frontOffice);
        var entry = await frontOffice.PostAsync<WaitlistEntryDto>("/api/v1/scheduling/waitlist", new AddToWaitlistRequest(
            waiting.Id, doctor.Id, slot.Date.AddDays(-1), slot.Date.AddDays(1), PreferredSession.Any, IsTelehealth: false,
            AppointmentChannel.Phone, "Any time that week"));
        var (patient, _) = await RegisterAsync(frontOffice);
        var appointment = await BookAsync(frontOffice, patient.Id, doctor.Id, slot.StartsAt, "Review");
        var saved = await BlockAsync(admin, doctor.Id, slot.StartsAt);
        try
        {
            await frontOffice.PostAsync($"/api/v1/scheduling/appointments/{appointment.Id}/cancel",
                new CancelAppointmentRequest(CancellationReason.DoctorUnavailable, "The doctor is in surgery then", NotifyPatient: false));

            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<WaitlistEntry>().IgnoreQueryFilters().AsNoTracking()
                    .AnyAsync(w => w.PractitionerId == doctor.Id && w.OfferedSlotStartsAt == slot.StartsAt, Ct))
                .ShouldBeFalse("the freed time is inside the doctor's block");
            (await db.Set<WaitlistEntry>().IgnoreQueryFilters().AsNoTracking().SingleAsync(w => w.Id == entry.Id, Ct)).Status.ShouldBe(WaitlistStatus.Waiting);
        }
        finally
        {
            await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{saved.Id}");
            await CancelAsync(frontOffice, appointment.Id);
            await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/scheduling/waitlist/{entry.Id}/cancel");
        }
    }

    /// <summary>
    /// The reminder job reads who is stranded, then sends: a block saved in between would let a reminder go to a booking the
    /// block had just taken away. The job checks again in its own transaction, under the doctor's lock a schedule change
    /// takes: held by a change under way, the pass waits, then sees the block and sends nothing.
    /// </summary>
    [Fact]
    public async Task A_block_saved_while_the_reminder_job_runs_stops_the_reminder_it_was_about_to_send()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var (patient, _) = await RegisterAsync(frontOffice);
        var slot = await FreeSlotAsync(frontOffice, doctor.Id, daysAhead: 41);
        var appointment = await BookAsync(frontOffice, patient.Id, doctor.Id, slot.StartsAt, "Review");
        var blockId = Guid.CreateVersion7();
        try
        {
            // A change to the doctor's schedule under way: its transaction holds the doctor's lock and has written a block over
            // the booking, not yet committed.
            var change = await HeldTransaction.HoldAsync(server, $"SELECT pg_advisory_xact_lock({AdvisoryLocks.KeyOf(AdvisoryLocks.DoctorKey(doctor.Id))})");
            await using (change)
            {
                await change.ExecuteAsync($"""
                    INSERT INTO scheduling.schedule_exceptions (id, practitioner_id, type, from_date, to_date, start_time, end_time, reason, created_at, is_deleted)
                    VALUES ({blockId}, {doctor.Id}, 'Block', {slot.Date}, {slot.Date}, {slot.LocalStart}, {slot.LocalEnd}, 'Called to an emergency surgery', {DateTimeOffset.UtcNow}, false)
                    """);

                // The day before, the pass finds the booking due, and waits for the change.
                var pass = RunReminderPassAsync(slot.StartsAt.AddHours(-23).AddMinutes(-59));
                await WaitUntilWaitingForDoctorAsync(doctor.Id);
                await change.CommitAsync();
                await pass;
            }

            (await RemindersAsync(appointment.Id)).ShouldBeEmpty("the block was seen before the reminder went");
        }
        finally
        {
            await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{blockId}");
            await CancelAsync(frontOffice, appointment.Id);
        }
    }

    /// <summary>
    /// A booking and a leave saved at the same moment take turns on the doctor's lock, which the leave takes alone and a
    /// booking takes shared: the booking made before the leave is there when the leave reads who it strands, and its
    /// patient is told; the one asked for while the leave is being saved waits for it, then finds no slot. Without the turn,
    /// a booking could check its slot before the leave was saved and be saved after the leave had read its bookings:
    /// stranded, untold, and sent no reminder.
    /// </summary>
    [Fact]
    public async Task A_booking_asked_for_while_a_leave_is_being_saved_waits_for_it_and_finds_no_slot()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var slots = await FreeSlotsOneDayAsync(frontOffice, doctor.Id, daysAhead: 47, count: 2);
        var (earlier, _) = await RegisterAsync(frontOffice);
        var (later, _) = await RegisterAsync(frontOffice);
        var booked = await BookAsync(frontOffice, earlier.Id, doctor.Id, slots[0].StartsAt, "Review");
        Task<ScheduleSaved>? saving = null;
        Task<HttpResponseMessage>? asked = null;
        try
        {
            // A booking of the doctor's under way, holding the doctor's lock shared: the leave over both slots waits for it,
            // and the second booking, asked for meanwhile, waits behind the leave.
            var underWay = await HeldTransaction.HoldAsync(server, $"SELECT pg_advisory_xact_lock_shared({AdvisoryLocks.KeyOf(AdvisoryLocks.DoctorKey(doctor.Id))})");
            await using (underWay)
            {
                saving = admin.PostAsync<ScheduleSaved>("/api/v1/scheduling/exceptions", LeaveRequest(doctor.Id, slots[0], slots[1]));
                await WaitUntilWaitingForDoctorAsync(doctor.Id);
                asked = frontOffice.SendRawAsync(HttpMethod.Post, "/api/v1/scheduling/appointments", new BookAppointmentRequest(
                    later.Id, doctor.Id, slots[1].StartsAt, AppointmentChannel.Phone, AppointmentVisitType.New, IsTelehealth: false, "Review", Notes: null));
                await WaitUntilWaitingForDoctorAsync(doctor.Id, waiters: 2);
                await underWay.CommitAsync();
            }

            var leave = await saving;
            leave.AffectedAppointments.Select(a => a.Id).ShouldBe([booked.Id], "the booking made before the leave is listed");
            (await NoticeAsync(booked.Id)).ShouldNotBeNull("and its patient is told");
            var refused = await asked;
            var body = await refused.Content.ReadAsStringAsync(Ct);
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, body);
            JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().ShouldBe("appointment.slot_unavailable");
        }
        finally
        {
            await WithdrawAsync(admin, saving);
            await CancelIfBookedAsync(frontOffice, asked);
            await CancelAsync(frontOffice, booked.Id);
        }
    }

    /// <summary>
    /// The same turn for a slot freed while a block over it is being saved: the cancellation's offer to the waitlist reads
    /// the doctor's schedule under the doctor's lock, so it waits for the block, sees it, and offers the freed time to nobody,
    /// rather than offering a slot the doctor is about to be away for.
    /// </summary>
    [Fact]
    public async Task A_slot_freed_while_a_block_over_it_is_being_saved_is_offered_to_nobody()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var slot = await FreeSlotAsync(frontOffice, doctor.Id, daysAhead: 53);
        var (waiting, _) = await RegisterAsync(frontOffice);
        var entry = await frontOffice.PostAsync<WaitlistEntryDto>("/api/v1/scheduling/waitlist", new AddToWaitlistRequest(
            waiting.Id, doctor.Id, slot.Date.AddDays(-1), slot.Date.AddDays(1), PreferredSession.Any, IsTelehealth: false,
            AppointmentChannel.Phone, "Any time that week"));
        var (patient, _) = await RegisterAsync(frontOffice);
        var appointment = await BookAsync(frontOffice, patient.Id, doctor.Id, slot.StartsAt, "Review");
        Task<ScheduleSaved>? saving = null;
        try
        {
            Task<HttpResponseMessage> cancelling;
            var underWay = await HeldTransaction.HoldAsync(server, $"SELECT pg_advisory_xact_lock_shared({AdvisoryLocks.KeyOf(AdvisoryLocks.DoctorKey(doctor.Id))})");
            await using (underWay)
            {
                saving = admin.PostAsync<ScheduleSaved>("/api/v1/scheduling/exceptions", BlockRequest(doctor.Id, slot.StartsAt, minutes: 60));
                await WaitUntilWaitingForDoctorAsync(doctor.Id);
                cancelling = frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/scheduling/appointments/{appointment.Id}/cancel",
                    new CancelAppointmentRequest(CancellationReason.PatientRequest, "The patient is travelling", NotifyPatient: false));
                await WaitUntilWaitingForDoctorAsync(doctor.Id, waiters: 2);
                await underWay.CommitAsync();
            }

            await saving;
            using (var cancelled = await cancelling)
            {
                cancelled.StatusCode.ShouldBe(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync(Ct));
            }

            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<WaitlistEntry>().IgnoreQueryFilters().AsNoTracking()
                    .AnyAsync(w => w.PractitionerId == doctor.Id && w.OfferedSlotStartsAt == slot.StartsAt, Ct))
                .ShouldBeFalse("the block was seen before the freed time was offered");
            (await db.Set<WaitlistEntry>().IgnoreQueryFilters().AsNoTracking().SingleAsync(w => w.Id == entry.Id, Ct)).Status.ShouldBe(WaitlistStatus.Waiting);
        }
        finally
        {
            await WithdrawAsync(admin, saving);
            await CancelAsync(frontOffice, appointment.Id);
            await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/scheduling/waitlist/{entry.Id}/cancel");
        }
    }

    /// <summary>
    /// The outbox's step queues a booking's messages and only then keeps their ids on its notice. A delivery that fails on the
    /// way, before the messages are queued or after, sends nothing and leaves the notice waiting, although the outbox saves a
    /// failed delivery's changes with its outcome; its next try tells the patient, once, and a try after that tells nobody.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_notice_whose_delivery_fails_on_the_way_is_told_once_by_the_next_try(bool afterQueueing)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var (patient, phone) = await RegisterAsync(frontOffice);
        var slot = await FreeSlotAsync(frontOffice, doctor.Id, daysAhead: afterQueueing ? 59 : 66);
        var appointment = await BookAsync(frontOffice, patient.Id, doctor.Id, slot.StartsAt, "Review");
        var blockId = Guid.CreateVersion7();
        try
        {
            // A block over the booking, and its notice claimed as saving the block claims it, its messages still to queue.
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO scheduling.schedule_exceptions (id, practitioner_id, type, from_date, to_date, start_time, end_time, reason, created_at, is_deleted)
                    VALUES ({blockId}, {doctor.Id}, 'Block', {slot.Date}, {slot.Date}, {slot.LocalStart}, {slot.LocalEnd}, 'Called to an emergency surgery', {DateTimeOffset.UtcNow}, false)
                    """, Ct);
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO scheduling.appointment_reminders (appointment_id, kind, sent_at) VALUES ({appointment.Id}, {AppointmentReminder.DoctorUnavailable.ToString()}, {DateTimeOffset.UtcNow})",
                    Ct);
            }

            // The delivery stops on the way: nothing goes, and the notice still waits for its messages.
            (await DeliverNoticeAsync([appointment.Id], notifications => new StopsOnTheWay(notifications, afterQueueing))).ShouldBeTrue("the step fails");
            (await NoticeAsync(appointment.Id)).ShouldNotBeNull().NotificationLogIds.ShouldBeNull("the notice waits for the next try");
            (await MessagesAsync(phone, NotificationService.SmsType)).ShouldBeEmpty();
            (await MessagesAsync(phone, NotificationService.WhatsAppType)).ShouldBeEmpty();

            // The next try tells the patient, once; one more tells nobody.
            (await DeliverNoticeAsync([appointment.Id])).ShouldBeFalse();
            await DeliverNoticeAsync([appointment.Id]);
            (await NoticeAsync(appointment.Id)).ShouldNotBeNull().NotificationLogIds.ShouldNotBeNull().Count.ShouldBe(2);
            (await MessagesAsync(phone, NotificationService.SmsType)).ShouldHaveSingleItem();
            (await MessagesAsync(phone, NotificationService.WhatsAppType)).ShouldHaveSingleItem();
        }
        finally
        {
            await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{blockId}");
            await CancelAsync(frontOffice, appointment.Id);
        }
    }

    /// <summary>
    /// The review's change of hours. The doctor's Sunday clinic, 07:00 to 10:00, is to run on new terms from a given Sunday:
    /// sessions cannot overlap, so the clinic is ended the day before and a new one added from that Sunday, over two bookings
    /// of the old clinic's that day. Ending it leaves both without a session, and their patients are told; the new clinic
    /// covers them again, so their notices and marks go. When the new clinic is then cut to start at 08:00, or deleted, the
    /// bookings it no longer covers have no session again, though taken from the old clinic: that change finds them, the save
    /// lists them and says when their patients are told, they are told again, listed under the old clinic (which the schedules
    /// screen lists), and left out of the reminders, while the booking the cut clinic still covers gets its reminder.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_booking_another_session_covered_for_a_while_is_told_again_and_listed_when_that_session_is_cut_or_deleted(bool deleted)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var sunday = SundayFrom(deleted ? 78 : 71);
        var oldClinic = await SundaySessionAsync(admin, doctor, new TimeOnly(7, 0), new TimeOnly(10, 0), Today(), "Sunday morning clinic of a test");
        Guid? newClinic = null;
        var (earlyPatient, earlyPhone) = await RegisterAsync(frontOffice);
        var (latePatient, latePhone) = await RegisterAsync(frontOffice);
        var early = await BookAsync(frontOffice, earlyPatient.Id, doctor.Id, IndiaTime(sunday, 7, 30), "Sunday clinic");
        var late = await BookAsync(frontOffice, latePatient.Id, doctor.Id, IndiaTime(sunday, 9, 30), "Sunday clinic");
        try
        {
            (early.ScheduleId, late.ScheduleId).ShouldBe(((Guid?)oldClinic, (Guid?)oldClinic), "both taken from the old clinic");

            // The old clinic ends the day before that Sunday: both bookings have no session, and their patients are told.
            var ended = await ChangeSessionAsync(admin, oldClinic, request => request with { EffectiveTo = sunday.AddDays(-1) });
            ended.AffectedAppointments.Select(a => a.Id).ShouldBe([early.Id, late.Id]);
            await WaitPassesAsync(early.Id, late.Id);
            await NoticesSentAsync();
            (await MessagesAsync(earlyPhone, NotificationService.SmsType)).ShouldHaveSingleItem();
            (await MessagesAsync(latePhone, NotificationService.SmsType)).ShouldHaveSingleItem();

            // The new clinic, from that Sunday, covers both again: their notices and marks go, and the old clinic's list empties.
            newClinic = await SundaySessionAsync(admin, doctor, new TimeOnly(7, 0), new TimeOnly(10, 0), sunday, "Sunday morning clinic of a test, new terms");
            (await NoticeAsync(early.Id)).ShouldBeNull();
            (await NoticeAsync(late.Id)).ShouldBeNull();
            (await MarkedAsync(early.Id), await MarkedAsync(late.Id)).ShouldBe((false, false));
            (await AllStrandedAsync(frontOffice, $"/api/v1/scheduling/schedules/{oldClinic}/stranded", pageSize: 25)).ShouldBeEmpty();

            // The new clinic cut to start at 08:00, or deleted: the old clinic's bookings it no longer covers have no session again.
            var before = DateTimeOffset.UtcNow;
            var changed = deleted
                ? await DeleteSessionAsync(admin, newClinic.Value)
                : await ChangeSessionAsync(admin, newClinic.Value, request => request with { StartTime = new TimeOnly(8, 0) });
            var after = DateTimeOffset.UtcNow;
            if (deleted)
            {
                newClinic = null;
            }

            Guid[] lost = deleted ? [early.Id, late.Id] : [early.Id];
            changed.AffectedAppointments.Select(a => a.Id).ShouldBe(lost, "found by the change that left them without a session, though taken from the old clinic");
            ToBeToldAfterTheWait(changed, lost.Length, before, after);
            await WaitPassesAsync(lost);
            await NoticesSentAsync();
            (await MessagesAsync(earlyPhone, NotificationService.SmsType)).Count.ShouldBe(2, "told again");
            (await MessagesAsync(latePhone, NotificationService.SmsType)).Count.ShouldBe(deleted ? 2 : 1);

            // Listed under the clinic they were taken from, which the schedules screen lists; and sent no reminder.
            var listed = await AllStrandedAsync(frontOffice, $"/api/v1/scheduling/schedules/{oldClinic}/stranded", pageSize: 25);
            listed.Select(p => p.AppointmentId).ShouldBe(lost);
            listed.ShouldAllBe(p => p.ToldAt != null);
            (await frontOffice.GetAsync<List<StrandedSession>>("/api/v1/scheduling/schedules/stranded")).Single(s => s.ScheduleId == oldClinic)
                .TotalCount.ShouldBe(lost.Length);
            var leftOut = await LeftOutOfRemindersAsync(early.StartsAt.AddDays(-2), late.StartsAt);
            leftOut.Contains(early.Id).ShouldBeTrue("no reminder while no session covers it");
            leftOut.Contains(late.Id).ShouldBe(deleted);
            if (!deleted)
            {
                await RemindAsync(late.StartsAt.AddHours(-20), late.Id);
                (await RemindersAsync(early.Id)).ShouldBeEmpty();
            }
        }
        finally
        {
            await CancelAsync(frontOffice, early.Id);
            await CancelAsync(frontOffice, late.Id);
            if (newClinic is { } id)
            {
                await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/schedules/{id}");
            }

            await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/schedules/{oldClinic}");
        }
    }

    /// <summary>
    /// An extra session added to see the patients a session change stranded, then withdrawn: the doctor's Sunday clinic, 10:00
    /// to 12:00, cut to start at 11:00, strands the 10:30 booking, and its patient is told; an extra session that Sunday, 10:00
    /// to 11:00, covers it again, so its notice and mark go; withdrawn, it leaves the booking without a session once more. The
    /// withdrawal finds it: the answer lists it and says when its patient is told, the patient is told again after the wait,
    /// the booking is listed under the clinic it was taken from, and it gets no reminder, while the 11:30 booking does.
    /// </summary>
    [Fact]
    public async Task A_booking_an_extra_session_covered_for_a_while_is_told_again_and_listed_when_the_extra_session_is_withdrawn()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var sunday = SundayFrom(85);
        var clinic = await SundaySessionAsync(admin, doctor, new TimeOnly(10, 0), new TimeOnly(12, 0), Today(), "Sunday late-morning clinic of a test");
        Guid? extraId = null;
        var (strandedPatient, strandedPhone) = await RegisterAsync(frontOffice);
        var (keptPatient, _) = await RegisterAsync(frontOffice);
        var booking = await BookAsync(frontOffice, strandedPatient.Id, doctor.Id, IndiaTime(sunday, 10, 30), "Sunday clinic");
        var kept = await BookAsync(frontOffice, keptPatient.Id, doctor.Id, IndiaTime(sunday, 11, 30), "Sunday clinic");
        try
        {
            (await ChangeSessionAsync(admin, clinic, request => request with { StartTime = new TimeOnly(11, 0) })).AffectedAppointments
                .Select(a => a.Id).ShouldBe([booking.Id]);
            await WaitPassesAsync(booking.Id);
            await NoticesSentAsync();
            (await MessagesAsync(strandedPhone, NotificationService.SmsType)).ShouldHaveSingleItem();

            // An extra session that Sunday, 10:00 to 11:00, at the desk's branch, to see the patient after all.
            var extra = await admin.PostAsync<ScheduleSaved>("/api/v1/scheduling/exceptions", ExtraSessionRequest(doctor, sunday, new TimeOnly(10, 0), new TimeOnly(11, 0)));
            extraId = extra.Id;
            extra.AffectedAppointments.ShouldBeEmpty();
            (await NoticeAsync(booking.Id)).ShouldBeNull("its doctor is there for it again");
            (await MarkedAsync(booking.Id)).ShouldBeFalse();

            // Withdrawn: the booking has no session again.
            var before = DateTimeOffset.UtcNow;
            var withdrawn = await WithdrawExceptionAsync(admin, extra.Id);
            var after = DateTimeOffset.UtcNow;
            extraId = null;
            withdrawn.AffectedAppointments.Select(a => a.Id).ShouldBe([booking.Id]);
            ToBeToldAfterTheWait(withdrawn, 1, before, after);
            await WaitPassesAsync(booking.Id);
            await NoticesSentAsync();
            (await MessagesAsync(strandedPhone, NotificationService.SmsType)).Count.ShouldBe(2, "told again");
            var row = (await frontOffice.GetAsync<StrandedPatients>($"/api/v1/scheduling/schedules/{clinic}/stranded")).Patients.ShouldHaveSingleItem();
            (row.AppointmentId, row.ToldAt is not null).ShouldBe((booking.Id, true));
            await RemindAsync(kept.StartsAt.AddHours(-20), kept.Id);
            (await RemindersAsync(booking.Id)).ShouldBeEmpty("no reminder while no session covers it");
        }
        finally
        {
            await CancelAsync(frontOffice, booking.Id);
            await CancelAsync(frontOffice, kept.Id);
            if (extraId is { } id)
            {
                await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{id}");
            }

            await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/schedules/{clinic}");
        }
    }

    /// <summary>
    /// The bookings an extra session gave, which no weekly session covers: the doctor's extra Sunday clinic, 12:00 to 13:00,
    /// cut to start at 12:30, leaves the 12:15 booking without a session; withdrawn, the 12:45 one too. Each change strands
    /// what it leaves without a session, as a change to a weekly session does: the patients are told after the wait, once
    /// each; the bookings are listed for the desk under the doctor's extra sessions, which the schedules screen lists with
    /// the sessions; and they get no reminder, while the 12:45 one, still covered after the cut, gets its own. Staff who
    /// manage neither bookings nor schedules cannot read the list.
    /// </summary>
    [Fact]
    public async Task The_bookings_an_extra_session_gave_are_told_listed_and_sent_no_reminder_once_it_is_cut_or_withdrawn()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var sunday = SundayFrom(92);
        var extra = await admin.PostAsync<ScheduleSaved>("/api/v1/scheduling/exceptions", ExtraSessionRequest(doctor, sunday, new TimeOnly(12, 0), new TimeOnly(13, 0)));
        var withdrawn = false;
        var (earlyPatient, earlyPhone) = await RegisterAsync(frontOffice);
        var (latePatient, latePhone) = await RegisterAsync(frontOffice);
        var early = await BookAsync(frontOffice, earlyPatient.Id, doctor.Id, IndiaTime(sunday, 12, 15), "Extra clinic");
        var late = await BookAsync(frontOffice, latePatient.Id, doctor.Id, IndiaTime(sunday, 12, 45), "Extra clinic");
        try
        {
            (early.ScheduleId, late.ScheduleId).ShouldBe(((Guid?)null, (Guid?)null), "an extra session's bookings have no weekly session");

            // Cut to start at 12:30: the 12:15 booking has no session now; the 12:45 one still has its doctor, and its reminder.
            var version = await VersionAsync(admin, doctor.Id, extra.Id, early.StartsAt);
            var before = DateTimeOffset.UtcNow;
            var cut = await admin.PutAsync<ScheduleSaved>($"/api/v1/scheduling/exceptions/{extra.Id}",
                ExtraSessionRequest(doctor, sunday, new TimeOnly(12, 30), new TimeOnly(13, 0)) with { Version = version });
            var after = DateTimeOffset.UtcNow;
            cut.AffectedAppointments.Select(a => a.Id).ShouldBe([early.Id]);
            ToBeToldAfterTheWait(cut, 1, before, after);
            await WaitPassesAsync(early.Id);
            await NoticesSentAsync();
            (await MessagesAsync(earlyPhone, NotificationService.SmsType)).ShouldHaveSingleItem();
            (await MessagesAsync(latePhone, NotificationService.SmsType)).ShouldBeEmpty();
            await RemindAsync(late.StartsAt.AddHours(-20), late.Id);
            (await RemindersAsync(early.Id)).ShouldBeEmpty("no reminder while no session covers it");

            // Withdrawn: the 12:45 booking has no session either.
            var gone = await WithdrawExceptionAsync(admin, extra.Id);
            withdrawn = true;
            gone.AffectedAppointments.Select(a => a.Id).ShouldBe([late.Id]);
            gone.PatientsToTell.ShouldBe(1);
            await WaitPassesAsync(late.Id);
            await NoticesSentAsync();
            (await MessagesAsync(latePhone, NotificationService.SmsType)).ShouldHaveSingleItem();
            (await MessagesAsync(earlyPhone, NotificationService.SmsType)).Count.ShouldBe(1, "told once");

            // Listed under the doctor's extra sessions, reached from the schedules screen's list of sessions with bookings to move.
            var extraSessions = (await frontOffice.GetAsync<List<StrandedSession>>("/api/v1/scheduling/schedules/stranded"))
                .Single(s => s.ScheduleId == null && s.PractitionerId == doctor.Id);
            (extraSessions.TotalCount, extraSessions.WaitingToBeTold, extraSessions.Weekday, extraSessions.StartTime).ShouldBe((2, 0, (Weekday?)null, (TimeOnly?)null));
            var list = $"/api/v1/scheduling/practitioners/{doctor.Id}/extra-sessions/stranded";
            var listed = await AllStrandedAsync(frontOffice, list, pageSize: 1);
            listed.Select(p => p.AppointmentId).ShouldBe([early.Id, late.Id]);
            listed.ShouldAllBe(p => p.ToldAt != null);
            var page = await frontOffice.GetAsync<StrandedPatients>(list);
            (page.PractitionerId, page.ScheduleId, page.ExceptionId).ShouldBe(((Guid?)doctor.Id, (Guid?)null, (Guid?)null));
            (await LeftOutOfRemindersAsync(early.StartsAt.AddDays(-2), late.StartsAt)).ShouldContain(late.Id);

            // Staff who manage neither bookings nor schedules cannot read it, nor tell from it.
            var lab = await server.SignInAsync(HospitalServer.Users.Lab);
            using (var refused = await lab.SendRawAsync(HttpMethod.Get, list))
            {
                refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            }

            using (var refused = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/scheduling/practitioners/{doctor.Id}/extra-sessions/notify-patients"))
            {
                refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            }
        }
        finally
        {
            await CancelAsync(frontOffice, early.Id);
            await CancelAsync(frontOffice, late.Id);
            if (!withdrawn)
            {
                await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{extra.Id}");
            }
        }
    }

    /// <summary>
    /// A change of hours saved as sessions must be: the doctor's Sunday clinic ended the day before a Sunday with a booking,
    /// and a new clinic at the same hours added from that Sunday a few minutes later. Ending the old clinic leaves the booking
    /// without a session, so its patient is to be told: not at once but after the wait, as the save says, and its list shows
    /// the patient as to be told then. The new clinic, saved within the wait, covers the booking again, so its notice goes
    /// before its messages do; when the wait is over the outbox finds nobody to tell, and the patient gets no message telling
    /// them to choose another time for nothing.
    /// </summary>
    [Fact]
    public async Task A_replacement_session_added_within_the_wait_keeps_the_patients_from_being_told()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var sunday = SundayFrom(99);
        var oldClinic = await SundaySessionAsync(admin, doctor, new TimeOnly(16, 30), new TimeOnly(18, 30), Today(), "Sunday afternoon clinic of a test");
        Guid? newClinic = null;
        var (patient, phone) = await RegisterAsync(frontOffice);
        var booking = await BookAsync(frontOffice, patient.Id, doctor.Id, IndiaTime(sunday, 17, 0), "Sunday clinic");
        try
        {
            var before = DateTimeOffset.UtcNow;
            var ended = await ChangeSessionAsync(admin, oldClinic, request => request with { EffectiveTo = sunday.AddDays(-1) });
            var after = DateTimeOffset.UtcNow;
            ended.AffectedAppointments.Select(a => a.Id).ShouldBe([booking.Id]);
            ToBeToldAfterTheWait(ended, 1, before, after);

            // Claimed, to be told once the wait is over: not told yet, its messages waiting in the outbox till then.
            (await NoticeAsync(booking.Id)).ShouldNotBeNull().NotificationLogIds.ShouldBeNull();
            var batch = (await NoticeBatchesAsync(booking.Id)).ShouldHaveSingleItem();
            batch.Status.ShouldBe(OutboxStatus.Pending);
            batch.NextAttemptAt.ShouldBeGreaterThan(after.AddMinutes(9));
            var listed = await frontOffice.GetAsync<StrandedPatients>($"/api/v1/scheduling/schedules/{oldClinic}/stranded");
            var row = listed.Patients.ShouldHaveSingleItem();
            (row.AppointmentId, row.ToldAt, listed.WaitingToBeTold).ShouldBe((booking.Id, (DateTimeOffset?)null, 0));
            row.TellAt.ShouldNotBeNull().ShouldBe(ended.TellAt!.Value, TimeSpan.FromMilliseconds(1));

            // The new clinic, saved within the wait, covers the booking again: its notice goes before its messages.
            newClinic = await SundaySessionAsync(admin, doctor, new TimeOnly(16, 30), new TimeOnly(18, 30), sunday, "Sunday afternoon clinic of a test, new terms");
            (await NoticeAsync(booking.Id)).ShouldBeNull();
            (await AllStrandedAsync(frontOffice, $"/api/v1/scheduling/schedules/{oldClinic}/stranded", pageSize: 25)).ShouldBeEmpty();

            // The wait over, the outbox finds nobody to tell.
            await WaitPassesAsync(booking.Id);
            await NoticesSentAsync();
            (await NoticeBatchesAsync(booking.Id)).ShouldHaveSingleItem().Status.ShouldBe(OutboxStatus.Succeeded);
            (await MessagesAsync(phone, NotificationService.SmsType)).ShouldBeEmpty();
            (await MessagesAsync(phone, NotificationService.WhatsAppType)).ShouldBeEmpty();
        }
        finally
        {
            await CancelAsync(frontOffice, booking.Id);
            if (newClinic is { } id)
            {
                await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/schedules/{id}");
            }

            await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/schedules/{oldClinic}");
        }
    }

    /// <summary>
    /// One booking whose patient cannot be told (the queueing of their messages fails, as a patient's record that cannot be
    /// read would) holds up none of the others in its batch: the outbox's step tells the other patient and keeps that
    /// notice's messages, leaves the first booking not told, still to be told, and fails, so the outbox tries the batch again;
    /// the next try tells the first patient, once, and the other is not told twice.
    /// </summary>
    [Fact]
    public async Task One_patient_who_cannot_be_told_holds_up_none_of_the_others_in_the_batch()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var slots = await FreeSlotsOneDayAsync(frontOffice, doctor.Id, daysAhead: 73, count: 2);
        var (failing, failingPhone) = await RegisterAsync(frontOffice);
        var (other, otherPhone) = await RegisterAsync(frontOffice);
        var first = await BookAsync(frontOffice, failing.Id, doctor.Id, slots[0].StartsAt, "Review");
        var second = await BookAsync(frontOffice, other.Id, doctor.Id, slots[1].StartsAt, "Review");
        var blockId = Guid.CreateVersion7();
        try
        {
            // A block over both bookings, and both notices claimed as saving it claims them, their messages still to queue.
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO scheduling.schedule_exceptions (id, practitioner_id, type, from_date, to_date, start_time, end_time, reason, created_at, is_deleted)
                    VALUES ({blockId}, {doctor.Id}, 'Block', {slots[0].Date}, {slots[0].Date}, {slots[0].LocalStart}, {slots[1].LocalEnd}, 'Called to an emergency surgery', {DateTimeOffset.UtcNow}, false)
                    """, Ct);
                foreach (var id in new[] { first.Id, second.Id })
                {
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"INSERT INTO scheduling.appointment_reminders (appointment_id, kind, sent_at) VALUES ({id}, {AppointmentReminder.DoctorUnavailable.ToString()}, {DateTimeOffset.UtcNow})",
                        Ct);
                }
            }

            // The first patient's contact fails: the second is told all the same, and the first left to be told.
            (await DeliverNoticeAsync([first.Id, second.Id], notifications => new ContactFailsFor(notifications, failing.Id)))
                .ShouldBeTrue("the step fails, so the outbox tries the batch again");
            (await NoticeAsync(first.Id)).ShouldNotBeNull().NotificationLogIds.ShouldBeNull("not told: it waits for the next try");
            (await NoticeAsync(second.Id)).ShouldNotBeNull().NotificationLogIds.ShouldNotBeNull().Count.ShouldBe(2);
            (await MessagesAsync(failingPhone, NotificationService.SmsType)).ShouldBeEmpty();
            (await MessagesAsync(otherPhone, NotificationService.SmsType)).ShouldHaveSingleItem();
            (await MessagesAsync(otherPhone, NotificationService.WhatsAppType)).ShouldHaveSingleItem();
            var listed = (await frontOffice.GetAsync<StrandedPatients>($"/api/v1/scheduling/exceptions/{blockId}/stranded")).Patients;
            var waiting = listed.Single(p => p.AppointmentId == first.Id);
            (waiting.ToldAt, waiting.TellAt is not null).ShouldBe(((DateTimeOffset?)null, true), "not told, still to be told");
            listed.Single(p => p.AppointmentId == second.Id).ToldAt.ShouldNotBeNull();

            // The next try tells the first patient, once; the second is not told twice.
            (await DeliverNoticeAsync([first.Id, second.Id])).ShouldBeFalse();
            (await NoticeAsync(first.Id)).ShouldNotBeNull().NotificationLogIds.ShouldNotBeNull().Count.ShouldBe(2);
            (await MessagesAsync(failingPhone, NotificationService.SmsType)).ShouldHaveSingleItem();
            (await MessagesAsync(otherPhone, NotificationService.SmsType)).ShouldHaveSingleItem();
        }
        finally
        {
            await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{blockId}");
            await CancelAsync(frontOffice, first.Id);
            await CancelAsync(frontOffice, second.Id);
        }
    }

    /// <summary>
    /// Another branch's block, over a booking at that branch: not this branch's to list or to tell from, as changing or
    /// removing it is refused (403). Both its list and the telling answer 404, nobody is told and nothing is audited. The same
    /// block, read as the system reads it (no branch), does list the booking: the 404 is the branch's.
    /// </summary>
    [Fact]
    public async Task Another_branchs_block_is_not_found_and_nobody_is_told_from_it()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var doctor = await DoctorAsync();
        var (patient, _) = await RegisterAsync(frontOffice);
        var otherBranch = Guid.CreateVersion7();
        var day = SundayFrom(43);
        var startsAt = IndiaTime(day, 21, 0);
        var blockId = Guid.CreateVersion7();

        // The other branch's block of the doctor's Sunday evening, and a booking of that branch's in it, as its own desk
        // would have them.
        var appointment = Appointment.Book(
            new AppointmentBooking(
                otherBranch, patient.Id, doctor.Id, doctor.DepartmentId!.Value, ScheduleId: null, startsAt, startsAt.AddMinutes(15), 1, AppointmentChannel.Phone,
                AppointmentVisitType.New, IsTelehealth: false, Room: null, FeeAmount: 0m, "Evening clinic", Notes: null, BookedByUserId: null),
            "APT-T" + Guid.CreateVersion7().ToString("N")[..12].ToUpperInvariant(),
            DateTimeOffset.UtcNow);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            db.Add(appointment);
            await db.SaveChangesAsync(Ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO scheduling.schedule_exceptions (id, practitioner_id, facility_id, type, from_date, to_date, start_time, end_time, reason, created_at, is_deleted)
                VALUES ({blockId}, {doctor.Id}, {otherBranch}, 'Block', {day}, {day}, {new TimeOnly(21, 0)}, {new TimeOnly(22, 0)}, 'Called to an emergency surgery there', {DateTimeOffset.UtcNow}, false)
                """, Ct);
        }

        try
        {
            using (var listed = await frontOffice.SendRawAsync(HttpMethod.Get, $"/api/v1/scheduling/exceptions/{blockId}/stranded"))
            {
                listed.StatusCode.ShouldBe(HttpStatusCode.NotFound, await listed.Content.ReadAsStringAsync(Ct));
            }

            using (var told = await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/scheduling/exceptions/{blockId}/notify-patients"))
            {
                told.StatusCode.ShouldBe(HttpStatusCode.NotFound, await told.Content.ReadAsStringAsync(Ct));
            }

            using (var removed = await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{blockId}"))
            {
                removed.StatusCode.ShouldBe(HttpStatusCode.Forbidden, "changing or removing another branch's block is refused, as listing it is");
            }

            (await NoticeAsync(appointment.Id)).ShouldBeNull("nobody is told from another branch's block");
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                (await db.Set<AuditEvent>().AsNoTracking()
                        .AnyAsync(e => e.Action == StrandedPatientNotifier.NotifiedAction && e.EntityId == blockId.ToString(), Ct))
                    .ShouldBeFalse();

                // Read with no branch, the block's list holds the booking: it is the branch that hides it.
                var system = await scope.ServiceProvider.GetRequiredService<StrandedPatientNotifier>().ListAsync(blockId, new PageRequest(), Ct);
                system.Value.Patients.ShouldHaveSingleItem().AppointmentId.ShouldBe(appointment.Id);
            }
        }
        finally
        {
            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<Appointment>().IgnoreQueryFilters().Where(a => a.Id == appointment.Id)
                .ExecuteUpdateAsync(a => a.SetProperty(x => x.Status, AppointmentStatus.Cancelled), Ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE scheduling.schedule_exceptions SET is_deleted = true WHERE id = {blockId}", Ct);
        }
    }

    private async Task<PractitionerDto> DoctorAsync()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        return await frontOffice.GetAsync<PractitionerDto>($"/api/v1/masters/practitioners/{practitionerId}");
    }

    private static Task<AppointmentDetail> BookAsync(ApiClient frontOffice, Guid patientId, Guid practitionerId, DateTimeOffset startsAt, string reason) =>
        frontOffice.PostAsync<AppointmentDetail>("/api/v1/scheduling/appointments", new BookAppointmentRequest(
            patientId, practitionerId, startsAt, AppointmentChannel.Phone, AppointmentVisitType.New, IsTelehealth: false, reason, Notes: null));

    private static async Task CancelAsync(ApiClient frontOffice, Guid appointmentId)
    {
        using var _ = await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/scheduling/appointments/{appointmentId}/cancel",
            new CancelAppointmentRequest(CancellationReason.Other, "Booked for a test of leave notices", NotifyPatient: false));
    }

    /// <summary>Withdraws the leave or block <paramref name="saving"/> saves, once it is saved; nothing when it was not.</summary>
    private static async Task WithdrawAsync(ApiClient admin, Task<ScheduleSaved>? saving)
    {
        if (saving is null)
        {
            return;
        }

        ScheduleSaved saved;
        try
        {
            saved = await saving;
        }
        catch (HttpRequestException)
        {
            return;
        }

        using var _ = await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{saved.Id}");
    }

    /// <summary>Cancels the booking <paramref name="asked"/> asked for, if it was made.</summary>
    private static async Task CancelIfBookedAsync(ApiClient frontOffice, Task<HttpResponseMessage>? asked)
    {
        if (asked is null)
        {
            return;
        }

        using var response = await asked;
        if (response.IsSuccessStatusCode && await response.Content.ReadFromJsonAsync<AppointmentDetail>(ApiClient.Json, Ct) is { } made)
        {
            await CancelAsync(frontOffice, made.Id);
        }
    }

    private static DateTimeOffset IndiaTime(DateOnly day, int hour, int minute) =>
        new DateTimeOffset(day.ToDateTime(new TimeOnly(hour, minute)), IndiaOffset).ToUniversalTime();

    /// <summary>A block of the doctor's hour around the booking, in every branch.</summary>
    private static Task<ScheduleSaved> BlockAsync(ApiClient admin, Guid practitionerId, DateTimeOffset startsAt) =>
        admin.PostAsync<ScheduleSaved>("/api/v1/scheduling/exceptions", BlockRequest(practitionerId, startsAt, minutes: 60));

    private static SaveScheduleExceptionRequest BlockRequest(Guid practitionerId, DateTimeOffset startsAt, int minutes)
    {
        var local = startsAt.ToOffset(IndiaOffset);
        var start = TimeOnly.FromDateTime(local.DateTime);
        return new SaveScheduleExceptionRequest(
            practitionerId, ScheduleExceptionType.Block, DateOnly.FromDateTime(local.DateTime), DateOnly.FromDateTime(local.DateTime),
            start, start.AddMinutes(minutes), "Called to an emergency surgery", AllFacilities: true, DepartmentId: null, SlotMinutes: null,
            CapacityPerSlot: null, Mode: null, Room: null, Version: null);
    }

    /// <summary>
    /// The doctor's leave, in every branch, from <paramref name="from"/>'s day to <paramref name="to"/>'s, each day from the
    /// start of the one to the end of the other.
    /// </summary>
    private static SaveScheduleExceptionRequest LeaveRequest(Guid practitionerId, SlotDto from, SlotDto to) => new(
        practitionerId, ScheduleExceptionType.Leave, from.Date, to.Date, from.LocalStart, to.LocalEnd, "Called away to a family wedding",
        AllFacilities: true, DepartmentId: null, SlotMinutes: null, CapacityPerSlot: null, Mode: null, Room: null, Version: null);

    /// <summary>The version of the leave or block, which a change to it carries.</summary>
    private static async Task<uint> VersionAsync(ApiClient admin, Guid practitionerId, Guid exceptionId, DateTimeOffset on)
    {
        var day = DateOnly.FromDateTime(on.ToOffset(IndiaOffset).DateTime);
        var exceptions = await admin.GetAsync<List<ScheduleExceptionDto>>(
            $"/api/v1/scheduling/exceptions?practitionerId={practitionerId}&from={day:O}&to={day:O}");
        return exceptions.Single(e => e.Id == exceptionId).Version;
    }

    /// <summary>The weekly session changed to end at <paramref name="endTime"/>, everything else as it is, as the schedules screen saves it.</summary>
    private static Task<ScheduleSaved> ChangeSessionAsync(ApiClient admin, Guid sessionId, TimeOnly endTime) =>
        ChangeSessionAsync(admin, sessionId, request => request with { EndTime = endTime });

    /// <summary>The weekly session changed as <paramref name="change"/> says, everything else as it is, as the schedules screen saves it.</summary>
    private static async Task<ScheduleSaved> ChangeSessionAsync(ApiClient admin, Guid sessionId, Func<UpdateScheduleRequest, UpdateScheduleRequest> change)
    {
        var session = await admin.GetAsync<ScheduleDto>($"/api/v1/scheduling/schedules/{sessionId}");
        return await admin.PutAsync<ScheduleSaved>($"/api/v1/scheduling/schedules/{sessionId}", change(new UpdateScheduleRequest(
            session.DepartmentId, session.Weekday, session.StartTime, session.EndTime, session.SlotMinutes, session.CapacityPerSlot, session.Mode, session.Room,
            session.EffectiveFrom, session.EffectiveTo, session.IsActive, session.Notes, session.Version)));
    }

    /// <summary>Deletes the weekly session, as the schedules screen does: what it strands comes back.</summary>
    private static async Task<ScheduleSaved> DeleteSessionAsync(ApiClient admin, Guid sessionId)
    {
        using var response = await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/schedules/{sessionId}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ScheduleSaved>(ApiClient.Json, Ct)).ShouldNotBeNull();
    }

    /// <summary>Withdraws the leave, block or extra session, as the schedules screen does: what it strands comes back.</summary>
    private static async Task<ScheduleSaved> WithdrawExceptionAsync(ApiClient admin, Guid exceptionId)
    {
        using var response = await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{exceptionId}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ScheduleSaved>(ApiClient.Json, Ct)).ShouldNotBeNull();
    }

    /// <summary>A weekly session of the doctor's on Sundays, from <paramref name="from"/>, at the desk's branch, in 15-minute slots of one patient.</summary>
    private static async Task<Guid> SundaySessionAsync(ApiClient admin, PractitionerDto doctor, TimeOnly start, TimeOnly end, DateOnly from, string notes) =>
        (await admin.PostAsync<SchedulesCreated>("/api/v1/scheduling/schedules", new CreateSchedulesRequest(
            doctor.Id, doctor.DepartmentId!.Value, [Weekday.Sunday], start, end, SlotMinutes: 15, CapacityPerSlot: 1, ConsultationMode.InPerson,
            Room: "OPD-IT", EffectiveFrom: from, EffectiveTo: null, Notes: notes))).Ids.ShouldHaveSingleItem();

    /// <summary>An extra session of the doctor's that day, at the desk's branch, in 15-minute slots of one patient.</summary>
    private static SaveScheduleExceptionRequest ExtraSessionRequest(PractitionerDto doctor, DateOnly day, TimeOnly start, TimeOnly end) => new(
        doctor.Id, ScheduleExceptionType.ExtraSession, day, day, start, end, "Extra clinic of a test", AllFacilities: false, doctor.DepartmentId,
        SlotMinutes: 15, CapacityPerSlot: 1, ConsultationMode.InPerson, Room: "OPD-IT", Version: null);

    /// <summary>Today in India.</summary>
    private static DateOnly Today() => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(IndiaOffset).DateTime);

    /// <summary>The first Sunday <paramref name="daysAhead"/> days or more from today, a Sunday no other test of these uses.</summary>
    private static DateOnly SundayFrom(int daysAhead)
    {
        var day = Today().AddDays(daysAhead);
        while (day.DayOfWeek != DayOfWeek.Sunday)
        {
            day = day.AddDays(1);
        }

        return day;
    }

    /// <summary>
    /// The save is to tell <paramref name="patients"/> patients once the wait after a session change is over
    /// (<see cref="StrandedPatientNotifier.SessionChangeWait"/>), counted from when it was saved, between
    /// <paramref name="before"/> and <paramref name="after"/>.
    /// </summary>
    private static void ToBeToldAfterTheWait(ScheduleSaved saved, int patients, DateTimeOffset before, DateTimeOffset after)
    {
        saved.PatientsToTell.ShouldBe(patients);
        saved.TellAt.ShouldNotBeNull().ShouldBeInRange(before + StrandedPatientNotifier.SessionChangeWait, after + StrandedPatientNotifier.SessionChangeWait);
    }

    /// <summary>Every booking on a stranded list, read <paramref name="pageSize"/> at a time; a page never holds more.</summary>
    private static async Task<List<StrandedPatient>> AllStrandedAsync(ApiClient frontOffice, string list, int pageSize)
    {
        var all = new List<StrandedPatient>();
        for (var page = 1; ; page++)
        {
            var listed = await frontOffice.GetAsync<StrandedPatients>($"{list}?page={page}&pageSize={pageSize}");
            listed.Patients.Count.ShouldBeLessThanOrEqualTo(pageSize);
            all.AddRange(listed.Patients);
            if (all.Count >= listed.TotalCount || listed.Patients.Count == 0)
            {
                all.Count.ShouldBe(listed.TotalCount);
                return all;
            }
        }
    }

    /// <summary>
    /// <paramref name="count"/> free clinic slots of the doctor's, one after the other on one day, from
    /// <paramref name="daysAhead"/> days on, so that a leave over the first ones covers no one else's booking.
    /// </summary>
    private static async Task<IReadOnlyList<SlotDto>> FreeSlotsOneDayAsync(ApiClient frontOffice, Guid practitionerId, int daysAhead, int count)
    {
        foreach (var day in await DaysOfSlotsAsync(frontOffice, practitionerId, daysAhead))
        {
            var slots = day.OrderBy(s => s.StartsAt).ToList();
            for (var i = 0; i + count <= slots.Count; i++)
            {
                var run = slots.GetRange(i, count);
                if (run.All(s => s.Booked == 0) && run.Zip(run.Skip(1)).All(pair => pair.First.EndsAt == pair.Second.StartsAt))
                {
                    return run;
                }
            }
        }

        throw new InvalidOperationException($"The doctor has no {count} free slots in a row on any day that week.");
    }

    /// <summary>
    /// A free slot of the doctor's on two days of the week from <paramref name="daysAhead"/> days on, at the same time, so
    /// that a leave over that hour, each day, covers no one else's booking.
    /// </summary>
    private static async Task<(SlotDto First, SlotDto Later)> TwoDaysAtTheSameTimeAsync(ApiClient frontOffice, Guid practitionerId, int daysAhead)
    {
        var days = (await DaysOfSlotsAsync(frontOffice, practitionerId, daysAhead)).Select(d => d.Where(s => s.Booked == 0).ToList()).ToList();
        for (var i = 0; i < days.Count; i++)
        {
            for (var j = i + 1; j < days.Count; j++)
            {
                foreach (var slot in days[i])
                {
                    if (days[j].FirstOrDefault(s => s.LocalStart == slot.LocalStart && s.LocalEnd == slot.LocalEnd) is { } later)
                    {
                        return (slot, later);
                    }
                }
            }
        }

        throw new InvalidOperationException("The doctor has no free slot at the same time on two days that week.");
    }

    private static async Task<IReadOnlyList<IGrouping<DateOnly, SlotDto>>> DaysOfSlotsAsync(ApiClient frontOffice, Guid practitionerId, int daysAhead)
    {
        var from = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(IndiaOffset).DateTime).AddDays(daysAhead);
        var availability = await frontOffice.GetAsync<List<PractitionerAvailability>>(
            $"/api/v1/scheduling/slots?practitionerId={practitionerId}&from={from:O}&to={from.AddDays(6):O}&mode=InPerson&includeFull=true");
        return [.. availability.SelectMany(a => a.Slots).GroupBy(s => s.Date).OrderBy(g => g.Key)];
    }

    /// <summary>
    /// Reminder passes at <paramref name="now"/>, as the job runs them, until the appointment's day-before reminder is
    /// recorded. A pass takes the 100 bookings due soonest, and the test database keeps earlier runs' bookings, so it may
    /// take a few passes to reach this one; a booking due sooner that the passes leave out was left out on purpose.
    /// </summary>
    private async Task RemindAsync(DateTimeOffset now, Guid appointmentId)
    {
        for (var pass = 0; pass < 100; pass++)
        {
            await RunReminderPassAsync(now);
            if ((await RemindersAsync(appointmentId)).Contains(AppointmentReminder.DayBefore))
            {
                return;
            }
        }

        throw new InvalidOperationException("The appointment's day-before reminder was not recorded after 100 passes.");
    }

    private async Task RunReminderPassAsync(DateTimeOffset now)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await new AppointmentReminderRunner(
            services.GetRequiredService<HospitalDbContext>(),
            services.GetRequiredService<AppointmentNotifier>(),
            services.GetRequiredService<WaitlistService>(),
            new FixedClock(now),
            services.GetRequiredService<ILogger<AppointmentReminderRunner>>(),
            services.GetRequiredService<IDoctorDutySource>()).RunAsync(Ct);
    }

    /// <summary>
    /// Waits until <paramref name="waiters"/> transactions wait for the doctor's schedule lock (<see cref="AdvisoryLocks.DoctorKey"/>),
    /// as pg_locks shows it.
    /// </summary>
    private Task WaitUntilWaitingForDoctorAsync(Guid doctorId, int waiters = 1) =>
        HeldTransaction.WaitUntilWaitedForAsync(server, AdvisoryLocks.KeyOf(AdvisoryLocks.DoctorKey(doctorId)), waiters, "the doctor's schedule lock");

    /// <summary>The reminders recorded for the booking, sent or skipped (not the leave notice, nor a session's mark).</summary>
    private async Task<List<AppointmentReminder>> RemindersAsync(Guid appointmentId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AppointmentReminderSent>().AsNoTracking()
            .Where(r => r.AppointmentId == appointmentId && (r.Kind == AppointmentReminder.DayBefore || r.Kind == AppointmentReminder.TwoHoursBefore))
            .Select(r => r.Kind)
            .ToListAsync(Ct);
    }

    /// <summary>The booking's notice that the doctor is not available, while it stands.</summary>
    private async Task<AppointmentReminderSent?> NoticeAsync(Guid appointmentId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AppointmentReminderSent>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.AppointmentId == appointmentId && r.Kind == AppointmentReminder.DoctorUnavailable, Ct);
    }

    /// <summary>
    /// Waits until the outbox has queued the messages of every notice due so far (it runs every two seconds), for at most a
    /// minute: a notice is claimed with the save, and its SMS and WhatsApp follow from the outbox, a session change's once its
    /// wait is over (<see cref="WaitPassesAsync"/>). Those still waiting are not waited for.
    /// </summary>
    private async Task NoticesSentAsync()
    {
        for (var waited = TimeSpan.Zero; waited < TimeSpan.FromMinutes(1); waited += TimeSpan.FromMilliseconds(500))
        {
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var now = DateTimeOffset.UtcNow;
                if (!await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<OutboxMessage>().AsNoTracking()
                        .AnyAsync(m => m.Type == StrandedNoticeHandler.MessageType && m.Status == OutboxStatus.Pending && m.NextAttemptAt <= now, Ct))
                {
                    return;
                }
            }

            await Task.Delay(500, Ct);
        }

        throw new ShouldAssertException("The notices' messages were not queued within a minute.");
    }

    /// <summary>
    /// The wait after a session change is over for these bookings' notices (<see cref="StrandedPatientNotifier.SessionChangeWait"/>):
    /// the outbox messages that tell them, still waiting, are due now. Only theirs, so another test's wait is left as it is.
    /// </summary>
    private async Task WaitPassesAsync(params Guid[] appointmentIds)
    {
        var waiting = new List<Guid>();
        foreach (var id in appointmentIds)
        {
            waiting.AddRange((await NoticeBatchesAsync(id)).Where(m => m.Status == OutboxStatus.Pending).Select(m => m.Id));
        }

        var now = DateTimeOffset.UtcNow;
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<OutboxMessage>()
            .Where(m => waiting.Contains(m.Id) && m.Status == OutboxStatus.Pending && m.NextAttemptAt > now)
            .ExecuteUpdateAsync(m => m.SetProperty(x => x.NextAttemptAt, now), Ct);
    }

    /// <summary>The outbox messages that tell the booking's patient the doctor is not available (<see cref="StrandedNoticeHandler"/>).</summary>
    private async Task<List<OutboxMessage>> NoticeBatchesAsync(Guid appointmentId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var batches = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Type == StrandedNoticeHandler.MessageType)
            .OrderByDescending(m => m.CreatedAt)
            .Take(500)
            .ToListAsync(Ct);
        return [.. batches.Where(m => m.Read<StrandedNoticeBatch>().AppointmentIds.Contains(appointmentId))];
    }

    /// <summary>Whether the booking is marked as left without a session (<see cref="AppointmentReminder.SessionStranded"/>).</summary>
    private async Task<bool> MarkedAsync(Guid appointmentId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AppointmentReminderSent>().AsNoTracking()
            .AnyAsync(r => r.AppointmentId == appointmentId && r.Kind == AppointmentReminder.SessionStranded, Ct);
    }

    /// <summary>
    /// The bookings starting after <paramref name="from"/> and up to <paramref name="to"/> that the reminder job leaves out of
    /// its batch, as it reads them: those whose doctor is away for them, or that no session covers.
    /// </summary>
    private async Task<HashSet<Guid>> LeftOutOfRemindersAsync(DateTimeOffset from, DateTimeOffset to)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await StrandedLookup.StrandedBetweenAsync(
            scope.ServiceProvider.GetRequiredService<HospitalDbContext>(), from, to, scope.ServiceProvider.GetRequiredService<IDoctorDutySource>(), Ct);
    }

    /// <summary>The doctor's first free clinic slot from <paramref name="daysAhead"/> days on, away from other tests' days.</summary>
    private static async Task<SlotDto> FreeSlotAsync(ApiClient frontOffice, Guid practitionerId, int daysAhead)
    {
        var from = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(IndiaOffset).DateTime).AddDays(daysAhead);
        var availability = await frontOffice.GetAsync<List<PractitionerAvailability>>(
            $"/api/v1/scheduling/slots?practitionerId={practitionerId}&from={from:O}&to={from.AddDays(6):O}&mode=InPerson&includeFull=false");
        return availability.SelectMany(a => a.Slots).Where(s => s.Available > 0).MinBy(s => s.StartsAt)
               ?? throw new InvalidOperationException("The doctor has no free slot that week.");
    }

    private static async Task<(PatientCreated Patient, string Phone)> RegisterAsync(ApiClient frontOffice)
    {
        var phone = "8" + string.Concat(Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10)));
        var created = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Ms.", FirstName: TestPatients.FirstName("Meena"), MiddleName: null,
            LastName: "Leave" + new string([.. Enumerable.Range(0, 8).Select(_ => (char)('a' + Random.Shared.Next(26)))]), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1975, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null, GuardianName: null,
            GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null, EmergencyContactRelation: null, Occupation: null,
            Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null,
            PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false));
        return (created, phone);
    }

    // The test server sends no SMS or WhatsApp: the messages wait in the outbox.
    private async Task<List<NotificationDelivery>> MessagesAsync(string phone, string type)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var to = Phone.Normalize(phone);
        var messages = await db.Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Type == type)
            .OrderByDescending(m => m.CreatedAt)
            .Take(300)
            .ToListAsync(Ct);
        return [.. messages.Select(m => m.Read<NotificationDelivery>()).Where(d => d.TemplateKey == StrandedPatientNotifier.Template && d.To == to)];
    }

    /// <summary>
    /// The outbox's step for a batch of the bookings' notices (<see cref="StrandedNoticeHandler"/>), as the outbox runs it: in
    /// a scope and transaction of its own, with the hospital's notifications or <paramref name="failing"/> ones, and saved and
    /// committed whatever the step did, as the outbox saves a failed delivery's changes with its outcome. Whether it failed.
    /// </summary>
    private async Task<bool> DeliverNoticeAsync(IReadOnlyList<Guid> appointmentIds, Func<INotificationService, INotificationService>? failing = null)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<HospitalDbContext>();
        var notifications = services.GetRequiredService<INotificationService>();
        var appointments = ActivatorUtilities.CreateInstance<AppointmentNotifier>(services, failing?.Invoke(notifications) ?? notifications);
        var step = ActivatorUtilities.CreateInstance<StrandedPatientNotifier>(services, appointments);
        var failed = false;
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        try
        {
            await step.SendAsync(appointmentIds, Ct);
        }
        catch (InvalidOperationException) when (failing is not null)
        {
            // The delivery failed; the outbox keeps what it changed with its outcome and tries again later.
            failed = true;
        }

        await db.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);
        return failed;
    }

    /// <summary>The hospital's notifications, stopping on the way: just before the messages are queued, or just after.</summary>
    private sealed class StopsOnTheWay(INotificationService inner, bool afterQueueing) : INotificationService
    {
        public IReadOnlyList<Guid> Queue(
            string templateKey,
            NotificationRecipient recipient,
            IReadOnlyDictionary<string, string> values,
            IReadOnlyList<NotificationChannel> channels,
            TimeSpan? expiresIn = null,
            Guid? facilityId = null,
            NotificationDocument? document = null)
        {
            if (afterQueueing)
            {
                inner.Queue(templateKey, recipient, values, channels, expiresIn, facilityId, document);
            }

            throw new InvalidOperationException("The delivery stopped on the way, as at the outbox's time limit.");
        }

        public Task NotifyUsersAsync(
            IEnumerable<Guid> userIds, string title, string? body, string? link, string category, string severity = "info", CancellationToken cancellationToken = default) =>
            inner.NotifyUsersAsync(userIds, title, body, link, category, severity, cancellationToken);

        public Task NotifyPermissionHoldersAsync(
            string permission, Guid? facilityId, string title, string? body, string? link, string category, string severity = "info",
            CancellationToken cancellationToken = default) =>
            inner.NotifyPermissionHoldersAsync(permission, facilityId, title, body, link, category, severity, cancellationToken);
    }

    /// <summary>The hospital's notifications, failing for one patient, as a patient's record that cannot be read would.</summary>
    private sealed class ContactFailsFor(INotificationService inner, Guid patientId) : INotificationService
    {
        public IReadOnlyList<Guid> Queue(
            string templateKey,
            NotificationRecipient recipient,
            IReadOnlyDictionary<string, string> values,
            IReadOnlyList<NotificationChannel> channels,
            TimeSpan? expiresIn = null,
            Guid? facilityId = null,
            NotificationDocument? document = null) =>
            recipient.PatientId == patientId
                ? throw new InvalidOperationException("The patient's contact details could not be read.")
                : inner.Queue(templateKey, recipient, values, channels, expiresIn, facilityId, document);

        public Task NotifyUsersAsync(
            IEnumerable<Guid> userIds, string title, string? body, string? link, string category, string severity = "info", CancellationToken cancellationToken = default) =>
            inner.NotifyUsersAsync(userIds, title, body, link, category, severity, cancellationToken);

        public Task NotifyPermissionHoldersAsync(
            string permission, Guid? facilityId, string title, string? body, string? link, string category, string severity = "info",
            CancellationToken cancellationToken = default) =>
            inner.NotifyPermissionHoldersAsync(permission, facilityId, title, body, link, category, severity, cancellationToken);
    }

    /// <summary>A setting for this test only, put back as it was afterwards.</summary>
    private async Task<IAsyncDisposable> SettingAsync<T>(string key, T value)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        var before = await settings.GetAsync<JsonElement?>(key, cancellationToken: Ct);
        await settings.SetAsync(key, value, cancellationToken: Ct);
        return new Restore(async () =>
        {
            await using var cleanup = server.Services.CreateAsyncScope();
            var restore = cleanup.ServiceProvider.GetRequiredService<ISettingsService>();
            if (before is { } previous)
            {
                await restore.SetAsync(key, previous, cancellationToken: CancellationToken.None);
            }
            else
            {
                await restore.RemoveAsync(key, null, CancellationToken.None);
            }
        });
    }

    private sealed class Restore(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
