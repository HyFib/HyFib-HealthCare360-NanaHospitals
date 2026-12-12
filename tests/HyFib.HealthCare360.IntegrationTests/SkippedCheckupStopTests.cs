using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.HealthCheckups;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Imaging;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A stop of a health check-up marked not done at the desk, over the real API: the tests the check-up's order has for that
/// stop, and only those, are cancelled with the desk's reason, so they leave the laboratory's worklist and the investigations
/// of the patient's check-up report, and a doctor with the patient's orders open in the EMR is told once the skip has
/// committed. A consultation stop has no test of its own, even in the department of one, and a stop planned before stops
/// kept their tests leaves them to their department, as before.
/// </summary>
public sealed class SkippedCheckupStopTests(HospitalServer server)
{
    private const string Orders = "/api/v1/clinical/orders";
    private const string Bookings = "/api/v1/health-checkups/bookings";
    private const string Sugar = "LAB-FBS";
    private const string Crp = "LAB-CRP";
    private const string ChestXray = "RAD-XR-CHEST";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Skipping_the_sample_collection_cancels_its_blood_tests_and_not_the_x_ray_and_the_doctors_emr_is_told_once()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // A check-up of a fasting sugar and a CRP, a chest X-ray and the radiologist's review, checked in: the blood is drawn at
        // one stop, and the X-ray and the review are two stops of the same department.
        var booking = await CheckedInAsync(frontOffice, doctor, patient.Id,
            await TestAsync(doctor, Sugar), await TestAsync(doctor, Crp), await TestAsync(doctor, ChestXray),
            new PackageItemRequest(PackageItemKind.Consultation, null, "RAD", PackageGender.Any, null));
        var orderId = booking.OrderId.ShouldNotBeNull();
        booking.Itinerary.Count.ShouldBe(3);
        var (samples, xray, review) = (booking.Itinerary[0], booking.Itinerary[1], booking.Itinerary[2]);
        samples.Description.ShouldStartWith("Sample collection: ");
        review.Description.ShouldStartWith("Consultation — ");
        xray.DepartmentId.ShouldNotBeNull().ShouldBe(review.DepartmentId.ShouldNotBeNull());
        var xrayLine = await LineIdAsync(doctor, orderId, ChestXray);
        var xrayStudy = await StudyStatusAsync(xrayLine);
        xrayStudy.ShouldNotBe(ImagingStudyStatus.Cancelled);

        // The patient has not fasted and will not give blood today. The desk marks the sample collection not done while the
        // doctor reviewing the check-up has the patient's orders open in the EMR.
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        var skipped = await SkipAsync(frontOffice, booking.Id, samples.Id, "Not fasting; declined the blood draw");
        skipped.Itinerary.Single(i => i.Id == samples.Id).ShouldSatisfyAllConditions(
            s => s.Status.ShouldBe(ItineraryStatus.Skipped),
            s => s.Notes.ShouldBe("Not fasting; declined the blood draw"));

        // The EMR is told of the check-up's order, and finds the two blood tests cancelled with the desk's reason and the
        // X-ray still ordered; once, for the one skip.
        (await emr.HearAsync(orderId)).PatientId.ShouldBe(patient.Id);
        var lines = await LinesAsync(doctor, orderId);
        lines[Sugar].ShouldBe((OrderItemStatus.Cancelled, "Health checkup stop skipped: Not fasting; declined the blood draw"));
        lines[Crp].ShouldBe((OrderItemStatus.Cancelled, "Health checkup stop skipped: Not fasting; declined the blood draw"));
        lines[ChestXray].ShouldBe((OrderItemStatus.Ordered, null));
        (await emr.AllHeardAsync(orderId)).Count.ShouldBe(1);

        // The laboratory has nothing left to draw for the check-up, and radiology still has its X-ray to take.
        var accession = await AccessionAsync(lab, patient.Id);
        accession.Items.Select(i => i.TestCode).ShouldBe([Crp, Sugar], ignoreOrder: true);
        accession.Items.ShouldAllBe(i => i.Status == LabOrderItemStatus.Cancelled);
        accession.Status.ShouldBe(LabOrderStatus.Cancelled);
        (await StudyStatusAsync(xrayLine)).ShouldBe(xrayStudy);

        // The patient's check-up report no longer lists the blood tests among its investigations, so it does not print them
        // as pending; the X-ray is still pending, and the sample collection is printed not done, with the desk's reason.
        var names = (await doctor.GetAsync<OrderDto>($"{Orders}/{orderId}")).Items.ToDictionary(i => i.ServiceCode, i => Html.Encode(i.ServiceName));
        var report = (await frontOffice.GetAsync<PrintableDocumentDto>($"{Bookings}/{booking.Id}/report/document")).Html;
        var investigations = Section(report, "<h2>Investigations</h2>", "<h2>Check-up stations</h2>");
        investigations.ShouldContain($"<tr><td>{names[ChestXray]}</td><td>Pending</td></tr>");
        investigations.ShouldNotContain(names[Sugar]);
        investigations.ShouldNotContain(names[Crp]);
        report.ShouldContain($"<td>Not done</td><td>{Html.Encode("Not fasting; declined the blood draw")}</td>");

