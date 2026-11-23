using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.AI.Domain;
using HyFib.HealthCare360.Modules.AI.Features.Voice;
using HyFib.HealthCare360.Modules.AI.Services.Speech;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Server speech-to-text sends no raw audio: nothing at all until the facility's AI processing agreement is recorded
/// (a guarded setting a second administrator approves), then only the speech, silence taken out, at most two minutes of
/// it, as a plain mono WAV, and never the dictation of a restricted (VIP) or sensitive-category patient, which is typed
/// instead. The fake speech service keeps exactly what left the server.
/// </summary>
public sealed class SpeechPrivacyTests(HospitalServer server)
{
    private const string Transcribe = "/api/v1/ai/voice/transcribe";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Dictation_leaves_only_as_speech_and_only_under_the_facilitys_agreement()
    {
        var doctor = await OwnDoctorAsync();
        var facilityId = (await doctor.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId;
        var open = await RegisterAsync();
        await SetAsync("ai.enabled", true, null);
        await SetAsync("ai.speech", new { provider = "whisper", url = FakeSpeechService.BaseUrl, model = "whisper-1", language = "en" }, null);
        server.Speech.Clear();
        try
        {
            // Without the agreement: refused, nothing sent, and the screens are told dictation is not offered.
            var refused = await PostAsync(doctor, Wav(Silence(1), Tone(2), Silence(3)));
            refused.Status.ShouldBe(HttpStatusCode.Conflict);
            refused.Body.GetProperty("code").GetString().ShouldBe("ai.no_processing_agreement");
            server.Speech.Uploads.ShouldBeEmpty();
            var status = await doctor.GetAsync<JsonElement>("/api/v1/ai/status");
            status.GetProperty("serverSpeechToText").GetBoolean().ShouldBeFalse();

            // Turning the agreement on is loosening a guarded setting: it waits for a second administrator.
            var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
            ApprovalRequestDto request;
            using (var asked = await admin.SendRawAsync(HttpMethod.Put, "/api/v1/admin/settings/ai.processingAgreement",
                       new SaveSettingRequest(JsonValue.Create(true), facilityId, false, null, null, "Agreement signed with the speech service.")))
            {
                asked.StatusCode.ShouldBe(HttpStatusCode.Accepted);
                request = (await asked.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct))!;
                request.Kind.ShouldBe(SettingGuard.ChangeKind);
            }

            (await PostAsync(doctor, Wav(Tone(1)), patientId: open)).Status.ShouldBe(HttpStatusCode.Conflict, "nothing is sent while the agreement waits");
            await admin.PostAsync($"/api/v1/approvals/{request.Id}/withdraw", new WithdrawApprovalRequest(request.Version));
            await SetAsync("ai.processingAgreement", true, facilityId);

            // One second of speech between four seconds of silence: only the speech (with 200 ms either side) leaves.
            var heard = await PostAsync(doctor, Wav(Silence(2), Tone(1), Silence(2)), patientId: open);
            heard.Status.ShouldBe(HttpStatusCode.OK);
            heard.Body.GetProperty("text").GetString().ShouldBe("Fever for two days");
            var sent = server.Speech.Uploads.ShouldHaveSingleItem();
            PcmAudio.TryRead(sent, out var clip, out _).ShouldBeTrue();
            clip.Duration.TotalSeconds.ShouldBeInRange(1.0, 1.5);
            clip.Samples.Take(clip.SampleRate / 10).ShouldNotContain(s => Math.Abs((int)s) > 3000, "the margin before the speech is room tone, not more speech");
            sent.Length.ShouldBe(44 + (clip.Samples.Length * 2), "a plain WAV: the format and the samples, no other chunks");
            heard.Body.GetProperty("sentMs").GetInt32().ShouldBeInRange(1000, 1500);

            // Silence alone is not sent at all.
            var quiet = await PostAsync(doctor, Wav(Silence(3)), patientId: open);
            quiet.Status.ShouldBe(HttpStatusCode.OK);
            quiet.Body.GetProperty("text").GetString().ShouldBeEmpty();
            server.Speech.Uploads.Count.ShouldBe(1);

            // More than two minutes of speech is refused before anything is sent.
            var tooLong = await PostAsync(doctor, Wav(Tone(125)), patientId: open);
            tooLong.Status.ShouldBe(HttpStatusCode.BadRequest);
            server.Speech.Uploads.Count.ShouldBe(1);

            // Compressed audio cannot be looked inside, so it is refused rather than sent.
            var webm = new byte[64];
            new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }.CopyTo(webm, 0);
            (await PostAsync(doctor, webm, "audio/webm", patientId: open)).Status.ShouldBe(HttpStatusCode.BadRequest);
            server.Speech.Uploads.Count.ShouldBe(1);
        }
        finally
        {
            await RemoveAsync("ai.processingAgreement", facilityId);
            await RemoveAsync("ai.speech", null);
            await RemoveAsync("ai.enabled", null);
        }
    }

    [Fact]
    public async Task The_dictation_of_a_vip_or_sensitive_category_patient_never_leaves_for_the_speech_service()
    {
        var doctor = await OwnDoctorAsync();
        var me = await doctor.GetAsync<AuthUser>("/api/v1/auth/me");
        var started = DateTimeOffset.UtcNow;
        var vip = await RegisterAsync(isVip: true);
        var hiv = await RegisterAsync();
        var mtp = await RegisterAsync();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var patients = scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>();
            await patients.Where(p => p.Id == hiv).ExecuteUpdateAsync(s => s.SetProperty(p => p.SensitiveCategories, SensitiveCategory.Hiv), Ct);
            await patients.Where(p => p.Id == mtp).ExecuteUpdateAsync(s => s.SetProperty(p => p.SensitiveCategories, SensitiveCategory.Mtp), Ct);
        }

        var ordinary = await RegisterAsync();
        await SetAsync("ai.enabled", true, null);
        await SetAsync("ai.speech", new { provider = "whisper", url = FakeSpeechService.BaseUrl, model = "whisper-1", language = "en" }, null);
        await SetAsync("ai.processingAgreement", true, me.FacilityId);
        server.Speech.Clear();
        try
        {
            // A record the doctor may not open (a VIP, or MTP, which only the MRD officer holds; the doctor holds HIV) is refused as
            // the chart is, before anything about the patient is looked at: the endpoint says nothing about whether the patient
            // is restricted, and nothing is sent.
            foreach (var patientId in new[] { vip, mtp })
            {
                var closed = await PostAsync(doctor, Wav(Silence(1), Tone(2), Silence(1)), patientId: patientId);
                closed.Status.ShouldBe(HttpStatusCode.Forbidden);
                closed.Body.GetProperty("code").GetString().ShouldBe("patient.restricted");
            }

            // No audio is needed for that check: a request without a recording learns nothing either.
            (await PostAsync(doctor, [], patientId: vip)).Status.ShouldBe(HttpStatusCode.Forbidden);
            (await PostAsync(doctor, [], patientId: Guid.CreateVersion7())).Status.ShouldBe(HttpStatusCode.NotFound);

            // A doctor who may open the chart (HIV, or after break-the-glass for the others) still cannot send the patient's speech
            // to the speech service: the agreement is recorded, yet nothing is sent and the doctor is told to type the note.
            foreach (var patientId in new[] { vip, mtp, hiv })
            {
                if (patientId != hiv)
                {
                    using var grant = await doctor.SendRawAsync(HttpMethod.Post, $"/api/v1/patients/{patientId}/break-glass",
                        new BreakGlassRequest("Emergency: the patient is unconscious in the ward."));
                    grant.IsSuccessStatusCode.ShouldBeTrue();
                }

                var refused = await PostAsync(doctor, Wav(Silence(1), Tone(2), Silence(1)), patientId: patientId);
                refused.Status.ShouldBe(HttpStatusCode.Conflict);
                refused.Body.GetProperty("code").GetString().ShouldBe("ai.patient_kept_from_cloud");
                refused.Body.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain("Type the note instead");
                server.Speech.Uploads.ShouldBeEmpty();
            }

            // With no patient open the speech is refused, as text is, unless the facility allows it: nothing is sent.
            var noPatient = await PostAsync(doctor, Wav(Tone(1)));
            noPatient.Status.ShouldBe(HttpStatusCode.Conflict);
            noPatient.Body.GetProperty("code").GetString().ShouldBe("ai.patient_required");
            server.Speech.Uploads.ShouldBeEmpty();

            await using (var scope = server.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                (await db.Set<AiUsage>().AsNoTracking().CountAsync(u => u.UserId == me.Id && u.CreatedAt >= started, Ct)).ShouldBe(0);
            }

            // An ordinary patient's dictation is sent as before.
            (await PostAsync(doctor, Wav(Tone(1)), patientId: ordinary)).Status.ShouldBe(HttpStatusCode.OK);

            // With ai.cloudWithoutPatient on, speech with no patient goes too, and is recorded as having none.
            await SetAsync("ai.cloudWithoutPatient", true, me.FacilityId);
            (await PostAsync(doctor, Wav(Tone(1)))).Status.ShouldBe(HttpStatusCode.OK);
            server.Speech.Uploads.Count.ShouldBe(2);
            await using var recorded = server.Services.CreateAsyncScope();
            var usage = await recorded.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AiUsage>().AsNoTracking()
                .Where(u => u.UserId == me.Id && u.CreatedAt >= started).OrderBy(u => u.CreatedAt).ToListAsync(Ct);
            usage.Select(u => u.PatientId).ShouldBe([ordinary, null]);
        }
        finally
        {
            await RemoveAsync("ai.cloudWithoutPatient", me.FacilityId);
            await RemoveAsync("ai.processingAgreement", me.FacilityId);
            await RemoveAsync("ai.speech", null);
            await RemoveAsync("ai.enabled", null);
        }
    }

    private async Task<Guid> RegisterAsync(bool isVip = false)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var created = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: null, FirstName: TestPatients.FirstName("Selvi"), MiddleName: null,
            LastName: "Speech" + string.Concat(Enumerable.Range(0, 8).Select(_ => (char)('a' + Random.Shared.Next(26)))), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1980, 1, 1).AddDays(Random.Shared.Next(7300)), AgeYears: null, AgeMonths: null,
            Phone: "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => (char)('0' + Random.Shared.Next(10)))), AlternatePhone: null, Email: null,
            Address: null, BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null,
            EmergencyContactPhone: null, EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null,
            PreferredLanguage: null, Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: isVip,
            Notes: null, ConfirmedNotDuplicate: true));
        return created.Id;
    }

    private const int Rate = 16_000;

    private static short[] Silence(double seconds)
    {
        // Room tone: a faint hiss, as a real microphone records between words.
        var random = new Random(7);
        return [.. Enumerable.Range(0, (int)(seconds * Rate)).Select(_ => (short)random.Next(-40, 40))];
    }

    private static short[] Tone(double seconds) =>
        [.. Enumerable.Range(0, (int)(seconds * Rate)).Select(i => (short)(8000 * Math.Sin(2 * Math.PI * 220 * i / Rate)))];

    private static byte[] Wav(params short[][] parts) => PcmAudio.ToWav(new PcmClip(Rate, [.. parts.SelectMany(p => p)]));

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(
        ApiClient client, byte[] audio, string type = "audio/wav", Guid? patientId = null)
    {
        using var form = new MultipartFormDataContent();
        if (patientId is { } id)
        {
            form.Add(new StringContent(id.ToString()), "patientId");
        }

        var file = new ByteArrayContent(audio);
        file.Headers.ContentType = new MediaTypeHeaderValue(type);
        form.Add(file, "audio", type == "audio/wav" ? "voice.wav" : "voice.webm");
        using var response = await client.SendContentAsync(HttpMethod.Post, Transcribe, form);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private async Task SetAsync<T>(string key, T value, Guid? facilityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(key, value, facilityId, cancellationToken: Ct);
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
