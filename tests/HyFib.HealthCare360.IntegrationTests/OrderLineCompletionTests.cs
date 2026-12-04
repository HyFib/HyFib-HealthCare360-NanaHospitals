using System.Net;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A clinician marks done only the work no department closes on the order, such as a dressing at the bedside. A blood test
/// is completed by its released report: marked done by hand, it would read as done with no result and could no longer be
/// cancelled while the sample was still to be drawn.
/// </summary>
public sealed class OrderLineCompletionTests(HospitalServer server)
{
    private const string Orders = "/api/v1/clinical/orders";

    [Fact]
    public async Task A_clinician_marks_a_bedside_procedure_done_but_not_a_laboratory_test_which_stays_cancellable()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var order = await doctor.PostAsync<OrderDto>(Orders, new PlaceOrderRequest(
            patient.Id, null, null, null, OrderPriority.Routine, "Fever and an infected wound",
            [new OrderLineRequest(await ServiceAsync(doctor, "LAB-CBC"), null), new OrderLineRequest(await ServiceAsync(doctor, "PROC-DRESS"), null)],
            null, ConfirmDuplicates: true));
        var test = order.Items.Single(i => i.Category == ServiceCategory.Laboratory);
        var dressing = order.Items.Single(i => i.Category == ServiceCategory.Procedure);

        var refused = await ClinicalRecordTestData.RefusalAsync(doctor, HttpMethod.Post, $"{Orders}/items/{test.Id}/status",
            new UpdateOrderItemStatusRequest(OrderItemStatus.Completed, null));
        (refused.Status, refused.Code).ShouldBe((HttpStatusCode.UnprocessableEntity, "order_item.department_closes"));

        var done = await doctor.PostAsync<OrderDto>($"{Orders}/items/{dressing.Id}/status", new UpdateOrderItemStatusRequest(OrderItemStatus.Completed, null));
        done.Items.Single(i => i.Id == dressing.Id).Status.ShouldBe(OrderItemStatus.Completed);
        done.Items.Single(i => i.Id == test.Id).Status.ShouldBe(OrderItemStatus.Ordered);

        (await doctor.PostAsync<OrderDto>($"{Orders}/items/{test.Id}/cancel", new CancelOrderRequest("Ordered twice"))).Items.Single(i => i.Id == test.Id).Status
            .ShouldBe(OrderItemStatus.Cancelled);
    }

    private static async Task<Guid> ServiceAsync(ApiClient doctor, string code) =>
        (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?search={code}")).Single(s => s.Code == code).Id;
}
