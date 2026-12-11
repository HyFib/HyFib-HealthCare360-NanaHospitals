using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Physiotherapy;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Physio;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A doctor's EMR order for physiotherapy over the real API. The order becomes a referral on the physiotherapy list; its line
/// in the EMR goes In progress when the first session is given, and is completed, with the referral as its reference, when the
/// physiotherapist completes the referral. Cancelling the line before any session is given cancels the referral and the
/// sessions booked for it; and a referral the physiotherapist cancels cancels the line, with their reason, as a doctor with
/// the patient's orders open in the EMR is told.
/// </summary>
public sealed class PhysioEmrOrderTests(HospitalServer server)
{
    private const string Orders = "/api/v1/clinical/orders";
    private const string Physio = "/api/v1/physio";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_first_session_given_puts_the_line_in_progress_and_completing_the_referral_completes_it()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var physio = await PhysiotherapistAsync();
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // The doctor orders two sessions: a referral made from the order line waits on the physiotherapy list.
        var order = await doctor.PostAsync<OrderDto>(Orders, OrderOf(patient.Id, await SessionServiceAsync(doctor), 2, "Post TKR day 2: mobilise"));
        var line = order.Items.ShouldHaveSingleItem();
        line.Status.ShouldBe(OrderItemStatus.Ordered);
        var referralId = (await ReferralsAsync(physio, patient.Uhid)).ShouldHaveSingleItem().Id;
        var referral = await ReferralAsync(physio, referralId);
        (referral.OrderItemId, referral.OrderNumber, referral.SessionsOrdered).ShouldBe(((Guid?)line.Id, order.OrderNumber, (int?)2));

