using System.Net;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Imaging;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabSamples;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Radiology;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A doctor's EMR orders for Diagnostics over the real API. A scan radiology cancels, an ECG cardiology cancels or a test the
/// laboratory cancels cancels its line in the EMR, with the department's reason, and an EMR open on the patient is told. A
/// rejected sample is no cancellation: the test is still to be done, so its line stays open. And what the doctor cancels keeps
/// the doctor's reason.
/// </summary>
public sealed class DiagnosticsEmrOrderTests(HospitalServer server)
{
    private const string Orders = "/api/v1/clinical/orders";
    private const string Imaging = "/api/v1/radiology/studies";
    private const string Cardiology = "/api/v1/cardiology/studies";
    private const string LabOrders = "/api/v1/lab/orders";
    private const string Cbc = "LAB-CBC";
    private const string Crp = "LAB-CRP";
    private const string ChestXray = "RAD-XR-CHEST";
    private const string Ecg = "CARD-ECG";

    [Fact]
    public async Task A_scan_radiology_cancels_cancels_the_line_with_its_reason_and_the_doctors_emr_is_told()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var radiographer = await server.SignInAsync(Users.Radiographer);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // The doctor orders a chest X-ray: it waits on radiology's worklist.
        var order = await OrderAsync(doctor, patient.Id, ChestXray);
        order.Items.ShouldHaveSingleItem().Status.ShouldBe(OrderItemStatus.Ordered);
        var study = (await StudiesAsync(radiographer, patient.Id)).ShouldHaveSingleItem();

