using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A doctor's EMR order for blood over the real API. The order becomes a blood request in the blood bank; its line in the EMR
/// goes In progress when the first unit is issued, not when a unit is cross-matched, and is completed, with the request as its
/// reference, when the last of the units ordered is issued. A unit returned unused does not reopen it. Cancelling the line
/// before any unit is issued cancels the request and puts the units cross-matched for it back in stock; after, it closes the
/// request, which keeps the units issued. The other way round, a request the blood bank cancels cancels the line, with its
/// reason, and one it closes with part of its units issued completes it.
/// </summary>
public sealed class BloodEmrOrderTests(HospitalServer server)
{
    private const string Orders = "/api/v1/clinical/orders";
    private const string Bank = "/api/v1/blood-bank";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_first_unit_issued_puts_the_line_in_progress_and_the_last_unit_ordered_completes_it()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var santosh = await server.SignInAsync(HospitalServer.Users.BloodBankOfficer);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var units = await UnitsInStockAsync(santosh, BloodGroup.BPositive, count: 2);

        // The doctor orders two units of packed cells: a request made from the order line waits in the blood bank.
        var order = await doctor.PostAsync<OrderDto>(Orders, OrderOf(patient.Id, await ServiceAsync(doctor, BloodComponentType.PRBC), 2, "Hb 6.1 g/dl, breathless"));
        var line = order.Items.ShouldHaveSingleItem();
        var path = await RequestPathAsync(santosh, patient.Id);
        var request = await santosh.GetAsync<BloodRequestDetail>(path);
        (request.OrderItemId, request.ComponentType, request.UnitsRequested).ShouldBe(((Guid?)line.Id, BloodComponentType.PRBC, 2));

