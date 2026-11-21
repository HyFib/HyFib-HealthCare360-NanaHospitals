using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.AI.Domain;
using HyFib.HealthCare360.Modules.AI.Features.Assistant;
using HyFib.HealthCare360.Modules.AI.Features.Clinical;
using HyFib.HealthCare360.Modules.AI.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Typed and dictated text goes to the cloud AI service (Anthropic here) only under the facility's AI processing
/// agreement, as dictation does, and only with a patient's record open: with no patient, names cannot be found by
/// patterns, and never for a restricted (VIP) or sensitive-category patient, nor for the duplicate merged into one. Through
/// the note-structuring and assistant endpoints, the refusals say why and what to do, nothing is sent (a call that reached
/// Anthropic, unreachable from the tests, would answer 502) and nothing is recorded. The facility's agreement counts only
/// for its own facility, and a server is declared a model inside the hospital only at an address inside it.
/// </summary>
public sealed class AiTextPrivacyTests(HospitalServer server)
{
    private const string StructureNote = "/api/v1/ai/clinical/structure-note";

    private const string Command = "/api/v1/ai/assistant/command";

    private const string Typed = "Summarise: Meena Raghavan, 34, HIV positive on TLD, CD4 180";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Text_goes_to_the_cloud_ai_service_only_under_the_agreement_and_with_a_patient_open()
    {
        var doctor = await OwnDoctorAsync();
        var me = await doctor.GetAsync<AuthUser>("/api/v1/auth/me");
        var facilityId = me.FacilityId;
        var started = DateTimeOffset.UtcNow;
        await SetAsync(AiSettingKeys.Enabled, true, null);
        // A key made up for the run: Anthropic is chosen (ai.provider unset) and set up, but cannot be reached from the tests.
        await SetAsync(AiSettingKeys.AnthropicSecret, $"test-{Guid.NewGuid():N}", null, secret: true);
        try
        {
            // The facility has not signed the cloud provider's processing agreement: the same problem as for dictation.
            var note = await PostAsync(doctor, StructureNote, new StructureNoteRequest(Typed, null, null));
            note.Status.ShouldBe(HttpStatusCode.Conflict);
            note.Body.GetProperty("code").GetString().ShouldBe("ai.no_processing_agreement");
            note.Body.GetProperty("title").GetString().ShouldBe("No AI processing agreement for this facility");

            // The assistant gives the same problem as note structuring and dictation, not an answer.
            var command = await PostAsync(doctor, Command, new AssistantCommandRequest(Typed, new AssistantContext("/emr", null)));
            command.Status.ShouldBe(HttpStatusCode.Conflict);
            command.Body.GetProperty("code").GetString().ShouldBe("ai.no_processing_agreement");
            command.Body.GetProperty("title").GetString().ShouldBe("No AI processing agreement for this facility");

            // The offline rules still work without the agreement: a command they know is answered.
            var known = await PostAsync(doctor, Command, new AssistantCommandRequest("go to billing", new AssistantContext("/emr", null)));
            known.Status.ShouldBe(HttpStatusCode.OK);
            known.Body.GetProperty("intent").GetString().ShouldBe("navigate");

            // The screens are told AI text is not offered, and why.
            var status = await doctor.GetAsync<JsonElement>("/api/v1/ai/status");
            status.GetProperty("enabled").GetBoolean().ShouldBeFalse();
            status.GetProperty("reason").GetString().ShouldNotBeNull().ShouldContain("processing agreement");

            // Letting text with no patient open go to the cloud loosens a guarded setting: it waits for a second administrator.
            var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
            using (var asked = await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/admin/settings/{AiSettingKeys.CloudWithoutPatient}",
                       new SaveSettingRequest(JsonValue.Create(true), facilityId, false, null, null, "Staff ask the assistant general questions.")))
            {
                asked.StatusCode.ShouldBe(HttpStatusCode.Accepted);
                var request = (await asked.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct))!;
                request.Kind.ShouldBe(SettingGuard.ChangeKind);
                await admin.PostAsync($"/api/v1/approvals/{request.Id}/withdraw", new WithdrawApprovalRequest(request.Version));
            }

