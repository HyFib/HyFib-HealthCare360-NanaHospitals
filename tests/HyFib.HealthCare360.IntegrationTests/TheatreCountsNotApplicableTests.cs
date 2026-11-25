using System.Net;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Ot;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Organization;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The WHO Sign-out's counts over the real API: "not applicable" is allowed only for a procedure the hospital has marked as
/// needing no counts (a flag of the service master, off unless set). For any other procedure it is a new clinical block: the
/// operating surgeon, signed in as themselves, may go ahead with a clinical reason of at least 10 characters, which the
/// checklist keeps and the audit records at Critical; nobody else, and nobody without a reason.
/// </summary>
public sealed class TheatreCountsNotApplicableTests(HospitalServer server)
{
    private const string Reason = "Emergency closure of a bleeding case, counts could not be made";

    private static RecordChecklistRequest SignOut(SurgeryDetail detail, string? countsRemarks) =>
        new(detail.SafetyChecklist.Single(p => p.Phase == SafetyPhase.SignOut).Items
            .Select(i => i.Key == SurgicalSafetyChecklist.CountsItem
                ? new ChecklistInput(i.Key, ChecklistItemState.NotApplicable, countsRemarks)
                : new ChecklistInput(i.Key, ChecklistItemState.Done, null))
            .ToList());

    [Fact]
    public async Task For_a_procedure_that_needs_counts_the_surgeon_alone_goes_ahead_without_them_on_a_reason_and_it_is_audited_at_critical()
    {
        var cases = new TheatreCases(server);
        var nurse = await server.SignInAsync(Users.Nurse);
        var surgeon = await server.SignInAsync(Users.Doctor);
        var c = await cases.UnderWayAsync(Laterality.NotApplicable, "Open right hemicolectomy");
        var signOut = $"{c.Path}/safety-checklist/sign-out";
        var detail = await nurse.GetAsync<SurgeryDetail>(c.Path);
        detail.CountsNotApplicableAllowed.ShouldBeFalse("a procedure not on the master needs counts");

        // Not applicable with no counts and no reason is refused, whoever asks.
        (await TheatreCases.RefusalAsync(nurse, HttpMethod.Post, signOut, SignOut(detail, null))).ShouldBe((HttpStatusCode.UnprocessableEntity, "surgery.counts_required"));
        (await TheatreCases.RefusalAsync(surgeon, HttpMethod.Post, signOut, SignOut(detail, " "))).ShouldBe((HttpStatusCode.UnprocessableEntity, "surgery.counts_required"));

        // A reason under ten characters is no reason; a reason from the nurse is not the surgeon's.
        (await TheatreCases.RefusalAsync(surgeon, HttpMethod.Post, signOut, SignOut(detail, "No counts"))).ShouldBe((HttpStatusCode.BadRequest, "validation"));
        (await TheatreCases.RefusalAsync(nurse, HttpMethod.Post, signOut, SignOut(detail, Reason))).ShouldBe((HttpStatusCode.Forbidden, "surgery.counts_waiver_surgeon"));
        detail = await nurse.GetAsync<SurgeryDetail>(c.Path);
        detail.SafetyChecklist.Single(p => p.Phase == SafetyPhase.SignOut).IsComplete.ShouldBeFalse();
        detail.CountsWaivedReason.ShouldBeNull();

        // The operating surgeon goes ahead on the clinical reason: the Sign-out is recorded, and the checklist keeps who and why.
        await surgeon.PostAsync(signOut, SignOut(detail, Reason));
        var signedOut = await nurse.GetAsync<SurgeryDetail>(c.Path);
        signedOut.SafetyChecklist.Single(p => p.Phase == SafetyPhase.SignOut).IsComplete.ShouldBeTrue();
        (signedOut.CountsWaivedReason, signedOut.CountsWaivedAt.HasValue).ShouldBe((Reason, true));
        signedOut.CountsWaivedByName.ShouldNotBeNullOrWhiteSpace();
        var counts = signedOut.SafetyChecklist.Single(p => p.Phase == SafetyPhase.SignOut).Items.Single(i => i.Key == SurgicalSafetyChecklist.CountsItem);
        (counts.State, counts.Remarks, counts.RecordedBy).ShouldBe((ChecklistItemState.NotApplicable, Reason, signedOut.CountsWaivedByName));
        var audit = await cases.AuditAsync(c.PatientId, "surgery.counts_waived");
        audit.Severity.ShouldBe(AuditSeverity.Critical);
        audit.Summary.ShouldContain(Reason);

        await surgeon.PostAsync($"{c.Path}/complete");
    }

