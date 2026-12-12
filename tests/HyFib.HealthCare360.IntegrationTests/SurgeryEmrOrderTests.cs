using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Ot;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A doctor's EMR order for an operation over the real API. The order becomes a request on the OT list. An operation the
/// theatre desk puts off is still to be done, so its line in the EMR stays open; one the desk cancels cancels the line, with
/// the desk's reason.
/// </summary>
public sealed class SurgeryEmrOrderTests(HospitalServer server)
{
    private const string Orders = "/api/v1/clinical/orders";
    private const string Bookings = "/api/v1/ot/bookings";
    private const string Hernia = "PROC-HERNIA";

    [Fact]
    public async Task An_operation_the_theatre_desk_cancels_cancels_the_line_with_its_reason_and_one_put_off_leaves_it_open()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var desk = await server.CreateStaffAccountAsync("it-ot-" + Guid.NewGuid().ToString("N")[..8], SystemRoles.OtCoordinator);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // The doctor orders a hernia repair: a request made from the order line waits on the OT list.
        var hernia = (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?category=Surgery&orderable=true&search={Hernia}"))
            .Single(s => s.Code == Hernia).Id;
        var order = await doctor.PostAsync<OrderDto>(Orders, new PlaceOrderRequest(
            patient.Id, EncounterId: null, VisitId: null, AdmissionId: null, OrderPriority.Routine, "Right inguinal hernia",
            [new OrderLineRequest(hernia, Notes: null)], OrderSetId: null, ConfirmDuplicates: false));
        var line = order.Items.ShouldHaveSingleItem();
        line.Status.ShouldBe(OrderItemStatus.Ordered);
        var path = $"{Bookings}/{(await desk.GetAsync<PagedResult<SurgeryListItem>>($"{Bookings}?search={patient.Uhid}")).Items.ShouldHaveSingleItem().Id}";
        (await doctor.GetAsync<SurgeryDetail>(path)).OrderItemId.ShouldBe(line.Id);

        // Put off, it is still to be done: the line stays as it is.
        await desk.PostAsync($"{path}/postpone", new SurgeryReasonRequest("Chest infection: in two weeks"));
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.Ordered);

        // The desk cancels it: the doctor finds the line, and with it the order, cancelled and why.
        await desk.PostAsync($"{path}/cancel", new SurgeryReasonRequest("Not fit for anaesthesia"));
        var cancelled = await LineAsync(doctor, order.Id);
        (cancelled.Status, cancelled.CancelReason).ShouldBe((OrderItemStatus.Cancelled, "Surgery cancelled: Not fit for anaesthesia"));
        (await doctor.GetAsync<OrderDto>($"{Orders}/{order.Id}")).Status.ShouldBe(ClinicalOrderStatus.Cancelled);

        // On the OT list the booking keeps the desk's own words.
        var booking = await doctor.GetAsync<SurgeryDetail>(path);
        (booking.Status, booking.CancelReason).ShouldBe((SurgeryStatus.Cancelled, "Not fit for anaesthesia"));
    }

    private static async Task<OrderItemDto> LineAsync(ApiClient doctor, Guid orderId) =>
        (await doctor.GetAsync<OrderDto>($"{Orders}/{orderId}")).Items.ShouldHaveSingleItem();
}