        // Assessed, planned and both sessions booked: nothing is given yet, so the line is still Ordered.
        var sessions = await PlannedAsync(physio, referralId, sessions: 2);
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.Ordered);

        // The first session given puts the line in progress; the second changes nothing in the EMR.
        await physio.PostAsync($"{Physio}/sessions/{sessions[0].Id}/attend", Attendance());
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.InProgress);
        await physio.PostAsync($"{Physio}/sessions/{sessions[1].Id}/attend", Attendance());
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.InProgress, "the physiotherapist has not completed the course");

        // The physiotherapist completes the referral: the line is completed, with the referral as its reference.
        await physio.PostAsync($"{Physio}/referrals/{referralId}/complete", new PhysioReasonRequest("Walking with a stick; home exercises taught"));
        var done = await ReferralAsync(physio, referralId);
        done.Status.ShouldBe(PhysioReferralStatus.Completed);
        var completed = await LineAsync(doctor, order.Id);
        (completed.Status, completed.ResultReference, completed.CompletedAt).ShouldBe((OrderItemStatus.Completed, referralId.ToString(), done.ClosedAt));
    }

    [Fact]
    public async Task Cancelling_the_line_before_a_session_is_given_cancels_the_referral_and_the_sessions_booked()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var physio = await PhysiotherapistAsync();
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var order = await doctor.PostAsync<OrderDto>(Orders, OrderOf(patient.Id, await SessionServiceAsync(doctor), 3, notes: null));
        var referralId = (await ReferralsAsync(physio, patient.Uhid)).ShouldHaveSingleItem().Id;
        var sessions = await PlannedAsync(physio, referralId, sessions: 2);

        // The doctor cancels the line: the referral is cancelled, and with it the sessions booked.
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        await doctor.PostAsync<OrderDto>($"{Orders}/items/{order.Items.Single().Id}/cancel", new CancelOrderRequest("Transferred to another hospital"));
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.Cancelled);
        var cancelled = await ReferralAsync(physio, referralId);
        (cancelled.Status, cancelled.CancelReason).ShouldBe((PhysioReferralStatus.Cancelled, "Order cancelled: Transferred to another hospital"));
        cancelled.Sessions.ShouldAllBe(s => s.Status == PhysioSessionStatus.Cancelled);

        // An EMR open on the patient is told once, of the doctor's own cancellation: the referral's, which follows it, finds
        // the line closed and tells it nothing.
        (await emr.AllHeardAsync(order.Id)).Count.ShouldBe(1);

        // No session is recorded on the cancelled referral, and the line stays cancelled.
        using var response = await physio.SendRawAsync(HttpMethod.Post, $"{Physio}/sessions/{sessions[0].Id}/attend", Attendance());
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString().ShouldBe("physio.referral_closed");
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.Cancelled);
    }

    [Fact]
    public async Task A_referral_the_physiotherapist_cancels_cancels_the_line_with_their_reason_and_the_doctors_emr_is_told()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var physio = await PhysiotherapistAsync();
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var order = await doctor.PostAsync<OrderDto>(Orders, OrderOf(patient.Id, await SessionServiceAsync(doctor), 3, notes: null));
        var referralId = (await ReferralsAsync(physio, patient.Uhid)).ShouldHaveSingleItem().Id;
        await PlannedAsync(physio, referralId, sessions: 2);

        // The physiotherapist cancels the referral, planned but with no session given: the doctor, with the patient's orders
        // open in the EMR, is told of the order, and finds the line cancelled, and why.
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        await physio.PostAsync($"{Physio}/referrals/{referralId}/cancel", new PhysioReasonRequest("Wound not healed: refer again after the review"));
        (await emr.HearAsync(order.Id)).PatientId.ShouldBe(patient.Id);
        var line = await LineAsync(doctor, order.Id);
        (line.Status, line.CancelReason).ShouldBe((OrderItemStatus.Cancelled, "Physiotherapy referral cancelled: Wound not healed: refer again after the review"));
        (await doctor.GetAsync<OrderDto>($"{Orders}/{order.Id}")).Status.ShouldBe(ClinicalOrderStatus.Cancelled);

        // On the physiotherapy list the referral keeps the physiotherapist's own words, and the doctor has nothing left to cancel.
        var referral = await ReferralAsync(physio, referralId);
        (referral.Status, referral.CancelReason).ShouldBe((PhysioReferralStatus.Cancelled, "Wound not healed: refer again after the review"));
        var refused = await ClinicalRecordTestData.RefusalAsync(doctor, HttpMethod.Post, $"{Orders}/items/{line.Id}/cancel", new CancelOrderRequest("Not needed"));
        (refused.Status, refused.Code).ShouldBe((HttpStatusCode.UnprocessableEntity, "order_item.closed"));
        (await emr.AllHeardAsync(order.Id)).Count.ShouldBe(1, "nothing on the order changed after the physiotherapist's cancellation");
    }

    private static PlaceOrderRequest OrderOf(Guid patientId, Guid serviceItemId, int quantity, string? notes) => new(
        patientId, EncounterId: null, VisitId: null, AdmissionId: null, OrderPriority.Routine, notes,
        [new OrderLineRequest(serviceItemId, Notes: null, quantity)], OrderSetId: null, ConfirmDuplicates: false);

    /// <summary>The general physiotherapy session, as the EMR's search offers it.</summary>
    private static async Task<Guid> SessionServiceAsync(ApiClient doctor) =>
        (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?category=Physiotherapy&orderable=true&search={PhysioServiceCodes.Session}"))
        .Single(s => s.Code == PhysioServiceCodes.Session).Id;

    /// <summary>A physiotherapist of the test's own: assesses, plans, records sessions and completes referrals.</summary>
    private Task<ApiClient> PhysiotherapistAsync() =>
        server.CreateStaffAccountAsync("it-pt-" + Guid.NewGuid().ToString("N")[..8], SystemRoles.Physiotherapist);

    private static async Task<IReadOnlyList<PhysioReferralListItem>> ReferralsAsync(ApiClient physio, string uhid) =>
        (await physio.GetAsync<PagedResult<PhysioReferralListItem>>($"{Physio}/referrals?search={uhid}")).Items;

    private static async Task<PhysioReferralDetail> ReferralAsync(ApiClient physio, Guid referralId) =>
        await physio.GetAsync<PhysioReferralDetail>($"{Physio}/referrals/{referralId}");

    private static async Task<OrderItemDto> LineAsync(ApiClient doctor, Guid orderId) =>
        (await doctor.GetAsync<OrderDto>($"{Orders}/{orderId}")).Items.ShouldHaveSingleItem();

    /// <summary>The referral assessed, planned, and <paramref name="sessions"/> sessions booked from the day after tomorrow: the sessions, in order.</summary>
    private static async Task<List<PhysioSessionDto>> PlannedAsync(ApiClient physio, Guid referralId, int sessions)
    {
        var path = $"{Physio}/referrals/{referralId}";
        await physio.PostAsync($"{path}/assessments", new RecordPhysioAssessmentRequest(
            PhysioAssessmentType.Initial, "Pain and stiffness of the right knee after the replacement", 6, "Right knee", null, null, "Walks with a frame", null, null));
        await physio.PutAsync($"{path}/plan", new SaveTreatmentPlanRequest(
            [PhysioModality.IFT, PhysioModality.Exercises], "Quadriceps and knee-bending exercises", sessions, 3, 30, DateOnly.FromDateTime(DateTime.UtcNow), null,
            "Walk with a stick", null));
        await physio.PostAsync($"{path}/sessions", new SchedulePhysioSessionsRequest(new DateTimeOffset(DateTime.UtcNow.Date.AddDays(2).AddHours(4), TimeSpan.Zero), sessions, null));
        var booked = (await ReferralAsync(physio, referralId)).Sessions.OrderBy(s => s.SessionNumber).ToList();
        booked.Count.ShouldBe(sessions);
        return booked;
    }

    private static AttendPhysioSessionRequest Attendance() =>
        new([PhysioModality.IFT, PhysioModality.Exercises], "Knee bends to 95 degrees; walking with a frame", 6, 4, 30);
}
