using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.HealthCheckups;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Organization;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A health check-up closed at the desk before its tests are done, over the real API: cancelled or marked a no-show, it
/// cancels the tests ordered with it, and a doctor with the patient's orders open in the EMR is told so once the desk's
/// change has committed, once for the check-up's order, and not at all when nothing was left on it to cancel. The visit's
/// cancellation taking its check-ups with it is in <see cref="ClosedEncounterTests"/>.
/// </summary>
public sealed class CancelledCheckupReachesEmrTests(HospitalServer server)
{
    private const string Orders = "/api/v1/clinical/orders";
    private const string Bookings = "/api/v1/health-checkups/bookings";
    private const string Cbc = "LAB-CBC";

    [Fact]
    public async Task A_checkup_cancelled_at_the_desk_cancels_its_tests_and_the_doctors_emr_is_told_once()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var booking = await BookAsync(frontOffice, doctor, patient.Id);
        var orderId = booking.OrderId.ShouldNotBeNull();

        // The patient calls to cancel while the doctor has the patient's orders open in the EMR.
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        (await frontOffice.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/cancel", new CancelBookingRequest("Travelling, will rebook")))
            .Status.ShouldBe(BookingStatus.Cancelled);

        // The EMR is told of the check-up's order, on the facility's topic, and finds its blood count cancelled with the
        // desk's reason; once, for the one save.
        var told = await emr.HearAsync(orderId);
        (told.Topic, told.PatientId).ShouldBe((emr.Topic, patient.Id));
        (await LineAsync(doctor, orderId)).ShouldBe((OrderItemStatus.Cancelled, "Health checkup cancelled: Travelling, will rebook"));
        (await emr.AllHeardAsync(orderId)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_checkup_marked_a_no_show_cancels_its_tests_and_the_doctors_emr_is_told_once()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var booking = await BookAsync(frontOffice, doctor, patient.Id);
        var orderId = booking.OrderId.ShouldNotBeNull();

        // The patient never comes, and the desk marks the no-show while the doctor has the patient's orders open.
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        (await frontOffice.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/no-show")).Status.ShouldBe(BookingStatus.NoShow);

        (await emr.HearAsync(orderId)).PatientId.ShouldBe(patient.Id);
        (await LineAsync(doctor, orderId)).ShouldBe((OrderItemStatus.Cancelled, "Health checkup no-show"));
        (await emr.AllHeardAsync(orderId)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_checkup_whose_tests_the_doctor_cancelled_already_is_marked_a_no_show_without_telling_the_emr_again()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var booking = await BookAsync(frontOffice, doctor, patient.Id);
        var orderId = booking.OrderId.ShouldNotBeNull();

        // The doctor cancels the check-up's blood count in the EMR (that change is pushed before the call returns) ...
        var line = (await doctor.GetAsync<OrderDto>($"{Orders}/{orderId}")).Items.ShouldHaveSingleItem();
        await doctor.PostAsync<OrderDto>($"{Orders}/items/{line.Id}/cancel", new CancelOrderRequest("Done at another lab last week"));

        // ... and has the orders open when the desk marks the no-show: nothing was left on the order to cancel, so the
        // EMR is told nothing, and the line keeps the doctor's reason.
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        (await frontOffice.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/no-show")).Status.ShouldBe(BookingStatus.NoShow);

        (await emr.AllHeardAsync(orderId)).ShouldBeEmpty("the no-show changed nothing on the order");
        (await LineAsync(doctor, orderId)).ShouldBe((OrderItemStatus.Cancelled, "Done at another lab last week"));
    }

    /// <summary>
    /// A check-up of a blood count alone, booked at the desk for today and not checked in: its blood count is ordered with
    /// the booking.
    /// </summary>
    private async Task<BookingDto> BookAsync(ApiClient frontOffice, ApiClient doctor, Guid patientId)
    {
        var cbc = (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?search={Cbc}")).Single(s => s.Code == Cbc).Id;
        var package = await server.SaveCheckupPackageAsync(frontOffice, new SavePackageRequest(
            "HC-EM" + Letters(8), "Fever screen", null, PackageGender.Any, MinAgeYears: null, MaxAgeYears: null, Price: 1500m, IsActive: true,
            [new PackageItemRequest(PackageItemKind.Investigation, cbc, null, PackageGender.Any, null)], Version: null));
        var today = server.Services.GetRequiredService<TimeProvider>().Today();
        var booking = await frontOffice.PostAsync<BookingDto>(Bookings, new BookCheckupRequest(patientId, package.Id, today, null, null));
        booking.Status.ShouldBe(BookingStatus.Booked);
        return booking;
    }

    /// <summary>The status and cancellation reason of the order's one line, as the doctor reads it.</summary>
    private static async Task<(OrderItemStatus Status, string? CancelReason)> LineAsync(ApiClient doctor, Guid orderId)
    {
        var line = (await doctor.GetAsync<OrderDto>($"{Orders}/{orderId}")).Items.ShouldHaveSingleItem();
        return (line.Status, line.CancelReason);
    }

    private static string Letters(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('A' + Random.Shared.Next(26)))]);
}