    [Fact]
    public async Task For_a_procedure_the_hospital_marked_as_needing_no_counts_not_applicable_needs_no_override()
    {
        var cases = new TheatreCases(server);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var code = "SV-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        var marked = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            code, "Excision of a skin tag", null, ServiceCategory.Procedure, null, 800m, 0m, null, true, false, null, true, null,
            NeedsNoSurgicalCounts: true));
        marked.NeedsNoSurgicalCounts.ShouldBeTrue();
        var other = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            "SV-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(), "Open appendicectomy", null, ServiceCategory.Procedure, null, 8000m, 0m, null, true, false,
            null, true, null));
        other.NeedsNoSurgicalCounts.ShouldBeFalse("counts are required unless the hospital says otherwise");

        // The master's save with the flag left out keeps it; with it, changes it.
        await admin.PutAsync($"/api/v1/masters/services/{marked.Id}", new SaveServiceItemRequest(
            marked.Code, marked.Name, null, marked.Category, null, marked.BasePrice, marked.TaxRate, null, true, false, null, true, marked.Version));
        (await admin.GetAsync<ServiceItemDto>($"/api/v1/masters/services/{marked.Id}")).NeedsNoSurgicalCounts.ShouldBeTrue();

        // The marked procedure: the nurse marks the counts not applicable, with the reason every not-applicable answer carries.
        var c = await cases.UnderWayAsync(Laterality.NotApplicable, marked.Name, marked.Id);
        var detail = await nurse.GetAsync<SurgeryDetail>(c.Path);
        detail.CountsNotApplicableAllowed.ShouldBeTrue();
        await nurse.PostAsync($"{c.Path}/safety-checklist/sign-out", SignOut(detail, "Superficial excision, no swabs or needles used"));
        var signedOut = await nurse.GetAsync<SurgeryDetail>(c.Path);
        signedOut.SafetyChecklist.Single(p => p.Phase == SafetyPhase.SignOut).IsComplete.ShouldBeTrue();
        signedOut.CountsWaivedReason.ShouldBeNull("the hospital's own rule is not an override");

        // The other procedure is held to counts.
        var open = await cases.UnderWayAsync(Laterality.NotApplicable, other.Name, other.Id);
        var openDetail = await nurse.GetAsync<SurgeryDetail>(open.Path);
        openDetail.CountsNotApplicableAllowed.ShouldBeFalse();
        (await TheatreCases.RefusalAsync(nurse, HttpMethod.Post, $"{open.Path}/safety-checklist/sign-out", SignOut(openDetail, "Superficial case, nothing used")))
            .ShouldBe((HttpStatusCode.Forbidden, "surgery.counts_waiver_surgeon"));

        // Counted, a procedure is never signed out as not applicable, marked or not.
        await cases.CountedAsync(open, CountCategory.Swabs, CountStage.Initial, 10);
        (await TheatreCases.RefusalAsync(nurse, HttpMethod.Post, $"{open.Path}/safety-checklist/sign-out", SignOut(openDetail, Reason)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "surgery.counts_recorded"));
    }

    [Fact]
    public async Task Once_the_counts_item_is_confirmed_not_applicable_no_count_is_added()
    {
        var cases = new TheatreCases(server);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var marked = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            "SV-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(), "Excision of a sebaceous cyst", null, ServiceCategory.Procedure, null, 900m, 0m, null, true, false,
            null, true, null, NeedsNoSurgicalCounts: true));
        var c = await cases.UnderWayAsync(Laterality.NotApplicable, marked.Name, marked.Id);
        var detail = await nurse.GetAsync<SurgeryDetail>(c.Path);

        // The counts item alone is answered (the rest of the Sign-out is still pending): not applicable, as the hospital allows.
        var countsOnly = new RecordChecklistRequest([new ChecklistInput(SurgicalSafetyChecklist.CountsItem, ChecklistItemState.NotApplicable, "Superficial excision, nothing counted")]);
        await nurse.PostAsync($"{c.Path}/safety-checklist/sign-out", countsOnly);
        (await nurse.GetAsync<SurgeryDetail>(c.Path)).SafetyChecklist.Single(p => p.Phase == SafetyPhase.SignOut).IsComplete.ShouldBeFalse();

        // A count recorded afterwards is refused: the item says nothing was needed.
        using var refused = await cases.CountAsync(c, CountCategory.Swabs, CountStage.Initial, 10);
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("surgery.counts_not_applicable");
        detail = await nurse.GetAsync<SurgeryDetail>(c.Path);
        (detail.Counts ?? []).ShouldBeEmpty();
    }
}
