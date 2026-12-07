using HyFib.HealthCare360.Modules.Engagement;
using HyFib.HealthCare360.Modules.Engagement.Domain;
using HyFib.HealthCare360.Modules.Engagement.Features.Feedback;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Sending a restricted (VIP) patient a feedback link for a visit opens their record, as listing their visits does (EHR-07):
/// it is refused to a user who may not open the record, and nothing of the patient's changes (no link is made, no SMS is
/// queued); a break-the-glass grant, or the restricted-read permission, lets them through. Opening a feedback response of the
/// patient already checked; sending the link did not when the check reached main (PatientAccessGuardTests, the baseline).
/// </summary>
public sealed class FeedbackActionsOnRestrictedRecordTests(HospitalServer server)
{
    private const string Path = "/api/v1/feedback/invitations";
    private const string PortalBase = "https://portal.nanahospitals.test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions => ["send-link"];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        // The portal's address is the hospital's setting, which the link is made from: set for this test only.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(PortalAddress.BaseUrlSetting, PortalBase, cancellationToken: Ct);
        }

        try
        {
            // Refused, with nothing of the patient's changed; let through once the user breaks the glass.
            var record = await RestrictedRecordAsync();
            var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "feedback " + action, EngagementPermissions.FeedbackManage);
            var before = await RestrictedRecordActors.FootprintAsync(server, record.PatientId);

            await RestrictedRecordActors.ShouldBeRefusedAsync(user, HttpMethod.Post, Path, Body(record));
            (await RestrictedRecordActors.FootprintAsync(server, record.PatientId)).ShouldBe(before, "a refused link changes nothing of the patient's");
            (await InvitationsAsync(record.PatientId)).ShouldBe(0);

            await RestrictedRecordActors.BreakGlassAsync(user, record.PatientId);
            await user.PostAsync(Path, Body(record));
            (await InvitationsAsync(record.PatientId)).ShouldBe(1);

            // One who may open restricted records (patients.restricted.read) is let through at once.
            var another = await RestrictedRecordAsync();
            var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "feedback " + action, EngagementPermissions.FeedbackManage);
            await mayOpen.PostAsync(Path, Body(another));
            (await InvitationsAsync(another.PatientId)).ShouldBe(1);
        }
        finally
        {
            await using var cleanup = server.Services.CreateAsyncScope();
            await cleanup.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(PortalAddress.BaseUrlSetting, null, CancellationToken.None);
        }
    }

    private static object Body(Record record) => new SendFeedbackLinkRequest(record.PatientId, record.VisitId, null);

    private async Task<int> InvitationsAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<FeedbackInvitation>().IgnoreQueryFilters().AsNoTracking()
            .CountAsync(i => i.PatientId == patientId, Ct);
    }

    /// <summary>A patient with a mobile number who agreed to SMS updates and a visit, then made restricted (VIP).</summary>
    private async Task<Record> RestrictedRecordAsync()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        await frontOffice.PostAsync($"/api/v1/patients/{patient.Id}/consents", new CaptureConsentRequest(
            ConsentType.SmsWhatsAppUpdates, ConsentVersion: "1.0", Granted: true, WitnessName: null, SignedByRelation: null, SignedByName: null,
            DocumentFileId: null, Notes: null));
        var consultant = await OutpatientJourneyGateTests.DoctorAsync(frontOffice, await server.SignInAsync(HospitalServer.Users.Doctor));
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", OutpatientJourneyGateTests.WalkIn(patient.Id, consultant));
        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        return new Record(patient.Id, visit.Id);
    }

    private sealed record Record(Guid PatientId, Guid VisitId);
}