            // With the agreement, still nothing with no patient's record open: the refusal says to open it.
            await SetAsync(AiSettingKeys.ProcessingAgreement, true, facilityId);
            (await doctor.GetAsync<JsonElement>("/api/v1/ai/status")).GetProperty("enabled").GetBoolean().ShouldBeTrue();

            note = await PostAsync(doctor, StructureNote, new StructureNoteRequest(Typed, null, null));
            note.Status.ShouldBe(HttpStatusCode.Conflict);
            note.Body.GetProperty("code").GetString().ShouldBe("ai.patient_required");
            note.Body.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain("Open the patient's record");

            command = await PostAsync(doctor, Command, new AssistantCommandRequest(Typed, new AssistantContext("/emr", null)));
            command.Status.ShouldBe(HttpStatusCode.OK);
            command.Body.GetProperty("source").GetString().ShouldBe("rules");
            command.Body.GetProperty("parameters").GetProperty("refusal").GetString().ShouldBe("ai.patient_required");
            command.Body.GetProperty("confirmationText").GetString().ShouldNotBeNull().ShouldContain("Open the patient's record");

            // Nothing reached a provider, so nothing was recorded or charged to the doctor's quota.
            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<AiUsage>().AsNoTracking().CountAsync(u => u.UserId == me.Id && u.CreatedAt >= started, Ct)).ShouldBe(0);
        }
        finally
        {
            await RemoveAsync(AiSettingKeys.ProcessingAgreement, facilityId);
            await RemoveAsync(AiSettingKeys.AnthropicSecret, null);
            await RemoveAsync(AiSettingKeys.Enabled, null);
        }
    }

    [Fact]
    public async Task Nothing_about_a_vip_or_sensitive_category_patient_goes_to_the_cloud_even_under_the_agreement_and_for_an_old_duplicate_id()
    {
        var doctor = await OwnDoctorAsync();
        var me = await doctor.GetAsync<AuthUser>("/api/v1/auth/me");
        var facilityId = me.FacilityId;
        var started = DateTimeOffset.UtcNow;
        var vip = await RegisterAsync(isVip: true);
        var hiv = await RegisterAsync();
        await PutInCategoryAsync(hiv, SensitiveCategory.Hiv);
        var ordinaryKept = await RegisterAsync();
        await PutInCategoryAsync(ordinaryKept, SensitiveCategory.MentalHealth);
        var duplicate = await RegisterAsync();
        await MergeIntoAsync(duplicate, ordinaryKept);
        await SetAsync(AiSettingKeys.Enabled, true, null);
        await SetAsync(AiSettingKeys.AnthropicSecret, $"test-{Guid.NewGuid():N}", null, secret: true);
        await SetAsync(AiSettingKeys.ProcessingAgreement, true, facilityId);
        try
        {
            // The doctor opens the VIP and HIV charts first (break-the-glass), as the chart guard requires: a doctor who
            // legitimately opened such a chart still cannot send it to the cloud.
            foreach (var patientId in new[] { vip, hiv })
            {
                using var grant = await doctor.SendRawAsync(HttpMethod.Post, $"/api/v1/patients/{patientId}/break-glass",
                    new BreakGlassRequest("Emergency: the patient is unconscious in the ward."));
                grant.IsSuccessStatusCode.ShouldBeTrue();
            }

            // A VIP record, one in a sensitive category, and the duplicate merged into a record in one: the agreement does not
            // matter. Nothing reached Anthropic (a call would answer 502), so each is answered with the reason.
            foreach (var patientId in new[] { vip, hiv, duplicate })
            {
                var note = await PostAsync(doctor, StructureNote, new StructureNoteRequest(Typed, null, patientId));
                note.Status.ShouldBe(HttpStatusCode.Conflict);
                note.Body.GetProperty("code").GetString().ShouldBe("ai.confidential_record");

                var command = await PostAsync(doctor, Command, new AssistantCommandRequest(Typed, new AssistantContext("/emr", patientId)));
                command.Status.ShouldBe(HttpStatusCode.OK);
                command.Body.GetProperty("source").GetString().ShouldBe("rules");
                command.Body.GetProperty("parameters").GetProperty("refusal").GetString().ShouldBe("ai.confidential_record");
            }

            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<AiUsage>().AsNoTracking().CountAsync(u => u.UserId == me.Id && u.CreatedAt >= started, Ct)).ShouldBe(0);
        }
        finally
        {
            await RemoveAsync(AiSettingKeys.ProcessingAgreement, facilityId);
            await RemoveAsync(AiSettingKeys.AnthropicSecret, null);
            await RemoveAsync(AiSettingKeys.Enabled, null);
        }
    }

    [Fact]
    public async Task The_assistant_takes_the_patient_on_screen_as_its_context_only_when_the_user_may_open_the_chart()
    {
        var doctor = await OwnDoctorAsync();
        var me = await doctor.GetAsync<AuthUser>("/api/v1/auth/me");
        var facilityId = me.FacilityId;
        var started = DateTimeOffset.UtcNow;
        var vip = await RegisterAsync(isVip: true);
        await SetAsync(AiSettingKeys.Enabled, true, null);
        await SetAsync(AiSettingKeys.AnthropicSecret, $"test-{Guid.NewGuid():N}", null, secret: true);
        await SetAsync(AiSettingKeys.ProcessingAgreement, true, facilityId);
        try
        {
            // A VIP chart the doctor has not opened (no break-the-glass), sent as the assistant's context: refused as note
            // structuring refuses it, before anything about the patient is looked at, so the answer does not tell a
            // restricted or confidential record apart.
            var command = await PostAsync(doctor, Command, new AssistantCommandRequest(Typed, new AssistantContext("/emr", vip)));
            var note = await PostAsync(doctor, StructureNote, new StructureNoteRequest(Typed, null, vip));
            command.Status.ShouldBe(HttpStatusCode.Forbidden);
            (command.Status, command.Body.GetProperty("code").GetString()).ShouldBe((note.Status, note.Body.GetProperty("code").GetString()));

            // An id no patient has: not found, as for the chart.
            (await PostAsync(doctor, Command, new AssistantCommandRequest(Typed, new AssistantContext("/emr", Guid.NewGuid())))).Status
                .ShouldBe(HttpStatusCode.NotFound);

            await using var scope = server.Services.CreateAsyncScope();
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AiUsage>().AsNoTracking()
                .CountAsync(u => u.UserId == me.Id && u.CreatedAt >= started, Ct)).ShouldBe(0);
        }
        finally
        {
            await RemoveAsync(AiSettingKeys.ProcessingAgreement, facilityId);
            await RemoveAsync(AiSettingKeys.AnthropicSecret, null);
            await RemoveAsync(AiSettingKeys.Enabled, null);
        }
    }

    [Fact]
    public async Task An_agreement_recorded_for_another_facility_does_not_let_this_facilitys_text_go_to_the_cloud()
    {
        var doctor = await OwnDoctorAsync();
        var me = await doctor.GetAsync<AuthUser>("/api/v1/auth/me");
        var started = DateTimeOffset.UtcNow;
        var patientId = await RegisterAsync();
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var annexe = await admin.PostAsync<Created>("/api/v1/masters/facilities", new SaveFacilityRequest(
            Letters(6).ToUpperInvariant(), "Nana Hospitals Annexe " + Letters(4), null, new Address { City = "Chennai", PinCode = "600002" },
            null, null, null, null, null, null, null, null, null, null, IsActive: false, null));
        (annexe.Id == me.FacilityId).ShouldBeFalse();
        await SetAsync(AiSettingKeys.Enabled, true, null);
        await SetAsync(AiSettingKeys.AnthropicSecret, $"test-{Guid.NewGuid():N}", null, secret: true);
        await SetAsync(AiSettingKeys.ProcessingAgreement, true, annexe.Id);
        try
        {
            var note = await PostAsync(doctor, StructureNote, new StructureNoteRequest(Typed, null, patientId));
            note.Status.ShouldBe(HttpStatusCode.Conflict);
            note.Body.GetProperty("code").GetString().ShouldBe("ai.no_processing_agreement");

            var command = await PostAsync(doctor, Command, new AssistantCommandRequest(Typed, new AssistantContext("/emr", patientId)));
            command.Status.ShouldBe(HttpStatusCode.Conflict);
            command.Body.GetProperty("code").GetString().ShouldBe("ai.no_processing_agreement");

            (await doctor.GetAsync<JsonElement>("/api/v1/ai/status")).GetProperty("enabled").GetBoolean().ShouldBeFalse();

            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            (await db.Set<AiUsage>().AsNoTracking().CountAsync(u => u.UserId == me.Id && u.CreatedAt >= started, Ct)).ShouldBe(0);
        }
        finally
        {
            await RemoveAsync(AiSettingKeys.ProcessingAgreement, annexe.Id);
            await RemoveAsync(AiSettingKeys.AnthropicSecret, null);
            await RemoveAsync(AiSettingKeys.Enabled, null);
        }
    }

    [Fact]
    public async Task A_server_can_be_declared_local_only_at_an_address_inside_the_hospital()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var facilityId = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId;

        // Azure OpenAI or another outside address: refused at once, whatever it is called.
        using (var azure = await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/admin/settings/{AiSettingKeys.OpenAi}", new SaveSettingRequest(
                   JsonNode.Parse("""{"baseUrl":"https://hospital.openai.azure.com/openai/v1","model":"gpt","local":true}"""), facilityId, false, null, null,
                   "Keep the notes in the hospital.")))
        {
            azure.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await azure.Content.ReadAsStringAsync(Ct)).ShouldContain("hospital's own network");
        }

        // A private address is accepted, and, as every change of ai.openai, waits for a second administrator.
        using var inside = await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/admin/settings/{AiSettingKeys.OpenAi}", new SaveSettingRequest(
            JsonNode.Parse("""{"baseUrl":"https://llm.hospital.lan/v1","model":"local-model","local":true}"""), facilityId, false, null, null,
            "A model server in the server room."));
        inside.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var request = (await inside.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct))!;
        await admin.PostAsync($"/api/v1/approvals/{request.Id}/withdraw", new WithdrawApprovalRequest(request.Version));
    }

    private sealed record Created(Guid Id);

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    /// <summary>A new patient on a new number and under a new name, who may be restricted (VIP).</summary>
    private async Task<Guid> RegisterAsync(bool isVip = false)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var created = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: null, FirstName: TestPatients.FirstName("Meena"), MiddleName: null, LastName: "Privacy" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1980, 1, 1).AddDays(Random.Shared.Next(7300)), AgeYears: null, AgeMonths: null,
            Phone: "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => (char)('0' + Random.Shared.Next(10)))), AlternatePhone: null, Email: null,
            Address: null, BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null,
            EmergencyContactPhone: null, EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null,
            PreferredLanguage: null, Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: isVip,
            Notes: null, ConfirmedNotDuplicate: true));
        return created.Id;
    }

    private async Task PutInCategoryAsync(Guid patientId, SensitiveCategory category)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await db.Set<Patient>().Where(p => p.Id == patientId).ExecuteUpdateAsync(s => s.SetProperty(p => p.SensitiveCategories, category), Ct);
    }

    /// <summary>The duplicate is merged into the record kept, as a merge leaves it: inactive, pointing at the record kept.</summary>
    private async Task MergeIntoAsync(Guid duplicate, Guid kept)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await db.Set<Patient>().Where(p => p.Id == duplicate)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.MergedIntoPatientId, kept).SetProperty(p => p.IsActive, false), Ct);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(ApiClient client, string path, object body)
    {
        using var response = await client.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private async Task SetAsync<T>(string key, T value, Guid? facilityId, bool secret = false)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(key, value, facilityId, secret, Ct);
    }

    private async Task RemoveAsync(string key, Guid? facilityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(key, facilityId, Ct);
    }

    /// <summary>
    /// A doctor of the test's own, so that the AI endpoints' limits on each user (20 requests a minute, 60 an hour) are not
    /// shared with the other tests that call them: the seeded doctor's requests elsewhere would answer 429 here.
    /// </summary>
    private async Task<ApiClient> OwnDoctorAsync()
    {
        var userName = "it-ai-" + Guid.NewGuid().ToString("N")[..12];
        await server.CreateStaffAccountAsync(userName, SystemRoles.Doctor);
        return await server.SignInAsync(userName);
    }
}
