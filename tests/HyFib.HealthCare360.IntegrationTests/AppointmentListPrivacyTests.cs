using System.Net;
using HyFib.HealthCare360.Modules.Engagement.Domain;
using HyFib.HealthCare360.Modules.Engagement.Features.Feedback;
using HyFib.HealthCare360.Modules.Engagement.Features.FollowUps;
using HyFib.HealthCare360.Modules.Engagement.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Appointments;
using HyFib.HealthCare360.Modules.Scheduling.Features.Schedules;
using HyFib.HealthCare360.Modules.Scheduling.Features.Waitlist;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using static HyFib.HealthCare360.IntegrationTests.FrontOfficeTestKit;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The appointment desk's lists, calendar and waitlist, and the CRM call worklist, follow the restricted-record rule (EHR-07,
/// FO-3) as the OPD queue does: a restricted (VIP) patient the user may not open is named by initials, and the words of a
/// booking whose patient's chart is closed to the user (the reason, the notes) are left out. The desk still books and manages
/// a restricted patient's bookings, and what the actions answer with is masked the same way; only opening a booking's
/// details is refused, as it always was.
/// </summary>
public sealed class AppointmentListPrivacyTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_desk_sees_a_restricted_patient_by_initials_and_no_booking_words_of_a_chart_closed_to_it()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (vip, _) = await RegisterAsync(desk, "Rukmini", vip: true);
        var (confidential, _) = await RegisterAsync(desk, "Vasuki");
        await PutInCategoryAsync(server, confidential.Id, SensitiveCategory.MentalHealth);
        var (ordinary, _) = await RegisterAsync(desk, "Padma");
        var slots = await FreeSlotsAsync(desk, doctor, daysAhead: 17, count: 3);
        var vipBooking = await BookAsync(admin, vip.Id, doctor, slots[0].StartsAt, "Cardiac review", "Prefers the side entrance");
        var confidentialBooking = await BookAsync(desk, confidential.Id, doctor, slots[1].StartsAt, "Review of depression", "Bring last prescription");
        var ordinaryBooking = await BookAsync(desk, ordinary.Id, doctor, slots[2].StartsAt, "Fever");
        var list = $"/api/v1/scheduling/appointments?practitionerId={doctor}&from={Day(slots[0]):O}&to={Day(slots[2]):O}&pageSize=200";

        var asAdmin = (await admin.GetAsync<PagedResult<AppointmentListItem>>(list)).Items;
        var vipName = asAdmin.Single(a => a.Id == vipBooking.Id).PatientName;
        asAdmin.Single(a => a.Id == vipBooking.Id).Reason.ShouldBe("Cardiac review", "whoever may open the record sees it all");

        var asDesk = (await desk.GetAsync<PagedResult<AppointmentListItem>>(list)).Items;
        asDesk.Single(a => a.Id == vipBooking.Id).ShouldSatisfyAllConditions(
            a => a.PatientName.ShouldBe(PatientNames.Restricted(vipName)),
            a => a.Uhid.ShouldBe(vip.Uhid, "the UHID stays, so the desk can tell the booking apart"),
            a => a.Reason.ShouldBeNull());
        asDesk.Single(a => a.Id == confidentialBooking.Id).ShouldSatisfyAllConditions(
            a => a.PatientName.ShouldNotContain("(restricted)", Case.Sensitive, "the patient is still called by name"),
            a => a.Reason.ShouldBeNull("the reason names the care"));
        asDesk.Single(a => a.Id == ordinaryBooking.Id).Reason.ShouldBe("Fever");

        var calendar = await desk.GetAsync<List<CalendarAppointment>>(
            $"/api/v1/scheduling/appointments/calendar?practitionerId={doctor}&from={Day(slots[0]):O}&to={Day(slots[2]):O}");
        calendar.Single(a => a.Id == vipBooking.Id).PatientName.ShouldBe(PatientNames.Restricted(vipName));

        // The details: a restricted record's refused; a confidential chart's without the booking's words.
        (await StatusAsync(desk, HttpMethod.Get, $"/api/v1/scheduling/appointments/{vipBooking.Id}")).ShouldBe(HttpStatusCode.Forbidden);
        var detail = await desk.GetAsync<AppointmentDetail>($"/api/v1/scheduling/appointments/{confidentialBooking.Id}");
        detail.Reason.ShouldBeNull();
        detail.Notes.ShouldBeNull();
        (await admin.GetAsync<AppointmentDetail>($"/api/v1/scheduling/appointments/{confidentialBooking.Id}")).Notes.ShouldBe("Bring last prescription");
    }

    [Fact]
    public async Task The_desk_manages_a_restricted_patients_bookings_and_gets_them_back_masked()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (vip, vipPhone) = await RegisterAsync(desk, "Ambika", vip: true);
        var slots = await FreeSlotsAsync(desk, doctor, daysAhead: 18, count: 3);
        var fullName = (await BookAsync(admin, vip.Id, doctor, slots[2].StartsAt, "Cardiac review")).PatientName;

        // The desk books, confirms, moves and cancels a VIP's bookings, as for anyone: what comes back names the patient by
        // initials and leaves out the booking's words, as the lists do.
        var booked = await BookAsync(desk, vip.Id, doctor, slots[0].StartsAt, "Cardiac review", "Prefers the side entrance");
        Masked(booked);
        var path = $"/api/v1/scheduling/appointments/{booked.Id}";
        Masked(await desk.PostAsync<AppointmentDetail>($"{path}/confirm"));
        var moved = await desk.PostAsync<AppointmentDetail>($"{path}/reschedule", new RescheduleAppointmentRequest(slots[1].StartsAt, null, null, null));
        Masked(moved);
        var cancelled = await desk.PostAsync<AppointmentDetail>(
            $"/api/v1/scheduling/appointments/{moved.Id}/cancel", new CancelAppointmentRequest(CancellationReason.PatientRequest, "Admitted for cardiac care", false));
        Masked(cancelled);
        cancelled.Status.ShouldBe(AppointmentStatus.Cancelled);

        // Opening the booking is still refused, and whoever may open the record sees it all.
        (await StatusAsync(desk, HttpMethod.Get, path)).ShouldBe(HttpStatusCode.Forbidden);
        var full = await admin.GetAsync<AppointmentDetail>(path);
        (full.PatientName, full.Reason).ShouldBe((fullName, "Cardiac review"));

        void Masked(AppointmentDetail detail)
        {
            detail.PatientName.ShouldBe(PatientNames.Restricted(fullName));
            detail.Uhid.ShouldBe(vip.Uhid);
            detail.Phone.ShouldBe(Phone.Mask(Phone.Normalize(vipPhone)), "the number is masked, as the lists show it");
            detail.Reason.ShouldBeNull();
            detail.Notes.ShouldBeNull();
            detail.CancelReason.ShouldBeNull("why it was cancelled names the care too");
            detail.History.ShouldAllBe(h => h.Note == null);
        }
    }

    [Fact]
    public async Task The_waitlist_names_a_restricted_patient_by_initials_without_the_requests_notes()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (vip, _) = await RegisterAsync(desk, "Kanaka", vip: true);
        var from = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromMinutes(330)).DateTime).AddDays(20);
        var request = new AddToWaitlistRequest(vip.Id, doctor, from, from.AddDays(3), PreferredSession.Any, false, AppointmentChannel.Phone, "Needs a wheelchair at the gate");
        var entry = await admin.PostAsync<WaitlistEntryDto>("/api/v1/scheduling/waitlist", request);

        var seen = (await desk.GetAsync<PagedResult<WaitlistEntryDto>>($"/api/v1/scheduling/waitlist?practitionerId={doctor}&pageSize=200")).Items
            .Single(w => w.Id == entry.Id);
        seen.ShouldSatisfyAllConditions(
            w => w.PatientName.ShouldBe(PatientNames.Restricted(entry.PatientName)),
            w => w.Notes.ShouldBeNull(),
            w => w.Uhid.ShouldBe(vip.Uhid));

        // The desk adds and cancels a VIP's requests too, and gets them back masked.
        await desk.PostAsync($"/api/v1/scheduling/waitlist/{entry.Id}/cancel");
        (await WaitlistEntryAsync(server, entry.Id)).Status.ShouldBe(WaitlistStatus.Cancelled);
        var added = await desk.PostAsync<WaitlistEntryDto>("/api/v1/scheduling/waitlist", request);
        added.ShouldSatisfyAllConditions(
            w => w.PatientName.ShouldBe(PatientNames.Restricted(entry.PatientName)),
            w => w.Notes.ShouldBeNull());
    }

    [Fact]
    public async Task The_crm_call_worklist_names_a_restricted_patient_by_initials()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var desk = await server.SignInAsync(Users.FrontOffice);
        var (vip, _) = await RegisterAsync(desk, "Sharada", vip: true);
        var due = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromMinutes(330)).DateTime).AddDays(3);
        await admin.PostAsync<Guid>("/api/v1/crm/follow-ups", new CreateFollowUpRequest(vip.Id, null, FollowUpType.ChronicReview, due, null, FollowUpPriority.Normal, null));
        var name = "it-crm-" + Guid.NewGuid().ToString("N")[..8];
        await server.CreateStaffAccountAsync(name, SystemRoles.CrmExecutive);
        var (crm, _) = await server.SignInNewSessionAsync(name);
        var path = $"/api/v1/crm/follow-ups?search={vip.Uhid}&pageSize=50";

        var fullName = (await admin.GetAsync<PagedResult<FollowUpListItem>>(path)).Items.ShouldHaveSingleItem().PatientName;
        var task = (await crm.GetAsync<PagedResult<FollowUpListItem>>(path)).Items.ShouldHaveSingleItem();
        (task.PatientName, task.Uhid).ShouldBe((PatientNames.Restricted(fullName), vip.Uhid));
        fullName.ShouldNotContain("(restricted)", Case.Sensitive);
    }

    [Fact]
    public async Task A_restricted_patients_feedback_opens_only_to_staff_who_may_open_the_record()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var desk = await server.SignInAsync(Users.FrontOffice);
        var (vip, _) = await RegisterAsync(desk, "Pushpavalli", vip: true);
        var (ordinary, _) = await RegisterAsync(desk, "Janaki");
        var form = (await admin.GetAsync<List<FeedbackFormDto>>("/api/v1/feedback/forms?activeOnly=true"))
            .First(f => f.Aspects.Contains(FeedbackAspect.Overall));
        var ratings = new RatingsInput(null, null, null, null, null, null, Overall: 5);
        var fromVip = await admin.PostAsync<FeedbackOutcome>("/api/v1/feedback/responses",
            new StaffFeedbackRequest(form.Id, vip.Id, null, ratings, form.IncludesNps ? 9 : null, null, false, null));
        var fromOrdinary = await admin.PostAsync<FeedbackOutcome>("/api/v1/feedback/responses",
            new StaffFeedbackRequest(form.Id, ordinary.Id, null, ratings, form.IncludesNps ? 9 : null, null, false, null));
        var name = "it-crm-" + Guid.NewGuid().ToString("N")[..8];
        await server.CreateStaffAccountAsync(name, SystemRoles.CrmExecutive);
        var (crm, _) = await server.SignInNewSessionAsync(name);

        // The response names the patient: a VIP's opens only to staff who may open the record, as the record does.
        (await StatusAsync(crm, HttpMethod.Get, $"/api/v1/feedback/responses/{fromVip.ResponseId}")).ShouldBe(HttpStatusCode.Forbidden);
        (await admin.GetAsync<FeedbackResponseDetail>($"/api/v1/feedback/responses/{fromVip.ResponseId}")).Uhid.ShouldBe(vip.Uhid);
        (await crm.GetAsync<FeedbackResponseDetail>($"/api/v1/feedback/responses/{fromOrdinary.ResponseId}")).Uhid.ShouldBe(ordinary.Uhid);
    }

    [Fact]
    public async Task The_patients_a_doctors_block_strands_name_a_restricted_patient_by_initials()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (vip, _) = await RegisterAsync(desk, "Hemalatha", vip: true);
        var slot = (await FreeSlotsAsync(desk, doctor, daysAhead: 22)).Single();
        var booking = await BookAsync(admin, vip.Id, doctor, slot.StartsAt, "Cardiac review");
        var local = slot.StartsAt.ToOffset(TimeSpan.FromMinutes(330));
        var start = TimeOnly.FromDateTime(local.DateTime);
        var saved = await admin.PostAsync<ScheduleSaved>("/api/v1/scheduling/exceptions", new SaveScheduleExceptionRequest(
            doctor, ScheduleExceptionType.Block, DateOnly.FromDateTime(local.DateTime), DateOnly.FromDateTime(local.DateTime), start,
            start.AddMinutes(60), "Called to an emergency surgery", AllFacilities: true, DepartmentId: null, SlotMinutes: null,
            CapacityPerSlot: null, Mode: null, Room: null, Version: null));
        try
        {
            // Whoever may open the record sees the name in full; the desk sees initials, in the list and when it tells them.
            saved.AffectedAppointments.Single(a => a.Id == booking.Id).PatientName.ShouldBe(booking.PatientName);
            var path = $"/api/v1/scheduling/exceptions/{saved.Id}";
            var listed = (await desk.GetAsync<StrandedPatients>($"{path}/stranded")).Patients.Single(p => p.AppointmentId == booking.Id);
            (listed.PatientName, listed.PatientId).ShouldBe((PatientNames.Restricted(booking.PatientName), vip.Id));
            var told = (await desk.PostAsync<StrandedPatients>($"{path}/notify-patients")).Patients.Single(p => p.AppointmentId == booking.Id);
            told.PatientName.ShouldBe(PatientNames.Restricted(booking.PatientName));
        }
        finally
        {
            using (await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/scheduling/exceptions/{saved.Id}"))
            {
            }

            await desk.PostAsync<AppointmentDetail>(
                $"/api/v1/scheduling/appointments/{booking.Id}/cancel", new CancelAppointmentRequest(CancellationReason.PatientRequest, null, false));
        }
    }

    private static DateOnly Day(Modules.Scheduling.Features.Availability.SlotDto slot) => slot.Date;

    private static async Task<HttpStatusCode> StatusAsync(ApiClient client, HttpMethod method, string path, object? body = null)
    {
        using var response = await client.SendRawAsync(method, path, body);
        return response.StatusCode;
    }
}
