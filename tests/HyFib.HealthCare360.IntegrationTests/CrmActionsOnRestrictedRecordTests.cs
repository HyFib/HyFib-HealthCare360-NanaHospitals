using HyFib.HealthCare360.Modules.Engagement;
using HyFib.HealthCare360.Modules.Engagement.Domain;
using HyFib.HealthCare360.Modules.Engagement.Features.Campaigns;
using HyFib.HealthCare360.Modules.Engagement.Features.FollowUps;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Acting on a restricted (VIP) patient's follow-up call (rescheduling it, recording a call, cancelling it, sending the
/// patient the reminder) opens their record, as opening the follow-up does (EHR-07): it is refused to a user who may not open
/// the record, and nothing of the patient's changes; a break-the-glass grant, or the restricted-read permission, lets them
/// through. Opening the follow-up already checked; these four did not when the check reached main
/// (PatientAccessGuardTests, the baseline). The audience preview names a restricted patient by the initials to a user who may
/// not open the record, as the follow-up worklist does.
/// </summary>
public sealed class CrmActionsOnRestrictedRecordTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions => ["update", "attempt", "cancel", "remind"];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        // Refused, with nothing of the patient's changed; let through once the user breaks the glass.
        var record = await RestrictedRecordAsync();
        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "crm follow-up " + action, EngagementPermissions.FollowUpsManage);
        var before = await RestrictedRecordActors.FootprintAsync(server, record.PatientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, Method(action), Path(action, record), Body(action, record));
        (await RestrictedRecordActors.FootprintAsync(server, record.PatientId)).ShouldBe(before, $"a refused {action} changes nothing of the patient's");

        await RestrictedRecordActors.BreakGlassAsync(user, record.PatientId);
        await SendAsync(user, action, record);
        await ShouldBeDoneAsync(action, record);

        // One who may open restricted records (patients.restricted.read) is let through at once.
        var another = await RestrictedRecordAsync();
        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "crm follow-up " + action, EngagementPermissions.FollowUpsManage);
        await SendAsync(mayOpen, action, another);
        await ShouldBeDoneAsync(action, another);
    }

    [Fact]
    public async Task The_audience_preview_shows_a_restricted_patient_as_initials_until_the_glass_is_broken_and_by_name_to_one_who_may_open_the_record()
    {
        // A patient of a city of their own, who agreed to marketing messages, is the preview's only sample.
        var city = "Preview" + Guid.NewGuid().ToString("N")[..8];
        var first = TestPatients.FirstName("Veena");
        var patient = await RegisterAsync(first, "Kumari", city);
        await ConsentAsync(patient.Id, ConsentType.MarketingCommunication);
        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        var fullName = await RestrictedRecords.FullNameAsync(server, patient.Id);

        async Task<AudienceSampleItem> SampleAsync(ApiClient user) =>
            (await user.PostAsync<AudiencePreview>("/api/v1/crm/campaigns/audience-preview", new SegmentInput(null, null, null, city, null, null, null)))
            .Sample.ShouldHaveSingleItem();

        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "crm audience", EngagementPermissions.CampaignsManage);
        var hidden = await SampleAsync(user);
        (hidden.Uhid, hidden.MaskedName).ShouldBe((patient.Uhid, PatientNames.Restricted(fullName)));

        await RestrictedRecordActors.BreakGlassAsync(user, patient.Id);
        (await SampleAsync(user)).MaskedName.ShouldBe($"{first} K.");

        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "crm audience", EngagementPermissions.CampaignsManage);
        (await SampleAsync(mayOpen)).MaskedName.ShouldBe($"{first} K.");
    }

    private static HttpMethod Method(string action) => action == "update" ? HttpMethod.Put : HttpMethod.Post;

    private static string Path(string action, Record record) => action switch
    {
        "update" => $"/api/v1/crm/follow-ups/{record.TaskId}",
        "attempt" => $"/api/v1/crm/follow-ups/{record.TaskId}/attempts",
        "cancel" => $"/api/v1/crm/follow-ups/{record.TaskId}/cancel",
        "remind" => $"/api/v1/crm/follow-ups/{record.TaskId}/remind",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static object? Body(string action, Record record) => action switch
    {
        "update" => new UpdateFollowUpRequest(Today().AddDays(3), null, FollowUpPriority.High, "Moved at the patient's request", record.Version),
        "attempt" => new FollowUpAttemptRequest(FollowUpOutcome.CallBackLater, "Asked to be called after lunch", Today().AddDays(2)),
        "cancel" => new CancelFollowUpRequest("The patient asked us not to call"),
        "remind" => null,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static async Task SendAsync(ApiClient user, string action, Record record)
    {
        if (action == "update")
        {
            await user.PutAsync(Path(action, record), Body(action, record));
        }
        else
        {
            await user.PostAsync(Path(action, record), Body(action, record));
        }
    }

    private async Task ShouldBeDoneAsync(string action, Record record)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var task = await db.Set<FollowUpTask>().IgnoreQueryFilters().AsNoTracking().SingleAsync(t => t.Id == record.TaskId, Ct);
        switch (action)
        {
            case "update":
                (task.DueDate, task.Priority).ShouldBe((Today().AddDays(3), FollowUpPriority.High));
                break;
            case "attempt":
                (task.Attempts, task.Outcome).ShouldBe((1, FollowUpOutcome.CallBackLater));
                break;
            case "cancel":
                task.Status.ShouldBe(FollowUpStatus.Cancelled);
                break;
            case "remind":
                task.ReminderSentAt.ShouldNotBeNull();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    /// <summary>
    /// A patient with a mobile number who agreed to SMS updates and an open follow-up call, made by the hospital administrator
    /// while the record was open to them, then made restricted (VIP).
    /// </summary>
    private async Task<Record> RestrictedRecordAsync()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var patient = await RegisterAsync(TestPatients.FirstName("Suresh"), "Callback", null);
        await ConsentAsync(patient.Id, ConsentType.SmsWhatsAppUpdates);
        var id = await admin.PostAsync<Guid>("/api/v1/crm/follow-ups", new CreateFollowUpRequest(
            patient.Id, null, FollowUpType.PostConsultation, Today().AddDays(1), null, FollowUpPriority.Normal, "Ask how the dressing is healing"));
        var version = (await admin.GetAsync<FollowUpDetail>($"/api/v1/crm/follow-ups/{id}")).Version;
        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        return new Record(patient.Id, id, version);
    }

    private sealed record Record(Guid PatientId, Guid TaskId, uint Version);

    private async Task<PatientCreated> RegisterAsync(string firstName, string lastName, string? city)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        return await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: null, FirstName: firstName, MiddleName: null, LastName: lastName, Gender: Gender.Female,
            DateOfBirth: new DateOnly(1970, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10))), AlternatePhone: null, Email: null,
            Address: city is null ? null : new Address { City = city }, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
    }

    private async Task ConsentAsync(Guid patientId, ConsentType type)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        await frontOffice.PostAsync($"/api/v1/patients/{patientId}/consents", new CaptureConsentRequest(
            type, ConsentVersion: "1.0", Granted: true, WitnessName: null, SignedByRelation: null, SignedByName: null, DocumentFileId: null, Notes: null));
    }

    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
}
