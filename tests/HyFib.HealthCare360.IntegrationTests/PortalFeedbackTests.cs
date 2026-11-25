using System.Net;
using System.Net.Http.Json;
using HyFib.HealthCare360.Modules.Engagement.Domain;
using HyFib.HealthCare360.Modules.Engagement.Features.Feedback;
using HyFib.HealthCare360.Modules.Engagement.Features.Portal;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Feedback from the patient portal sent again (gap review P2, "portal feedback may lack idempotency"): the portal's client
/// sends every write with an <c>Idempotency-Key</c>, and keeps it for a write whose answer was lost, so the feedback sent
/// again (an automatic retry, or the patient pressing Send again after a dropped connection) carries the same key. The
/// server answers it with what the first gave (ADR-007): one response, one complaint for a low score, one acknowledgement.
/// </summary>
public sealed class PortalFeedbackTests(HospitalServer server)
{
    private const string Feedback = "/api/v1/portal/feedback";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Feedback_sent_again_with_its_key_is_stored_once_with_one_complaint()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var code = "PF" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await admin.PostAsync<System.Text.Json.JsonElement>("/api/v1/feedback/forms", new SaveFeedbackFormRequest(
            code, "Portal feedback " + code, FeedbackFormType.Portal, [FeedbackAspect.Overall], IncludesNps: false, AllowsComment: true,
            null, null, null, IsActive: true, null));
        var formId = await FormIdAsync(code);

        var phone = "9" + Random.Shared.NextInt64(100_000_000, 999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var patient = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Senthil"), MiddleName: null, LastName: "Feedback" + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1975, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
        var portal = await server.SignInToPortalAsync(phone);
        var request = new PortalFeedbackRequest(patient.Id, formId, null, new RatingsInput(null, null, null, null, null, null, Overall: 1), null,
            "Waited three hours at the pharmacy", WantsCallback: false, null);

        // A low score, sent twice with the key the portal keeps for it: the same response and complaint come back.
        var key = Guid.NewGuid().ToString();
        var first = await SendAsync(portal, request, key);
        var again = await SendAsync(portal, request, key);
        first.ComplaintNumber.ShouldNotBeNull();
        (again.ResponseId, again.ComplaintNumber).ShouldBe((first.ResponseId, first.ComplaintNumber));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<FeedbackResponse>().IgnoreQueryFilters().CountAsync(r => r.FormId == formId, Ct)).ShouldBe(1);
            (await db.Set<Complaint>().IgnoreQueryFilters().CountAsync(c => c.FeedbackResponseId == first.ResponseId, Ct)).ShouldBe(1);
        }

        // Another feedback, with a key of its own, is another response.
        (await SendAsync(portal, request, Guid.NewGuid().ToString())).ResponseId.ShouldNotBe(first.ResponseId);
    }

    private static async Task<Answer> SendAsync(ApiClient portal, PortalFeedbackRequest body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Feedback) { Content = JsonContent.Create(body, options: ApiClient.Json) };
        request.Headers.Add(IdempotencyMiddleware.HeaderName, key);
        using var response = await portal.Http.SendAsync(request, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<Answer>(ApiClient.Json, Ct))!;
    }

    private async Task<Guid> FormIdAsync(string code)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<FeedbackForm>().IgnoreQueryFilters()
            .Where(f => f.Code == code).Select(f => f.Id).SingleAsync(Ct);
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private sealed record Answer(Guid ResponseId, string ThankYou, string? ComplaintNumber);
}
