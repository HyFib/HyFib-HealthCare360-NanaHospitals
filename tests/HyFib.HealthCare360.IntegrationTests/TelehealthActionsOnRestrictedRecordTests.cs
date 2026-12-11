using System.Text.Json;
using HyFib.HealthCare360.Modules.VirtualCare;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Telehealth;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What the doctor does in a restricted (VIP) patient's video consultation, the chat and the patient's answer to being
/// recorded, is the consultation's content and opens the record, as opening the consultation and reading its chat do (EHR-07):
/// posting a message and recording the consent are refused to a user who may not open the record, and nothing of the
/// patient's changes; a break-the-glass grant, or the restricted-read permission, lets them through. The front desk's actions
/// on the list (scheduling, cancelling, sending the link again) are not checked, and the doctor ends a call after the grant
/// ran out (VirtualCareWorkListPrivacyTests).
/// </summary>
public sealed class TelehealthActionsOnRestrictedRecordTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions => ["messages", "recording-consent"];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        var (patientId, sessionId) = await RestrictedSessionAsync();
        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "telehealth " + action, VirtualCarePermissions.TelehealthConsult);
        var before = await RestrictedRecordActors.FootprintAsync(server, patientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, HttpMethod.Post, Path(action, sessionId), Body(action));
        (await RestrictedRecordActors.FootprintAsync(server, patientId)).ShouldBe(before, $"a refused {action} changes nothing of the patient's");
        await ShouldBeDoneAsync(action, sessionId, done: false);

        await RestrictedRecordActors.BreakGlassAsync(user, patientId);
        await user.PostAsync(Path(action, sessionId), Body(action));
        await ShouldBeDoneAsync(action, sessionId, done: true);

        var (_, another) = await RestrictedSessionAsync();
        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "telehealth " + action, VirtualCarePermissions.TelehealthConsult);
        await mayOpen.PostAsync(Path(action, another), Body(action));
        await ShouldBeDoneAsync(action, another, done: true);
    }

    private static string Path(string action, Guid sessionId) => $"/api/v1/telehealth/sessions/{sessionId}/{action}";

    private static object Body(string action) => action switch
    {
        "messages" => new PostTelehealthMessageRequest("Please keep the cuff on your left arm."),
        "recording-consent" => new RecordingConsentRequest(true, "Asked if the call may be recorded for her notes; she agreed."),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private async Task ShouldBeDoneAsync(string action, Guid sessionId, bool done)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        switch (action)
        {
            case "messages":
                (await db.Set<TelehealthMessage>().AsNoTracking().CountAsync(m => m.SessionId == sessionId, Ct)).ShouldBe(done ? 1 : 0);
                break;
            case "recording-consent":
                (await db.Set<TelehealthSession>().AsNoTracking().SingleAsync(s => s.Id == sessionId, Ct)).RecordingConsent.ShouldBe(done);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    /// <summary>A video consultation the front desk scheduled for a patient, who was then made restricted (VIP).</summary>
    private async Task<(Guid PatientId, Guid SessionId)> RestrictedSessionAsync()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var session = await frontOffice.PostAsync<TelehealthLinkIssued>("/api/v1/telehealth/sessions", new CreateTelehealthSessionRequest(
            AppointmentId: null, patient.Id, practitionerId, DateTimeOffset.UtcNow.AddMinutes(10), DurationMinutes: 15, SendLink: false));
        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        return (patient.Id, session.SessionId);
    }
}
