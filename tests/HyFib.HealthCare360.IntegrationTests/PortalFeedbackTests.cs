using System.Net;
using HyFib.HealthCare360.Modules.Engagement.Domain;
using HyFib.HealthCare360.Modules.Engagement.Features.Feedback;
using HyFib.HealthCare360.Modules.Engagement.Features.Portal;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Feedback from the patient portal (gap review P2): one filling-in of a form, sent again (a double tap, a retry after a
/// dropped connection), is stored once and answered with what the first gave. Before, each send stored another response,
/// and a low score opened another complaint and sent another acknowledgement.
/// </summary>
public sealed class PortalFeedbackTests(HospitalServer server)
{
    private const string Feedback = "/api/v1/portal/feedback";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Feedback_sent_twice_is_stored_once_with_one_complaint_and_another_account_cannot_reuse_its_id()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var code = "PF" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await admin.PostAsync<System.Text.Json.JsonElement>("/api/v1/feedback/forms", new SaveFeedbackFormRequest(
            code, "Portal feedback " + code, FeedbackFormType.Portal, [FeedbackAspect.Overall], IncludesNps: false, AllowsComment: true,
            null, null, null, IsActive: true, null));
        var formId = await FormIdAsync(code);

        var (patient, portal) = await PortalPatientAsync(frontOffice);
        var submissionId = Guid.NewGuid();
        var request = new PortalFeedbackRequest(patient, formId, null, new RatingsInput(null, null, null, null, null, null, Overall: 1), null,
            "Waited three hours at the pharmacy", WantsCallback: false, null, submissionId);

        // A low score: stored with a complaint. Sent again, the same response and complaint come back, and nothing more is stored.
        var first = await portal.PostAsync<Answer>(Feedback, request);
        var again = await portal.PostAsync<Answer>(Feedback, request);
        first.ComplaintNumber.ShouldNotBeNull();
        (again.ResponseId, again.ComplaintNumber).ShouldBe((first.ResponseId, first.ComplaintNumber));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<FeedbackResponse>().IgnoreQueryFilters().CountAsync(r => r.SubmissionId == submissionId, Ct)).ShouldBe(1);
            (await db.Set<Complaint>().IgnoreQueryFilters().CountAsync(c => c.FeedbackResponseId == first.ResponseId, Ct)).ShouldBe(1);
        }

        // Another filling-in of the same form is another feedback.
        var other = await portal.PostAsync<Answer>(Feedback, request with { SubmissionId = Guid.NewGuid() });
        other.ResponseId.ShouldNotBe(first.ResponseId);

        // Another patient's account sending the same id stores nothing and learns nothing of the first.
        var (stranger, strangerPortal) = await PortalPatientAsync(frontOffice);
        using var taken = await strangerPortal.SendRawAsync(HttpMethod.Post, Feedback, request with { PatientId = stranger });
        taken.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await taken.Content.ReadAsStringAsync(Ct)).ShouldNotContain(first.ResponseId.ToString());
    }

    private async Task<(Guid PatientId, ApiClient Portal)> PortalPatientAsync(ApiClient frontOffice)
    {
        var phone = "9" + Random.Shared.NextInt64(100_000_000, 999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var created = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Senthil"), MiddleName: null, LastName: "Feedback" + string.Concat(Enumerable.Range(0, 8).Select(_ => (char)('a' + Random.Shared.Next(26)))), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1975, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
        return (created.Id, await server.SignInToPortalAsync(phone));
    }

    private async Task<Guid> FormIdAsync(string code)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<FeedbackForm>().IgnoreQueryFilters()
            .Where(f => f.Code == code).Select(f => f.Id).SingleAsync(Ct);
    }

    private sealed record Answer(Guid ResponseId, string ThankYou, string? ComplaintNumber);
}
