using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.HealthCheckups;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A health check-up booked at the main hospital, and a desk clerk who works there and at its annexe, over the real API.
/// Signed in to the annexe, the clerk finds the booking, as a patient's check-ups are read from every branch, but may not
/// mark it a no-show, check it in, mark a stop not done or cancel it: each cancels or charges what is done at the main
/// hospital, and the laboratory finds a test under the branch the user is signed in to. Before, each went through from the
/// annexe, and the no-show, the stop not done and the cancellation cancelled the order's line while the test stayed on the
/// main hospital's worklist. Now each is refused (403 <c>booking.other_facility</c>) and changes nothing; switched to the
/// main hospital, the same clerk marks the stop not done, and the order and the laboratory cancel the test together.
/// </summary>
public sealed class CheckupAtAnotherBranchTests(HospitalServer server)
{
    private const string Bookings = "/api/v1/health-checkups/bookings";
    private const string Sugar = "LAB-FBS";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_clerk_at_another_branch_reads_the_check_up_and_changes_its_tests_only_once_switched_to_its_branch()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var main = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var annexe = await UserFacilityTests.AnnexeInUseAsync(admin);
        try
        {
            // A fasting sugar check-up booked at the main hospital's desk for today: the main hospital's laboratory has the
            // test on its worklist, as the check-up's order has it.
            var patient = await LabVerificationTests.RegisterPatientAsync(server);
            var booking = await BookedAsync(frontOffice, doctor, patient.Id);
            var orderId = booking.OrderId.ShouldNotBeNull();
            var stop = booking.Itinerary.ShouldHaveSingleItem();
            (await SugarAsync(doctor, lab, orderId, patient.Id)).ShouldBe((OrderItemStatus.Ordered, LabOrderItemStatus.Ordered));

            // A clerk of the main hospital's who works at the annexe too, signed in to the annexe, finds the booking.
            var clerk = await ClerkOfBothAsync(annexe);
            await SwitchAsync(clerk, annexe);
            (await clerk.GetAsync<BookingDto>($"{Bookings}/{booking.Id}")).Status.ShouldBe(BookingStatus.Booked);

            // Marking it a no-show from the annexe is refused, and the test stays ordered, on the order and in the laboratory.
            using (var noShow = await clerk.SendRawAsync(HttpMethod.Post, $"{Bookings}/{booking.Id}/no-show"))
            {
                (await SugarAsync(doctor, lab, orderId, patient.Id)).ShouldBe((OrderItemStatus.Ordered, LabOrderItemStatus.Ordered),
                    "the order and the laboratory still agree on the test");
                await ShouldBeAnotherBranchsAsync(noShow, booking.BookingNumber);
            }

            // So is checking the patient in there: the booking stays booked, with nothing charged.
            using (var checkIn = await clerk.SendRawAsync(HttpMethod.Post, $"{Bookings}/{booking.Id}/check-in", new CheckInCheckupRequest(null)))
            {
                await ShouldBeAnotherBranchsAsync(checkIn, booking.BookingNumber);
            }

            (await frontOffice.GetAsync<BookingDto>($"{Bookings}/{booking.Id}")).Status.ShouldBe(BookingStatus.Booked);

            // The patient is checked in at the main hospital. From the annexe, marking the blood draw not done and cancelling
            // the check-up are refused too, and change nothing.
            (await frontOffice.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/check-in", new CheckInCheckupRequest(null)))
                .Status.ShouldBe(BookingStatus.CheckedIn);
            using (var skip = await clerk.SendRawAsync(HttpMethod.Post, $"{Bookings}/{booking.Id}/itinerary/{stop.Id}/skip", new SkipStopRequest("Not fasting")))
            {
                (await SugarAsync(doctor, lab, orderId, patient.Id)).ShouldBe((OrderItemStatus.Ordered, LabOrderItemStatus.Ordered),
                    "the order and the laboratory still agree on the test");
                await ShouldBeAnotherBranchsAsync(skip, booking.BookingNumber);
            }

            using (var cancel = await clerk.SendRawAsync(HttpMethod.Post, $"{Bookings}/{booking.Id}/cancel", new CancelBookingRequest("Went home")))
            {
                (await SugarAsync(doctor, lab, orderId, patient.Id)).ShouldBe((OrderItemStatus.Ordered, LabOrderItemStatus.Ordered),
                    "the order and the laboratory still agree on the test");
                await ShouldBeAnotherBranchsAsync(cancel, booking.BookingNumber);
            }

            var unchanged = await frontOffice.GetAsync<BookingDto>($"{Bookings}/{booking.Id}");
            unchanged.Status.ShouldBe(BookingStatus.CheckedIn);
            unchanged.Itinerary.ShouldHaveSingleItem().Status.ShouldBe(ItineraryStatus.Pending);

            // Switched to the main hospital, as the refusal says, the same clerk marks the blood draw not done: the order and
            // the laboratory cancel the test together.
            await SwitchAsync(clerk, main);
            (await clerk.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/itinerary/{stop.Id}/skip", new SkipStopRequest("Not fasting")))
                .Itinerary.ShouldHaveSingleItem().Status.ShouldBe(ItineraryStatus.Skipped);
            (await SugarAsync(doctor, lab, orderId, patient.Id)).ShouldBe((OrderItemStatus.Cancelled, LabOrderItemStatus.Cancelled));
        }
        finally
        {
            await UserFacilityTests.TakeOutOfUseAsync(admin, annexe);
        }
    }

    /// <summary>A check-up of a fasting sugar, booked at the main hospital's desk for today.</summary>
    private async Task<BookingDto> BookedAsync(ApiClient frontOffice, ApiClient doctor, Guid patientId)
    {
        var sugar = (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?search={Sugar}")).Single(s => s.Code == Sugar);
        var package = await server.SaveCheckupPackageAsync(frontOffice, new SavePackageRequest(
            "HC-AB" + Letters(8), "Fasting sugar screen", null, PackageGender.Any, MinAgeYears: null, MaxAgeYears: null, Price: 600m, IsActive: true,
            [new PackageItemRequest(PackageItemKind.Investigation, sugar.Id, null, PackageGender.Any, null)], Version: null));
        var today = server.Services.GetRequiredService<TimeProvider>().Today();
        var booking = await frontOffice.PostAsync<BookingDto>(Bookings, new BookCheckupRequest(patientId, package.Id, today, null, null));
        booking.Status.ShouldBe(BookingStatus.Booked);
        return booking;
    }

    /// <summary>
    /// A new front-office clerk of the main hospital's, signed in there, who works at the annexe too: given straight in the
    /// database, where an administrator and a second one approving it would give it.
    /// </summary>
    private async Task<ApiClient> ClerkOfBothAsync(Guid annexe)
    {
        var name = "it-desk-" + Guid.NewGuid().ToString("N")[..8];
        var clerk = await server.CreateStaffAccountAsync(name, SystemRoles.FrontOffice);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var userId = await db.Set<User>().Where(u => u.UserName == name).Select(u => u.Id).SingleAsync(Ct);
        db.Add(new UserFacility { UserId = userId, FacilityId = annexe });
        await db.SaveChangesAsync(Ct);
        return clerk;
    }

    /// <summary>The clerk's session switched to the facility, as the Facility menu switches it.</summary>
    private static async Task SwitchAsync(ApiClient clerk, Guid facilityId)
    {
        var switched = await clerk.PostAsync<AuthResult>("/api/v1/auth/switch-facility", new SwitchFacilityRequest(facilityId));
        clerk.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", switched.AccessToken.ShouldNotBeNull());
        (await clerk.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldBe(facilityId);
    }

    /// <summary>The fasting sugar as the doctor's orders have it, and as the main hospital's laboratory has it.</summary>
    private static async Task<(OrderItemStatus Order, LabOrderItemStatus Laboratory)> SugarAsync(ApiClient doctor, ApiClient lab, Guid orderId, Guid patientId)
    {
        var line = (await doctor.GetAsync<OrderDto>($"/api/v1/clinical/orders/{orderId}")).Items.Single(i => i.ServiceCode == Sugar);
        var listed = (await lab.GetAsync<PagedResult<LabOrderListItem>>($"/api/v1/lab/orders?patientId={patientId}")).Items.ShouldHaveSingleItem();
        var test = (await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{listed.Id}")).Items.Single(i => i.TestCode == Sugar);
        return (line.Status, test.Status);
    }

    /// <summary>Refused as another branch's check-up, in words that name it and say where it is changed.</summary>
    private static async Task ShouldBeAnotherBranchsAsync(HttpResponseMessage response, string bookingNumber)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, body);
        var problem = JsonSerializer.Deserialize<JsonElement>(body);
        problem.GetProperty("code").GetString().ShouldBe("booking.other_facility");
        problem.GetProperty("detail").GetString()
            .ShouldBe($"Health checkup {bookingNumber} belongs to another branch, where its tests are done. Switch facility to change it.");
    }

    private static string Letters(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('A' + Random.Shared.Next(26)))]);
}