        // Grouped on two samples and both units cross-matched: nothing has gone to the patient, so the line is still Ordered.
        await GroupAndCrossMatchAsync(santosh, request.Id, BloodGroup.BPositive, units);
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.Ordered);

        // The first unit issued puts the line in progress; the second, the last ordered, completes it with the request as reference.
        await santosh.PostAsync<BloodIssueDto>($"{path}/issues", new IssueBloodRequest(units[0], "Staff nurse Asha"));
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.InProgress);
        var last = await santosh.PostAsync<BloodIssueDto>($"{path}/issues", new IssueBloodRequest(units[1], "Staff nurse Asha"));
        var completed = await LineAsync(doctor, order.Id);
        (completed.Status, completed.ResultReference).ShouldBe((OrderItemStatus.Completed, request.Id.ToString()));
        completed.CompletedAt.ShouldNotBeNull().ShouldBe(last.IssuedAt, TimeSpan.FromMilliseconds(1), "PostgreSQL keeps microseconds");

        // A unit sent back unused reopens the request in the blood bank, not the line in the EMR.
        await santosh.PostAsync($"{Bank}/issues/{last.Id}/return", new ReturnBloodRequest(TemperatureMaintained: true, "Not transfused: Hb 8.4 after the first unit"));
        (await santosh.GetAsync<BloodRequestDetail>(path)).Status.ShouldBe(BloodRequestStatus.PartiallyIssued);
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.Completed);
    }

    [Fact]
    public async Task Cancelling_the_line_before_a_unit_is_issued_cancels_the_request_and_puts_its_unit_back_in_stock()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var santosh = await server.SignInAsync(HospitalServer.Users.BloodBankOfficer);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var units = await UnitsInStockAsync(santosh, BloodGroup.OPositive, count: 1);
        var order = await doctor.PostAsync<OrderDto>(Orders, OrderOf(patient.Id, await ServiceAsync(doctor, BloodComponentType.PRBC), 1, "For theatre tomorrow"));
        var path = await RequestPathAsync(santosh, patient.Id);
        var requestId = (await santosh.GetAsync<BloodRequestDetail>(path)).Id;
        await GroupAndCrossMatchAsync(santosh, requestId, BloodGroup.OPositive, units);

        // The doctor cancels the line: the request is cancelled, and the unit cross-matched for it is back in stock.
        await doctor.PostAsync<OrderDto>($"{Orders}/items/{order.Items.Single().Id}/cancel", new CancelOrderRequest("Operation postponed"));
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.Cancelled);
        var cancelled = await santosh.GetAsync<BloodRequestDetail>(path);
        (cancelled.Status, cancelled.CancelReason, cancelled.UnitsReserved).ShouldBe((BloodRequestStatus.Cancelled, "Order cancelled: Operation postponed", 0));
        (await santosh.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{cancelled.CrossMatches.Single().UnitNumber}")).Status.ShouldBe(BloodUnitStatus.Available);

        // The unit is not issued on the cancelled request, and the line stays cancelled.
        using var response = await santosh.SendRawAsync(HttpMethod.Post, $"{path}/issues", new IssueBloodRequest(units[0], "Staff nurse Asha"));
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct)).GetProperty("code").GetString().ShouldBe("bloodbank.request_closed");
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.Cancelled);
    }

    [Fact]
    public async Task Cancelling_the_line_after_a_unit_is_issued_closes_the_request_and_keeps_the_unit_issued()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var santosh = await server.SignInAsync(HospitalServer.Users.BloodBankOfficer);
        var (order, path, units) = await FirstOfTwoIssuedAsync(doctor, santosh, BloodGroup.APositive);

        // The doctor wants no more of it and cancels the line: the request is closed, with the unit issued still on it.
        await doctor.PostAsync<OrderDto>($"{Orders}/items/{order.Items.Single().Id}/cancel", new CancelOrderRequest("Bleeding stopped"));
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.Cancelled);
        var closed = await santosh.GetAsync<BloodRequestDetail>(path);
        (closed.Status, closed.CancelReason, closed.UnitsIssued, closed.UnitsReserved).ShouldBe((BloodRequestStatus.Closed, "Order cancelled: Bleeding stopped", 1, 0));
        var issue = closed.Issues.ShouldHaveSingleItem();
        (issue.ComponentId, issue.ReturnedAt).ShouldBe((units[0], null));

        // The other unit is back in stock, and is not issued on the closed request.
        (await StatusAsync(santosh, closed, units[1])).ShouldBe(BloodUnitStatus.Available);
        (await RefusalAsync(santosh, $"{path}/issues", new IssueBloodRequest(units[1], "Staff nurse Asha"))).ShouldBe("bloodbank.request_closed");
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.Cancelled);
    }

    [Fact]
    public async Task A_request_the_blood_bank_cancels_cancels_the_line_with_its_reason()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var santosh = await server.SignInAsync(HospitalServer.Users.BloodBankOfficer);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var order = await doctor.PostAsync<OrderDto>(Orders, OrderOf(patient.Id, await ServiceAsync(doctor, BloodComponentType.FFP), 2, "INR 3.1 before a procedure"));
        var path = await RequestPathAsync(santosh, patient.Id);

        // Nothing issued yet, there is nothing to close: the blood bank cancels the request, and the doctor finds the line
        // cancelled, and why.
        (await RefusalAsync(santosh, $"{path}/close", new BloodReasonRequest("No plasma of this group in stock"))).ShouldBe("bloodbank.request_not_issued");
        await santosh.PostAsync($"{path}/cancel", new BloodReasonRequest("No plasma of this group in stock"));
        var line = await LineAsync(doctor, order.Id);
        (line.Status, line.CancelReason).ShouldBe((OrderItemStatus.Cancelled, "Blood request cancelled: No plasma of this group in stock"));
        (await doctor.GetAsync<OrderDto>($"{Orders}/{order.Id}")).Status.ShouldBe(ClinicalOrderStatus.Cancelled);

        // In the blood bank the request keeps the officer's own words.
        var cancelled = await santosh.GetAsync<BloodRequestDetail>(path);
        (cancelled.Status, cancelled.CancelReason).ShouldBe((BloodRequestStatus.Cancelled, "No plasma of this group in stock"));
    }

    [Fact]
    public async Task A_request_closed_with_one_of_two_units_issued_completes_the_line_and_puts_the_other_unit_back_in_stock()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var santosh = await server.SignInAsync(HospitalServer.Users.BloodBankOfficer);
        var (order, path, units) = await FirstOfTwoIssuedAsync(doctor, santosh, BloodGroup.ABPositive);

        // With a unit issued the request is no longer cancelled in the blood bank, and the line waits for the second unit.
        (await RefusalAsync(santosh, $"{path}/cancel", new BloodReasonRequest("Hb 8.6 g/dl after the first unit"))).ShouldBe("bloodbank.request_partly_issued");
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.InProgress);

        // No more are to come: the blood bank closes the request, and the line is completed with the request as its reference.
        await santosh.PostAsync($"{path}/close", new BloodReasonRequest("Hb 8.6 g/dl after the first unit"));
        var closed = await santosh.GetAsync<BloodRequestDetail>(path);
        (closed.Status, closed.CancelReason, closed.UnitsIssued, closed.UnitsReserved).ShouldBe((BloodRequestStatus.Closed, "Hb 8.6 g/dl after the first unit", 1, 0));
        var completed = await LineAsync(doctor, order.Id);
        (completed.Status, completed.ResultReference).ShouldBe((OrderItemStatus.Completed, closed.Id.ToString()));

        // The second unit is back in stock, and neither it nor another is issued on the closed request.
        (await StatusAsync(santosh, closed, units[1])).ShouldBe(BloodUnitStatus.Available);
        (await RefusalAsync(santosh, $"{path}/issues", new IssueBloodRequest(units[1], "Staff nurse Asha"))).ShouldBe("bloodbank.request_closed");

        // The unit issued, sent back unused, does not open the request or the line again.
        await santosh.PostAsync($"{Bank}/issues/{closed.Issues.Single().Id}/return", new ReturnBloodRequest(TemperatureMaintained: true, "Not transfused"));
        (await santosh.GetAsync<BloodRequestDetail>(path)).Status.ShouldBe(BloodRequestStatus.Closed);
        (await LineAsync(doctor, order.Id)).Status.ShouldBe(OrderItemStatus.Completed);
    }

    private static PlaceOrderRequest OrderOf(Guid patientId, Guid serviceItemId, int quantity, string? notes) => new(
        patientId, EncounterId: null, VisitId: null, AdmissionId: null, OrderPriority.Urgent, notes,
        [new OrderLineRequest(serviceItemId, Notes: null, quantity)], OrderSetId: null, ConfirmDuplicates: false);

    /// <summary>The service for <paramref name="component"/>, as the EMR's search offers it.</summary>
    private static async Task<Guid> ServiceAsync(ApiClient doctor, BloodComponentType component)
    {
        var code = BloodBankServiceCodes.For(component);
        return (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?category=BloodBank&orderable=true&search={code}"))
            .Single(s => s.Code == code).Id;
    }

    /// <summary><paramref name="count"/> units of packed cells of <paramref name="group"/>, screened, verified by a second officer and in stock.</summary>
    private async Task<List<Guid>> UnitsInStockAsync(ApiClient officer, BloodGroup group, int count)
    {
        var units = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var (donationId, unitId) = await BloodBankVerificationTests.CollectAndEnterAsync(officer, group, BloodComponentType.PRBC);
            await server.VerifyDonationAsync(donationId);
            units.Add(unitId);
        }

        return units;
    }

    /// <summary>The blood request the EMR's order made for the patient.</summary>
    private static async Task<string> RequestPathAsync(ApiClient officer, Guid patientId) =>
        $"{Bank}/requests/{(await officer.GetAsync<PagedResult<BloodRequestListItem>>($"{Bank}/requests?patientId={patientId}")).Items.ShouldHaveSingleItem().Id}";

    /// <summary>
    /// The patient, never grouped before, grouped <paramref name="group"/> on a first sample by Santosh and confirmed on a second
    /// by another officer, who also cross-matches <paramref name="units"/>: Santosh may then issue them.
    /// </summary>
    private async Task GroupAndCrossMatchAsync(ApiClient santosh, Guid requestId, BloodGroup group, IEnumerable<Guid> units)
    {
        await santosh.PostAsync($"{Bank}/requests/{requestId}/grouping", HospitalServer.BloodSample(group));
        await server.ConfirmGroupOnSecondSampleAsync(requestId, group);
        foreach (var unit in units)
        {
            (await server.CrossMatchAsSecondOfficerAsync(requestId, unit)).Result.ShouldBe(CrossmatchResult.Compatible);
        }
    }

    /// <summary>
    /// A new patient of <paramref name="group"/> for whom the doctor ordered two units of packed cells, both cross-matched and
    /// the first issued: the order, its request's path and the two units, the one issued first.
    /// </summary>
    private async Task<(OrderDto Order, string Path, List<Guid> Units)> FirstOfTwoIssuedAsync(ApiClient doctor, ApiClient santosh, BloodGroup group)
    {
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var units = await UnitsInStockAsync(santosh, group, count: 2);
        var order = await doctor.PostAsync<OrderDto>(Orders, OrderOf(patient.Id, await ServiceAsync(doctor, BloodComponentType.PRBC), 2, "Hb 6.4 g/dl, bleeding"));
        var path = await RequestPathAsync(santosh, patient.Id);
        await GroupAndCrossMatchAsync(santosh, (await santosh.GetAsync<BloodRequestDetail>(path)).Id, group, units);
        await santosh.PostAsync<BloodIssueDto>($"{path}/issues", new IssueBloodRequest(units[0], "Staff nurse Asha"));
        return (order, path, units);
    }

    /// <summary>Where the unit, cross-matched for the request, stands in the blood bank.</summary>
    private static async Task<BloodUnitStatus> StatusAsync(ApiClient officer, BloodRequestDetail request, Guid unitId) =>
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{request.CrossMatches.Single(c => c.ComponentId == unitId).UnitNumber}")).Status;

    /// <summary>The blood bank's rules refuse it (422): the rule's code.</summary>
    private static async Task<string?> RefusalAsync(ApiClient officer, string path, object body)
    {
        var (status, code, detail) = await ClinicalRecordTestData.RefusalAsync(officer, HttpMethod.Post, path, body);
        status.ShouldBe(HttpStatusCode.UnprocessableEntity, detail);
        return code;
    }

    private static async Task<OrderItemDto> LineAsync(ApiClient doctor, Guid orderId) =>
        (await doctor.GetAsync<OrderDto>($"{Orders}/{orderId}")).Items.ShouldHaveSingleItem();
}