        // Radiology cancels it and keeps its own words; the doctor, with the patient's orders open in the EMR, is told of the
        // order, and finds the line cancelled, and why.
        const string reason = "Patient had this X-ray here yesterday";
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        var cancelled = await radiographer.PostAsync<ImagingStudyDetail>($"{Imaging}/{study.Id}/cancel", new CancelStudyRequest(reason));
        (cancelled.Status, cancelled.CancelReason).ShouldBe((ImagingStudyStatus.Cancelled, reason));
        (await emr.AllHeardAsync(order.Id)).ShouldHaveSingleItem().PatientId.ShouldBe(patient.Id);
        await ShouldBeCancelledAsync(doctor, order.Id, $"Imaging study cancelled: {reason}");
    }

    [Fact]
    public async Task An_ecg_cardiology_cancels_cancels_the_line_with_its_reason_and_the_doctors_emr_is_told()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var technician = await server.SignInAsync(Users.CardiologyTechnician);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // The doctor orders an ECG: it waits on cardiology's worklist.
        var order = await OrderAsync(doctor, patient.Id, Ecg);
        order.Items.ShouldHaveSingleItem().Status.ShouldBe(OrderItemStatus.Ordered);
        var study = (await RecordingsAsync(technician, patient.Id)).ShouldHaveSingleItem();

        // Cardiology cancels it and keeps its own words; the doctor, with the patient's orders open in the EMR, is told of the
        // order, and finds the line cancelled, and why.
        const string reason = "Patient left before the recording";
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        var cancelled = await technician.PostAsync<CardiologyStudyDetail>($"{Cardiology}/{study.Id}/cancel", new CancelCardiologyRequest(reason));
        (cancelled.Status, cancelled.CancelReason).ShouldBe((CardiologyStudyStatus.Cancelled, reason));
        (await emr.AllHeardAsync(order.Id)).ShouldHaveSingleItem().PatientId.ShouldBe(patient.Id);
        await ShouldBeCancelledAsync(doctor, order.Id, $"Cardiology study cancelled: {reason}");
    }

    [Fact]
    public async Task A_test_the_lab_cancels_cancels_its_line_alone_and_the_report_of_the_orders_other_test_leaves_it_cancelled()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var lab = await server.SignInAsync(Users.Lab);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // The doctor orders a blood count and a CRP: two tests of one accession, each on its own tube.
        var order = await OrderAsync(doctor, patient.Id, Cbc, Crp);
        var accession = await AccessionAsync(lab, patient.Id);

        // The lab cancels the blood count: the doctor, with the patient's orders open in the EMR, is told of the order, and finds
        // the blood count's line cancelled with the lab's reason, and the CRP's still open.
        const string reason = "Blood count done this morning";
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        await lab.PostAsync($"{LabOrders}/items/{Test(accession, Cbc).Id}/cancel", new CancelLabItemRequest(reason));
        (await emr.AllHeardAsync(order.Id)).ShouldHaveSingleItem().PatientId.ShouldBe(patient.Id);
        var test = Test(await AccessionAsync(lab, patient.Id), Cbc);
        (test.Status, test.CancelReason).ShouldBe((LabOrderItemStatus.Cancelled, reason));
        var placed = await doctor.GetAsync<OrderDto>($"{Orders}/{order.Id}");
        var bloodCount = Line(placed, Cbc);
        (bloodCount.Status, bloodCount.CancelReason).ShouldBe((OrderItemStatus.Cancelled, $"Lab test cancelled: {reason}"));
        (Line(placed, Crp).Status, placed.Status).ShouldBe((OrderItemStatus.Ordered, ClinicalOrderStatus.Active));

        // The CRP is drawn, resulted and its report released: its own line is completed, the blood count's stays cancelled.
        var tube = Test(accession, Crp).SampleId.ShouldNotBeNull();
        await DrawnAndReceivedAsync(lab, accession.Id, tube);
        await ReleasedAsync(lab, tube, "3.2");
        placed = await doctor.GetAsync<OrderDto>($"{Orders}/{order.Id}");
        bloodCount = Line(placed, Cbc);
        (bloodCount.Status, bloodCount.CancelReason, bloodCount.ResultReference)
            .ShouldBe((OrderItemStatus.Cancelled, $"Lab test cancelled: {reason}", null));
        (Line(placed, Crp).Status, placed.Status).ShouldBe((OrderItemStatus.Completed, ClinicalOrderStatus.Completed));
    }

    [Fact]
    public async Task A_rejected_sample_leaves_the_line_open_and_the_lab_cancelling_the_test_after_it_cancels_the_line()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var lab = await server.SignInAsync(Users.Lab);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var order = await OrderAsync(doctor, patient.Id, Crp);
        var accession = await AccessionAsync(lab, patient.Id);
        var test = Test(accession, Crp);
        var tube = test.SampleId.ShouldNotBeNull();

        // The lab rejects the tube and asks for another: the test is still to be done, so the line stays open.
        await DrawnAndReceivedAsync(lab, accession.Id, tube);
        await lab.PostAsync<SampleRejected>($"/api/v1/lab/samples/{tube}/reject",
            new RejectSampleRequest(SampleRejectionReason.Haemolysed, null, Recollect: true));
        var line = (await doctor.GetAsync<OrderDto>($"{Orders}/{order.Id}")).Items.ShouldHaveSingleItem();
        (line.Status, line.CancelReason).ShouldBe((OrderItemStatus.Ordered, null));

        // The patient will not be pricked again, and the lab cancels the test: now the line is cancelled.
        await lab.PostAsync($"{LabOrders}/items/{test.Id}/cancel", new CancelLabItemRequest("Patient refuses another sample"));
        await ShouldBeCancelledAsync(doctor, order.Id, "Lab test cancelled: Patient refuses another sample");
    }

    [Fact]
    public async Task An_order_the_doctor_cancels_keeps_the_doctors_reason_though_each_department_cancels_its_work_with_it()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var order = await OrderAsync(doctor, patient.Id, Cbc, Crp, ChestXray, Ecg);

        const string reason = "Ordered for the wrong patient";
        await doctor.PostAsync<OrderDto>($"{Orders}/{order.Id}/cancel", new CancelOrderRequest(reason));

        // The tests, the scan and the ECG are cancelled in their departments, and the lines keep the doctor's own words.
        (await AccessionAsync(doctor, patient.Id)).Items.ShouldAllBe(i => i.Status == LabOrderItemStatus.Cancelled && i.CancelReason == reason);
        (await StudiesAsync(doctor, patient.Id)).ShouldHaveSingleItem().Status.ShouldBe(ImagingStudyStatus.Cancelled);
        (await RecordingsAsync(doctor, patient.Id)).ShouldHaveSingleItem().Status.ShouldBe(CardiologyStudyStatus.Cancelled);
        var cancelled = await doctor.GetAsync<OrderDto>($"{Orders}/{order.Id}");
        cancelled.Status.ShouldBe(ClinicalOrderStatus.Cancelled);
        cancelled.Items.Select(i => (i.Status, i.CancelReason)).ShouldAllBe(i => i.Status == OrderItemStatus.Cancelled && i.CancelReason == reason);
    }

    /// <summary>The doctor's order of the services, one line each, as the EMR places it.</summary>
    private static async Task<OrderDto> OrderAsync(ApiClient doctor, Guid patientId, params string[] codes)
    {
        var lines = new List<OrderLineRequest>();
        foreach (var code in codes)
        {
            var service = (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?search={code}")).Single(s => s.Code == code);
            lines.Add(new OrderLineRequest(service.Id, Notes: null));
        }

        return await doctor.PostAsync<OrderDto>(Orders, new PlaceOrderRequest(
            patientId, EncounterId: null, VisitId: null, AdmissionId: null, OrderPriority.Routine, "Fever and cough for three days",
            lines, OrderSetId: null, ConfirmDuplicates: false));
    }

    private static OrderItemDto Line(OrderDto order, string code) => order.Items.Single(i => i.ServiceCode == code);

    /// <summary>The order's one line, and the order with it, is cancelled with the reason: the doctor has nothing left to cancel.</summary>
    private static async Task ShouldBeCancelledAsync(ApiClient doctor, Guid orderId, string reason)
    {
        var order = await doctor.GetAsync<OrderDto>($"{Orders}/{orderId}");
        var line = order.Items.ShouldHaveSingleItem();
        (line.Status, line.CancelReason, order.Status).ShouldBe((OrderItemStatus.Cancelled, reason, ClinicalOrderStatus.Cancelled));
        var refused = await ClinicalRecordTestData.RefusalAsync(
            doctor, HttpMethod.Post, $"{Orders}/items/{line.Id}/cancel", new CancelOrderRequest("Not needed"));
        (refused.Status, refused.Code).ShouldBe((HttpStatusCode.UnprocessableEntity, "order_item.closed"));
    }

    private static async Task<IReadOnlyList<ImagingStudyListItem>> StudiesAsync(ApiClient api, Guid patientId) =>
        (await api.GetAsync<PagedResult<ImagingStudyListItem>>($"{Imaging}?patientId={patientId}")).Items;

    private static async Task<IReadOnlyList<CardiologyStudyListItem>> RecordingsAsync(ApiClient api, Guid patientId) =>
        (await api.GetAsync<PagedResult<CardiologyStudyListItem>>($"{Cardiology}?patientId={patientId}")).Items;

    /// <summary>The patient's one lab accession, made from the doctor's order.</summary>
    private static async Task<LabOrderDetail> AccessionAsync(ApiClient api, Guid patientId)
    {
        var listed = (await api.GetAsync<PagedResult<LabOrderListItem>>($"{LabOrders}?patientId={patientId}")).Items.ShouldHaveSingleItem();
        return await api.GetAsync<LabOrderDetail>($"{LabOrders}/{listed.Id}");
    }

    private static LabOrderItemDto Test(LabOrderDetail accession, string code) => accession.Items.Single(i => i.TestCode == code);

    /// <summary>The tube drawn (the counter waives payment here) and received in the lab.</summary>
    private Task DrawnAndReceivedAsync(ApiClient lab, Guid accessionId, Guid tube) => ClosedEncounterTests.WithoutPaymentGateAsync(server, async () =>
    {
        var label = (await lab.PostAsync<List<SampleLabel>>($"{LabOrders}/{accessionId}/collect", new CollectSamplesRequest([tube], null, "Left arm")))
            .ShouldHaveSingleItem();
        (await lab.PostAsync<List<ReceiveOutcome>>("/api/v1/lab/samples/receive", new ReceiveSamplesRequest([label.Barcode])))
            .ShouldHaveSingleItem().Received.ShouldBeTrue();
    });

    /// <summary>The tube's one test resulted by the technician, and verified and released by the pathologist.</summary>
    private async Task ReleasedAsync(ApiClient lab, Guid tube, string value)
    {
        var pathologist = await server.SignInAsync(Users.Pathologist);
        var waiting = (await lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube}/results")).Lines.ShouldHaveSingleItem();
        var entered = await lab.PostAsync<List<ResultSheetLine>>("/api/v1/lab/results", new EnterResultsRequest(
            [new ResultEntry(waiting.ResultId, value, null, null, null, null)]));
        (await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify", new VerifyResultsRequest(entered.AsSeen(), null, null, Release: true)))
            .ReleasedItemIds.ShouldHaveSingleItem();
    }
}
