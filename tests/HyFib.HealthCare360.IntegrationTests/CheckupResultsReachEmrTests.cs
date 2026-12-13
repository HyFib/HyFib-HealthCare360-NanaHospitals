using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.HealthCheckups;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabSamples;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A health check-up's tests, over the real API: the laboratory releases each as its result is ready, which completes its line
/// on the order the booking placed, and the order with the last of them, and a doctor with the patient's orders open in the
/// EMR is told of each release once it has committed. The check-up's order names no doctor and no encounter, and is told as a
/// doctor's order is (<see cref="ReleasedReportReachesEmrTests"/>). Its booking is in <see cref="BookedCheckupReachesEmrTests"/>,
/// its cancellation in <see cref="CancelledCheckupReachesEmrTests"/>.
/// </summary>
public sealed class CheckupResultsReachEmrTests(HospitalServer server)
{
    private const string Orders = "/api/v1/clinical/orders";
    private const string Bookings = "/api/v1/health-checkups/bookings";
    private const string Sugar = "LAB-FBS";
    private const string Crp = "LAB-CRP";

    [Fact]
    public async Task Each_test_of_a_checkup_the_laboratory_releases_completes_its_line_and_the_doctors_emr_is_told_of_each_release_once()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // The desk books a check-up of a fasting sugar and a CRP, each drawn in a tube of its own, and checks the patient in.
        var booking = await frontOffice.PostAsync<BookingDto>(Bookings,
            new BookCheckupRequest(patient.Id, await PackageAsync(frontOffice, doctor), Today(), null, null));
        var orderId = booking.OrderId.ShouldNotBeNull();
        (await frontOffice.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/check-in", new CheckInCheckupRequest(null))).Status
            .ShouldBe(BookingStatus.CheckedIn);

        // The lab draws both tubes, which the package has paid for, receives them and measures both.
        var listed = (await lab.GetAsync<PagedResult<LabOrderListItem>>($"/api/v1/lab/orders?patientId={patient.Id}")).Items.ShouldHaveSingleItem();
        var accession = await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{listed.Id}");
        await lab.PostAsync<List<SampleLabel>>($"/api/v1/lab/orders/{accession.Id}/collect", new CollectSamplesRequest(null, null, null));
        (await lab.PostAsync<List<ReceiveOutcome>>("/api/v1/lab/samples/receive", new ReceiveSamplesRequest([.. accession.Samples.Select(s => s.Barcode)])))
            .ShouldAllBe(o => o.Received);
        var values = new Dictionary<string, string> { [Sugar] = "96", [Crp] = "3.2" };
        var measured = new List<ResultSheetLine>();
        foreach (var tube in accession.Samples)
        {
            measured.AddRange(await LabVerificationTests.EnterAsync(lab, new CreatedSample(tube.Id, tube.Barcode, tube.Container, tube.Section, tube.Tests), values));
        }

        // The doctor reviewing the check-up has the patient's orders open in the EMR when the pathologist releases the sugar.
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        await ReleaseAsync(pathologist, measured, Sugar);

        // The EMR is told, once, and the list it reads again has the sugar completed by its report and the CRP still to come.
        var told = await emr.HearAsync(orderId);
        (told.Topic, told.PatientId).ShouldBe((emr.Topic, patient.Id));
        var order = await OrderAsync(doctor, patient.Id);
        (order.Id, order.Source, order.Status).ShouldBe((orderId, OrderSource.HealthCheckup, ClinicalOrderStatus.Active));
        Line(order, Sugar).Status.ShouldBe(OrderItemStatus.Completed);
        Line(order, Sugar).ResultReference.ShouldNotBeNull();
        Line(order, Crp).Status.ShouldBe(OrderItemStatus.Ordered);
        (await emr.AllHeardAsync(orderId)).Count.ShouldBe(1);

        // The pathologist releases the CRP: the EMR is told again, once, and finds the check-up's tests all done.
        await ReleaseAsync(pathologist, measured, Crp);
        await emr.HearAsync(orderId, nth: 2);
        order = await OrderAsync(doctor, patient.Id);
        order.Status.ShouldBe(ClinicalOrderStatus.Completed);
        order.Items.ShouldAllBe(i => i.Status == OrderItemStatus.Completed);
        (await emr.AllHeardAsync(orderId)).Count.ShouldBe(2);
    }

    /// <summary>The pathologist verifies the result of the test <paramref name="code"/>, its tube's alone, and releases it.</summary>
    private static async Task ReleaseAsync(ApiClient pathologist, IEnumerable<ResultSheetLine> measured, string code)
    {
        var outcome = await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify",
            new VerifyResultsRequest([measured.Single(l => l.TestCode == code).AsSeen()], null, null, Release: true));
        outcome.ReleasedItemIds.Count.ShouldBe(1);
    }

    /// <summary>The patient's orders, as the EMR's orders panel reads them: the check-up's alone.</summary>
    private static async Task<OrderDto> OrderAsync(ApiClient doctor, Guid patientId) =>
        (await doctor.GetAsync<PagedResult<OrderDto>>($"{Orders}?patientId={patientId}")).Items.ShouldHaveSingleItem();

    private static OrderItemDto Line(OrderDto order, string code) => order.Items.Single(i => i.ServiceCode == code);

    /// <summary>A check-up of a fasting sugar and a CRP: both are ordered with each booking.</summary>
    private async Task<Guid> PackageAsync(ApiClient frontOffice, ApiClient doctor)
    {
        var tests = new List<PackageItemRequest>();
        foreach (var code in new[] { Sugar, Crp })
        {
            var service = (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?search={code}")).Single(s => s.Code == code);
            tests.Add(new PackageItemRequest(PackageItemKind.Investigation, service.Id, null, PackageGender.Any, null));
        }

        var package = await server.SaveCheckupPackageAsync(frontOffice, new SavePackageRequest(
            "HC-RS" + Letters(8), "Sugar and CRP screen", null, PackageGender.Any, MinAgeYears: null, MaxAgeYears: null, Price: 900m, IsActive: true,
            tests, Version: null));
        return package.Id;
    }

    private DateOnly Today() => server.Services.GetRequiredService<TimeProvider>().Today();

    private static string Letters(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('A' + Random.Shared.Next(26)))]);
}
