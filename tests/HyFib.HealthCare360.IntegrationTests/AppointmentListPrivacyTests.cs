using System.Net;
using HyFib.HealthCare360.Modules.Engagement.Domain;
using HyFib.HealthCare360.Modules.Engagement.Features.FollowUps;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Appointments;
using HyFib.HealthCare360.Modules.Scheduling.Features.Waitlist;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using static HyFib.HealthCare360.IntegrationTests.FrontOfficeTestKit;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The appointment desk's lists, calendar and waitlist, and the CRM call worklist, follow the restricted-record rule (EHR-07,
/// FO-3) as the OPD queue does: a restricted (VIP) patient the user may not open is named by initials, and the words of a
/// booking whose patient's chart is closed to the user (the reason, the notes) are left out. A booking's details, and the
/// actions that answer with them, are refused for a restricted patient the user may not open, as the details always were.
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
    public async Task Booking_actions_on_a_restricted_patient_the_user_may_not_open_are_refused_and_change_nothing()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var desk = await server.SignInAsync(Users.FrontOffice);
        var doctor = await DoctorIdAsync(server);
        var (vip, _) = await RegisterAsync(desk, "Ambika", vip: true);
        var slots = await FreeSlotsAsync(desk, doctor, daysAhead: 18, count: 2);
        var booking = await BookAsync(admin, vip.Id, doctor, slots[0].StartsAt, "Cardiac review");
        var path = $"/api/v1/scheduling/appointments/{booking.Id}";

        (await StatusAsync(desk, HttpMethod.Post, $"{path}/confirm")).ShouldBe(HttpStatusCode.Forbidden);
        (await StatusAsync(desk, HttpMethod.Post, $"{path}/no-show")).ShouldBe(HttpStatusCode.Forbidden);
        (await StatusAsync(desk, HttpMethod.Post, $"{path}/cancel", new CancelAppointmentRequest(CancellationReason.PatientRequest, null, false)))
            .ShouldBe(HttpStatusCode.Forbidden);
        (await StatusAsync(desk, HttpMethod.Post, $"{path}/reschedule", new RescheduleAppointmentRequest(slots[1].StartsAt, null, null, null)))
            .ShouldBe(HttpStatusCode.Forbidden);
        (await StatusAsync(desk, HttpMethod.Post, "/api/v1/scheduling/appointments", new BookAppointmentRequest(
            vip.Id, doctor, slots[1].StartsAt, AppointmentChannel.Phone, AppointmentVisitType.New, false, "Second opinion", null))).ShouldBe(HttpStatusCode.Forbidden);

        var after = await AppointmentAsync(server, booking.Id);
        (after.Status, after.StartsAt).ShouldBe((AppointmentStatus.Booked, slots[0].StartsAt), "nothing was changed");

        // Whoever may open the record acts as before.
        (await admin.PostAsync<AppointmentDetail>($"{path}/confirm")).Status.ShouldBe(AppointmentStatus.Confirmed);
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

        (await StatusAsync(desk, HttpMethod.Post, "/api/v1/scheduling/waitlist", request)).ShouldBe(HttpStatusCode.Forbidden);
        (await StatusAsync(desk, HttpMethod.Post, $"/api/v1/scheduling/waitlist/{entry.Id}/cancel")).ShouldBe(HttpStatusCode.Forbidden);
        (await WaitlistEntryAsync(server, entry.Id)).Status.ShouldBe(WaitlistStatus.Waiting);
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

    private static DateOnly Day(Modules.Scheduling.Features.Availability.SlotDto slot) => slot.Date;

    private static async Task<HttpStatusCode> StatusAsync(ApiClient client, HttpMethod method, string path, object? body = null)
    {
        using var response = await client.SendRawAsync(method, path, body);
        return response.StatusCode;
    }
}
