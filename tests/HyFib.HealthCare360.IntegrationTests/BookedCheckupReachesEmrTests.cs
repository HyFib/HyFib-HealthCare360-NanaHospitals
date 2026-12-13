using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.HealthCheckups;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A health check-up booked with tests, over the real API: its tests are ordered with the booking, and a doctor with the
/// patient's orders open in the EMR is told the order was placed once the booking has committed, once for the check-up's
/// order, whether the desk booked it or a company's batch did. Its cancellation is in <see cref="CancelledCheckupReachesEmrTests"/>.
/// </summary>
public sealed class BookedCheckupReachesEmrTests(HospitalServer server)
{
    private const string Orders = "/api/v1/clinical/orders";
    private const string Bookings = "/api/v1/health-checkups/bookings";
    private const string Batches = "/api/v1/health-checkups/corporate-batches";
    private const string Cbc = "LAB-CBC";

    [Fact]
    public async Task A_checkup_booked_at_the_desk_orders_its_tests_and_the_doctors_emr_is_told_once()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var packageId = await PackageAsync(frontOffice, doctor);

        // The desk books the check-up while the doctor has the patient's orders open in the EMR.
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        var booking = await frontOffice.PostAsync<BookingDto>(Bookings, new BookCheckupRequest(patient.Id, packageId, Today(), null, null));
        booking.Status.ShouldBe(BookingStatus.Booked);
        var orderId = booking.OrderId.ShouldNotBeNull();

        // The EMR is told the check-up's order was placed, on the facility's topic, and the list it refetches has the
        // check-up's blood count, ordered.
        var told = await emr.HearAsync(orderId, name: ClinicalOrderRealtime.PlacedEvent);
        (told.Topic, told.PatientId).ShouldBe((emr.Topic, patient.Id));
        var order = (await doctor.GetAsync<PagedResult<OrderDto>>($"{Orders}?patientId={patient.Id}")).Items.ShouldHaveSingleItem();
        (order.Id, order.Source).ShouldBe((orderId, OrderSource.HealthCheckup));
        var line = order.Items.ShouldHaveSingleItem();
        (line.ServiceCode, line.Status).ShouldBe((Cbc, OrderItemStatus.Ordered));

        // Once, for the one save; and booking it changed nothing on the order it placed.
        (await emr.AllHeardAsync(orderId, ClinicalOrderRealtime.PlacedEvent)).Count.ShouldBe(1);
        emr.Heard(orderId).ShouldBeEmpty("booking the check-up changed nothing on the order it placed");
    }

    [Fact]
    public async Task A_companys_batch_orders_each_employees_tests_and_the_doctors_emr_is_told_of_each_once()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var company = await CompanyAsync(await server.SignInAsync(HospitalServer.Users.HospitalAdmin));
        var packageId = await PackageAsync(frontOffice, doctor);
        var employees = new[] { (await LabVerificationTests.RegisterPatientAsync(server)).Id, (await LabVerificationTests.RegisterPatientAsync(server)).Id };

        // The desk books the company's drive, one save for every employee, while doctors have the employees' orders open in the EMR.
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        var batch = await frontOffice.PostAsync<CorporateBatchResult>(Batches, new CorporateBatchRequest(
            company.Id, "Anita Rao", "9840012345", "PO-" + Letters(6), packageId, Today(), employees, null));
        batch.Booked.ShouldBe(2);

        // Each employee's check-up order is told placed once the batch has committed, once, with that employee; each order
        // is the check-up's.
        var bookings = (await frontOffice.GetAsync<BatchDetail>($"{Batches}/{batch.BatchId}")).Bookings;
        bookings.Select(b => b.PatientId).ShouldBe(employees, ignoreOrder: true);
        foreach (var booking in bookings)
        {
            var orderId = booking.OrderId.ShouldNotBeNull();
            var told = (await emr.AllHeardAsync(orderId, ClinicalOrderRealtime.PlacedEvent)).ShouldHaveSingleItem();
            (told.Topic, told.PatientId).ShouldBe((emr.Topic, booking.PatientId));
            (await doctor.GetAsync<OrderDto>($"{Orders}/{orderId}")).Source.ShouldBe(OrderSource.HealthCheckup);
        }
    }

    /// <summary>A check-up of a blood count alone: its blood count is ordered with each booking.</summary>
    private async Task<Guid> PackageAsync(ApiClient frontOffice, ApiClient doctor)
    {
        var cbc = (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?search={Cbc}")).Single(s => s.Code == Cbc).Id;
        var package = await server.SaveCheckupPackageAsync(frontOffice, new SavePackageRequest(
            "HC-EB" + Letters(8), "Fever screen", null, PackageGender.Any, MinAgeYears: null, MaxAgeYears: null, Price: 1500m, IsActive: true,
            [new PackageItemRequest(PackageItemKind.Investigation, cbc, null, PackageGender.Any, null)], Version: null));
        return package.Id;
    }

    /// <summary>A company with a tie-up, in the payer master, as the insurance desk adds it and a second person approves it.</summary>
    private Task<PayerDetail> CompanyAsync(ApiClient admin) =>
        server.CreatePayerAsync(admin, new SavePayerRequest(
            $"CO{Letters(8)}", $"Acme Steel {Letters(6)} Ltd", PayerCategory.Corporate, "Meena Iyer", "9876543210", null, null, null, null,
            CreditDays: 45, DefaultCoPayPercent: 0m, PortalUrl: null, IsActive: true, Notes: null, Version: null));

    private DateOnly Today() => server.Services.GetRequiredService<TimeProvider>().Today();

    private static string Letters(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('A' + Random.Shared.Next(26)))]);

    private sealed record BatchDetail(CorporateBatchDto Batch, List<BookingDto> Bookings);
}