        // The radiologist is away, and the review is marked not done too: a consultation, it has no test of its own, so the
        // X-ray of its department is still to be taken, and the EMR is told nothing more.
        (await SkipAsync(frontOffice, booking.Id, review.Id, "Radiologist on leave; review by tele-consultation"))
            .Itinerary.Single(i => i.Id == review.Id).Status.ShouldBe(ItineraryStatus.Skipped);
        (await LinesAsync(doctor, orderId))[ChestXray].ShouldBe((OrderItemStatus.Ordered, null));
        (await StudyStatusAsync(xrayLine)).ShouldBe(xrayStudy);
        (await emr.AllHeardAsync(orderId)).Count.ShouldBe(1, "skipping a stop with no test of its own changes nothing on the order");
    }

    [Fact]
    public async Task The_longest_reason_the_desk_may_give_is_kept_on_the_line_to_what_a_line_holds()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var booking = await CheckedInAsync(frontOffice, doctor, patient.Id, await TestAsync(doctor, Sugar));

        // A reason of 300 characters, the most the desk may type, is kept whole on the stop; the line keeps the first 300
        // characters of the cancellation reason made from it.
        var reason = "Declined the blood draw: " + new string('x', 275);
        var skipped = await SkipAsync(frontOffice, booking.Id, booking.Itinerary.ShouldHaveSingleItem().Id, reason);

        skipped.Itinerary.ShouldHaveSingleItem().Notes.ShouldBe(reason);
        (await LinesAsync(doctor, booking.OrderId.ShouldNotBeNull()))[Sugar]
            .ShouldBe((OrderItemStatus.Cancelled, ("Health checkup stop skipped: " + reason)[..300]));
    }

    [Fact]
    public async Task A_stop_planned_before_stops_kept_their_tests_is_skipped_and_leaves_its_tests_to_their_department()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var booking = await CheckedInAsync(frontOffice, doctor, patient.Id, await TestAsync(doctor, Sugar));
        var orderId = booking.OrderId.ShouldNotBeNull();
        var stop = booking.Itinerary.ShouldHaveSingleItem();

        // The stop as one planned before this release keeps it: without its tests.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<ItineraryItem>().IgnoreQueryFilters()
                .Where(i => i.Id == stop.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.OrderItemIds, (List<Guid>?)null), Ct)).ShouldBe(1);
        }

        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        (await SkipAsync(frontOffice, booking.Id, stop.Id, "Not fasting")).Itinerary.ShouldHaveSingleItem().Status.ShouldBe(ItineraryStatus.Skipped);

        (await LinesAsync(doctor, orderId))[Sugar].ShouldBe((OrderItemStatus.Ordered, null));
        (await emr.AllHeardAsync(orderId)).ShouldBeEmpty("the skip changed nothing on the order");
    }

    private static Task<BookingDto> SkipAsync(ApiClient frontOffice, Guid bookingId, Guid stopId, string reason) =>
        frontOffice.PostAsync<BookingDto>($"{Bookings}/{bookingId}/itinerary/{stopId}/skip", new SkipStopRequest(reason));

    /// <summary>A check-up of <paramref name="items"/>, booked at the desk for today and checked in.</summary>
    private async Task<BookingDto> CheckedInAsync(ApiClient frontOffice, ApiClient doctor, Guid patientId, params PackageItemRequest[] items)
    {
        var package = await server.SaveCheckupPackageAsync(frontOffice, new SavePackageRequest(
            "HC-SK" + Letters(8), "Skipped stop screen", null, PackageGender.Any, MinAgeYears: null, MaxAgeYears: null, Price: 1200m, IsActive: true,
            [.. items], Version: null));
        var today = server.Services.GetRequiredService<TimeProvider>().Today();
        var booking = await frontOffice.PostAsync<BookingDto>(Bookings, new BookCheckupRequest(patientId, package.Id, today, null, null));
        var checkedIn = await frontOffice.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/check-in", new CheckInCheckupRequest(null));
        checkedIn.Status.ShouldBe(BookingStatus.CheckedIn);
        return checkedIn;
    }

    private static async Task<PackageItemRequest> TestAsync(ApiClient doctor, string code)
    {
        var service = (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?search={code}")).Single(s => s.Code == code);
        return new PackageItemRequest(PackageItemKind.Investigation, service.Id, null, PackageGender.Any, null);
    }

    /// <summary>The status and cancellation reason of each line of the order, by its service's code, as the doctor reads them.</summary>
    private static async Task<Dictionary<string, (OrderItemStatus Status, string? CancelReason)>> LinesAsync(ApiClient doctor, Guid orderId) =>
        (await doctor.GetAsync<OrderDto>($"{Orders}/{orderId}")).Items.ToDictionary(i => i.ServiceCode, i => (i.Status, i.CancelReason));

    private static async Task<Guid> LineIdAsync(ApiClient doctor, Guid orderId, string code) =>
        (await doctor.GetAsync<OrderDto>($"{Orders}/{orderId}")).Items.Single(i => i.ServiceCode == code).Id;

    /// <summary>The patient's one lab accession, made from the check-up's order.</summary>
    private static async Task<LabOrderDetail> AccessionAsync(ApiClient lab, Guid patientId)
    {
        var listed = (await lab.GetAsync<PagedResult<LabOrderListItem>>($"/api/v1/lab/orders?patientId={patientId}")).Items.ShouldHaveSingleItem();
        return await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{listed.Id}");
    }

    /// <summary>The status of the imaging study made from an order line.</summary>
    private async Task<ImagingStudyStatus> StudyStatusAsync(Guid orderItemId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<ImagingStudy>().IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.SourceOrderItemId == orderItemId).Select(s => s.Status).SingleAsync(Ct);
    }

    /// <summary>The part of a document's HTML from one heading up to the next.</summary>
    private static string Section(string html, string heading, string next)
    {
        var start = html.IndexOf(heading, StringComparison.Ordinal);
        start.ShouldBeGreaterThanOrEqualTo(0, $"the document has no {heading}");
        var end = html.IndexOf(next, start, StringComparison.Ordinal);
        end.ShouldBeGreaterThan(start, $"the document has no {next} after {heading}");
        return html[start..end];
    }

    private static string Letters(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('A' + Random.Shared.Next(26)))]);
}
