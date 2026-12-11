using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Emr;
using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Server.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A test ordered at the lab counter (no clinical order behind it) reaches the hospital doctor the counter named as the
/// referring doctor, exactly as a clinically ordered one does, a critical one flagged critical; a report whose referrer is
/// only an outside doctor's name reaches no doctor in HC360. The doctor the counter names is one of the test's own
/// (<see cref="HospitalServer.CreateOwnDoctorAsync"/>), whose results to review hold only the test's reports.
/// </summary>
public sealed class LabCounterResultReachesDoctorTests(HospitalServer server)
{
    private const string VerifyPath = "/api/v1/lab/results/verify";

    [Fact]
    public async Task A_critical_result_of_a_counter_order_that_names_a_hospital_doctor_reaches_that_doctors_results_to_review()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var doctor = await server.CreateOwnDoctorAsync();
        var otherDoctor = await server.SignInAsync(HospitalServer.Users.SecondDoctor);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();

        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-ELECTROLYTES", orderingPractitionerId: practitionerId);
        var lines = await LabVerificationTests.EnterAsync(lab, tube, new Dictionary<string, string> { ["NA"] = "138", ["K"] = "7.2", ["CL"] = "101", ["HCO3"] = "24" });
        lines.Single(l => l.TestCode == "K").IsCritical.ShouldBeTrue();
        var call = new CriticalCallDetails("Dr. Meena Iyer", "Duty doctor", practitionerId, CommunicationMethod.Phone, DateTimeOffset.UtcNow.AddMinutes(-2),
            ReadBackConfirmed: true, "Repeat sample advised");
        await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(lines.AsSeen(), null, call, Release: true));

        var orderId = (await lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results")).LabOrderId;
        var reportId = (await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{orderId}")).ReportId.ShouldNotBeNull();
        var review = (await doctor.GetAsync<EmrWorklist>("/api/v1/emr/worklist")).ResultsToReview.Single(r => r.ReportId == reportId);
        review.HasCriticalFindings.ShouldBeTrue();
        (await otherDoctor.GetAsync<EmrWorklist>("/api/v1/emr/worklist")).ResultsToReview.ShouldNotContain(r => r.ReportId == reportId);
    }

    [Fact]
    public async Task A_counter_order_with_only_an_outside_doctors_name_reaches_no_doctor_in_the_app()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-ELECTROLYTES", referringDoctor: "Dr. R. Kulkarni, Kothrud");
        var lines = await LabVerificationTests.EnterAsync(lab, tube, new Dictionary<string, string> { ["NA"] = "138", ["K"] = "4.2", ["CL"] = "101", ["HCO3"] = "24" });
        await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(lines.AsSeen(), null, null, Release: true));

        var orderId = (await lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results")).LabOrderId;
        var reportId = (await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{orderId}")).ReportId.ShouldNotBeNull();
        (await doctor.GetAsync<EmrWorklist>("/api/v1/emr/worklist")).ResultsToReview.ShouldNotContain(r => r.ReportId == reportId);

        // The list shows at most 100 results, critical first and then the oldest (WorklistQueries), and other tests leave
        // results with the seeded doctor: past 100, this report would be missing from it even had it been filed to them.
        // The review itself says whose it is.
        await using var scope = server.Services.CreateAsyncScope();
        var review = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<ResultReview>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .AsNoTracking().SingleAsync(r => r.ReportId == reportId, TestContext.Current.CancellationToken);
        review.PractitionerId.ShouldBeNull("an outside doctor's name is no doctor in HC360");
    }

    [Fact]
    public async Task A_review_filed_before_the_doctor_reached_it_is_completed_by_the_next_test_released_on_the_report()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var doctor = await server.CreateOwnDoctorAsync();
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();

        // One counter order of two tests, each on its own tube: the report is released test by test.
        var tubes = await LabVerificationTests.ReceivedSamplesAsync(server, ["LAB-ELECTROLYTES", "LAB-FBS"], orderingPractitionerId: practitionerId);
        var values = new Dictionary<string, string> { ["NA"] = "138", ["K"] = "4.2", ["CL"] = "101", ["HCO3"] = "24", ["LAB-FBS"] = "92" };
        var first = await LabVerificationTests.EnterAsync(lab, tubes[0], values);
        var second = await LabVerificationTests.EnterAsync(lab, tubes[1], values);

        await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(first.AsSeen(), null, null, Release: true));
        var orderId = (await lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tubes[0].Id}/results")).LabOrderId;
        var reportId = (await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{orderId}")).ReportId.ShouldNotBeNull();
        (await doctor.GetAsync<EmrWorklist>("/api/v1/emr/worklist")).ResultsToReview.ShouldContain(r => r.ReportId == reportId);

        // Stand for a review filed before the fix: no doctor, no facility.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var changed = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<ResultReview>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(r => r.ReportId == reportId)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.PractitionerId, (Guid?)null).SetProperty(r => r.FacilityId, Guid.Empty), TestContext.Current.CancellationToken);
            changed.ShouldBe(1);
        }

        (await doctor.GetAsync<EmrWorklist>("/api/v1/emr/worklist")).ResultsToReview.ShouldNotContain(r => r.ReportId == reportId);

        await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(second.AsSeen(), null, null, Release: true));

        (await doctor.GetAsync<EmrWorklist>("/api/v1/emr/worklist")).ResultsToReview.ShouldContain(r => r.ReportId == reportId, "the second test's release gives the review its doctor");
    }

    [Fact]
    public async Task The_upgrade_refiles_a_review_filed_before_the_fix_to_the_counter_orders_doctor_and_the_reports_facility()
    {
        var ct = TestContext.Current.CancellationToken;
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var doctor = await server.CreateOwnDoctorAsync();
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();

        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-ELECTROLYTES", orderingPractitionerId: practitionerId);
        var lines = await LabVerificationTests.EnterAsync(lab, tube, new Dictionary<string, string> { ["NA"] = "138", ["K"] = "4.2", ["CL"] = "101", ["HCO3"] = "24" });
        await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(lines.AsSeen(), null, null, Release: true));
        var orderId = (await lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results")).LabOrderId;
        var reportId = (await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{orderId}")).ReportId.ShouldNotBeNull();

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var reviews = db.Set<ResultReview>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().Where(r => r.ReportId == reportId);
        var filed = await reviews.SingleAsync(ct);
        filed.FacilityId.ShouldNotBe(Guid.Empty);

        // Stand for a review filed before the fix: no doctor, no facility.
        (await reviews.ExecuteUpdateAsync(s => s.SetProperty(r => r.PractitionerId, (Guid?)null).SetProperty(r => r.FacilityId, Guid.Empty), ct)).ShouldBe(1);
        (await doctor.GetAsync<EmrWorklist>("/api/v1/emr/worklist")).ResultsToReview.ShouldNotContain(r => r.ReportId == reportId);

        // What the upgrade runs (migration RefileCounterResultReviews).
        await db.Database.ExecuteSqlRawAsync(RefileCounterResultReviews.RefileSql, ct);

        var refiled = await reviews.SingleAsync(ct);
        refiled.PractitionerId.ShouldBe(practitionerId);
        refiled.FacilityId.ShouldBe(filed.FacilityId);
        (await doctor.GetAsync<EmrWorklist>("/api/v1/emr/worklist")).ResultsToReview.ShouldContain(r => r.ReportId == reportId, "the upgrade re-files the review to the counter order's doctor");
    }
}
