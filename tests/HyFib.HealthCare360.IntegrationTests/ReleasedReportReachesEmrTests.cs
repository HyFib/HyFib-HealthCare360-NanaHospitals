using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabReports;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabSamples;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A report released on a doctor's EMR order, over the real API: it completes the lines its tests were ordered on, and a
/// doctor with the patient's orders open in the EMR is told so once the release has committed, once for the order however
/// many of its tests the release completes together, and not again when the report is corrected.
/// </summary>
public sealed class ReleasedReportReachesEmrTests(HospitalServer server)
{
    private const string Orders = "/api/v1/clinical/orders";

    [Fact]
    public async Task Two_tests_of_an_order_released_together_complete_both_lines_and_the_doctors_emr_is_told_once()
    {
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // The doctor orders a fasting sugar and a CRP, each drawn in a tube of its own.
        var order = await doctor.PostAsync<OrderDto>(Orders, new PlaceOrderRequest(
            patient.Id, EncounterId: null, VisitId: null, AdmissionId: null, OrderPriority.Routine, "Thirst, low-grade fever",
            [new OrderLineRequest(await ServiceAsync(doctor, "LAB-FBS"), Notes: null), new OrderLineRequest(await ServiceAsync(doctor, "LAB-CRP"), Notes: null)],
            OrderSetId: null, ConfirmDuplicates: false));
        order.Items.Count.ShouldBe(2);

        // The lab draws and receives both tubes (the counter waives payment: this test is about the release) and measures them.
        var listed = (await lab.GetAsync<PagedResult<LabOrderListItem>>($"/api/v1/lab/orders?patientId={patient.Id}")).Items.ShouldHaveSingleItem();
        var accession = await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{listed.Id}");
        await WithoutPaymentGateAsync(() => lab.PostAsync<List<SampleLabel>>($"/api/v1/lab/orders/{accession.Id}/collect", new CollectSamplesRequest(null, null, null)));
        (await lab.PostAsync<List<ReceiveOutcome>>("/api/v1/lab/samples/receive", new ReceiveSamplesRequest([.. accession.Samples.Select(s => s.Barcode)])))
            .ShouldAllBe(o => o.Received);
        var values = new Dictionary<string, string> { ["LAB-FBS"] = "96", ["LAB-CRP"] = "3.2" };
        var measured = new List<ResultSheetLine>();
        foreach (var tube in accession.Samples)
        {
            measured.AddRange(await LabVerificationTests.EnterAsync(lab, new CreatedSample(tube.Id, tube.Barcode, tube.Container, tube.Section, tube.Tests), values));
        }

        // The doctor has the patient's orders open in the EMR when the pathologist verifies and releases both normal results
        // together, from the worklist ("Verify normal results").
        await using var emr = await LiveOrders.OpenAsync(server, doctor);
        var released = await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify",
            new VerifyResultsRequest(measured.AsSeen(), null, null, Release: true, Bulk: true));
        released.ReleasedItemIds.Count.ShouldBe(2);

        // The EMR is told, and finds both lines completed by the report.
        var told = await emr.HearAsync(order.Id);
        (told.Topic, told.PatientId).ShouldBe((emr.Topic, patient.Id));
        (await doctor.GetAsync<OrderDto>($"{Orders}/{order.Id}")).Items.ShouldAllBe(i => i.Status == OrderItemStatus.Completed);

        // Once: the release completed both lines in one save.
        (await emr.AllHeardAsync(order.Id)).Count.ShouldBe(1);

        // The pathologist corrects the sugar, which releases the report again. The lines stay as they were, completed by that
        // report, so the EMR is told nothing.
        var reportId = (await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{accession.Id}")).ReportId.ShouldNotBeNull();
        await pathologist.PostAsync($"/api/v1/lab/reports/{reportId}/amend", new AmendReportRequest(
            "The analyser's printout says otherwise", [new AmendmentChange(measured.Single(l => l.TestCode == "LAB-FBS").ResultId, "94", null, null, null)], CriticalCall: null));
        (await pathologist.GetAsync<LabReportView>($"/api/v1/lab/reports/{reportId}")).Status.ShouldBe(LabReportStatus.Amended);
        (await doctor.GetAsync<OrderDto>($"{Orders}/{order.Id}")).Items
            .ShouldAllBe(i => i.Status == OrderItemStatus.Completed && i.ResultReference == reportId.ToString());
        (await emr.AllHeardAsync(order.Id)).Count.ShouldBe(1, "the correction changed nothing on the order");
    }

    private static async Task<Guid> ServiceAsync(ApiClient doctor, string code) =>
        (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?search={code}")).Single(s => s.Code == code).Id;

    /// <summary>
    /// Runs <paramref name="collect"/> with the lab's payment gate off in the administrator's facility, as the counter waives
    /// it, and puts it back.
    /// </summary>
    private async Task WithoutPaymentGateAsync(Func<Task> collect)
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var facilityId = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId
                         ?? throw new InvalidOperationException("The hospital administrator has no facility.");
        await server.SaveSettingAsync(admin, "lab.requirePaymentBeforeCollection", new SaveSettingRequest(JsonValue.Create(false), facilityId, false, null));
        try
        {
            await collect();
        }
        finally
        {
            await server.SaveSettingAsync(admin, "lab.requirePaymentBeforeCollection", new SaveSettingRequest(JsonValue.Create(true), facilityId, false, null));
        }
    }
}
