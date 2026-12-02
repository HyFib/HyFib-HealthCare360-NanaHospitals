using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Interop.Abdm;
using HyFib.HealthCare360.Modules.Interop.Domain;
using HyFib.HealthCare360.Modules.Interop.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Features;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Records another provider sent through ABDM join the patient's clinical record, so they follow the chart's rule (EHR-07,
/// review IV-2): for a restricted (VIP) patient, or one in a sensitive category the doctor does not hold, the doctor can
/// neither list nor open them, see which providers hold the patient's records, nor ask for more, and the refusal names no
/// category. Break-the-glass opens them, as it opens the chart. A restricted patient's ABHA checks, which show who the ABHA
/// belongs to, follow the rule of the record the same way (review T1).
/// </summary>
[Collection(FeatureSwitchCollection.Name)]
public sealed class AbdmReceivedRecordGuardTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_restricted_or_confidential_patients_received_records_and_consent_requests_are_closed_to_a_doctor_who_may_not_open_the_chart()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var vip = await TestPatients.RegisterAsync(frontOffice,
            AbdmExportTests.Registration(AbdmExportTests.NewAbha(), "vip." + AbdmExportTests.Letters(8) + "@sbx") with { IsVip = true });
        var confidential = await TestPatients.RegisterAsync(frontOffice,
            AbdmExportTests.Registration(AbdmExportTests.NewAbha(), "mtp." + AbdmExportTests.Letters(8) + "@sbx"));
        await PutInCategoryAsync(confidential.Id, SensitiveCategory.Mtp);
        var vipReceived = await ReceivedAsync(vip.Id);
        var confidentialReceived = await ReceivedAsync(confidential.Id);
        var ask = new AbdmConsentRequestInput("CAREMGT", ["OPConsultation"], new DateOnly(2024, 1, 1), DateOnly.FromDateTime(DateTime.UtcNow), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)));

        try
        {
            await SwitchAsync(enabled: true);
            foreach (var (patientId, received) in new[] { (vip.Id, vipReceived), (confidential.Id, confidentialReceived) })
            {
                var path = $"/api/v1/abdm/patients/{patientId}";
                await RefusedAsync(doctor, HttpMethod.Get, $"{path}/received-records", null);
                await RefusedAsync(doctor, HttpMethod.Get, $"{path}/received-records/{received.RecordId}", null);
                await RefusedAsync(doctor, HttpMethod.Get, $"{path}/consent-requests", null);
                await RefusedAsync(doctor, HttpMethod.Post, $"{path}/consent-requests", ask);
                await RefusedAsync(doctor, HttpMethod.Post, $"{path}/consent-requests/{received.ConsentRequestId}/retry", null);
                await RefusedAsync(doctor, HttpMethod.Post, $"{path}/consent-artefacts/{received.ArtefactId}/records-requests", null);
            }

            // Break-the-glass opens the restricted record: the doctor then sees what arrived, and opens it.
            await doctor.PostAsync<JsonElement>($"/api/v1/patients/{vip.Id}/break-glass", new BreakGlassRequest("Unconscious in casualty; need the history from her last hospital"));
            var listed = await doctor.GetAsync<List<AbdmReceivedRecordSummary>>($"/api/v1/abdm/patients/{vip.Id}/received-records");
            listed.ShouldHaveSingleItem().Id.ShouldBe(vipReceived.RecordId);
            (await doctor.GetAsync<AbdmReceivedRecordView>($"/api/v1/abdm/patients/{vip.Id}/received-records/{vipReceived.RecordId}")).Record.Title.ShouldBe("Discharge summary");
            (await doctor.GetAsync<List<AbdmConsentRequestView>>($"/api/v1/abdm/patients/{vip.Id}/consent-requests")).ShouldHaveSingleItem()
                .Artefacts.ShouldHaveSingleItem().HipName.ShouldBe("City Care Hospital");
        }
        finally
        {
            await SwitchAsync(enabled: false);
        }
    }

    [Fact]
    public async Task A_restricted_patients_abha_checks_are_closed_to_staff_who_may_not_open_the_record()
    {
        // A check shows who the ABHA belongs to: its name, ABHA address, gender and year of birth, and how they differ.
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var vip = await TestPatients.RegisterAsync(frontOffice, AbdmExportTests.Registration(AbdmExportTests.NewAbha(), null) with { IsVip = true });
        var (finished, waiting) = await AbhaChecksAsync(vip.Id);

        try
        {
            await SwitchAsync(enabled: true);

            // The desk checks identities but may not open a restricted record: it sees no check, starts none and enters no
            // code, and is told nothing about the patient; ABDM is asked nothing.
            var path = $"/api/v1/abdm/patients/{vip.Id}/abha-checks";
            await RefusedAsync(frontOffice, HttpMethod.Get, path, null);
            await RefusedAsync(frontOffice, HttpMethod.Post, path, new AbhaVerificationStart(AbhaLoginHint.AbhaNumber));
            await RefusedAsync(frontOffice, HttpMethod.Post, $"/api/v1/abdm/abha-checks/{waiting}/code", new AbhaVerificationCode("246810"));

            // Who may open the record sees the checks.
            var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
            var checks = await admin.GetAsync<List<AbhaVerificationView>>(path);
            checks.Single(c => c.Id == finished).Name.ShouldBe("Asha Rao");
        }
        finally
        {
            await SwitchAsync(enabled: false);
        }
    }

    /// <summary>Two ABHA checks of the patient's: one finished, the ABHA's holder named, and one waiting for its code.</summary>
    private async Task<(Guid Finished, Guid Waiting)> AbhaChecksAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var now = DateTimeOffset.UtcNow;
        var finished = new AbdmAbhaVerification
        {
            PatientId = patientId,
            Method = AbhaLoginHint.AbhaNumber,
            TxnId = string.Empty,
            Status = AbhaVerificationStatus.Mismatch,
            CodeExpiresAt = now.AddMinutes(-50),
            CompletedAt = now.AddMinutes(-55),
            AbhaNumberMasked = "xx-xxxx-xxxx-3210",
            AbhaAddress = "asha.rao@sbx",
            Name = "Asha Rao",
            Gender = "F",
            YearOfBirth = 1983,
            DifferencesJson = """["The name on the ABHA is Asha Rao."]""",
        };
        var waiting = new AbdmAbhaVerification
        {
            PatientId = patientId,
            Method = AbhaLoginHint.AbhaNumber,
            TxnId = Guid.NewGuid().ToString(),
            Status = AbhaVerificationStatus.CodeSent,
            CodeExpiresAt = now.AddMinutes(9),
        };
        db.AddRange(finished, waiting);
        await db.SaveChangesAsync(Ct);
        return (finished.Id, waiting.Id);
    }

    private static async Task RefusedAsync(ApiClient client, HttpMethod method, string path, object? body)
    {
        using var response = await client.SendRawAsync(method, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path}: {text}");
        text.ShouldContain("patient.restricted");
        text.ShouldContain(PatientAccessGuard.RestrictedMessage, Case.Sensitive, "the refusal names no category");
        text.ShouldNotContain("pregnancy", Case.Insensitive);
        text.ShouldNotContain("MTP", Case.Sensitive);
    }

    private sealed record Received(Guid ConsentRequestId, string ArtefactId, Guid RecordId);

    /// <summary>A record received from City Care Hospital under a granted consent, as the data flow keeps it.</summary>
    private async Task<Received> ReceivedAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var eraseAt = DateTimeOffset.UtcNow.AddDays(30);
        var request = new AbdmConsentRequest
        {
            PatientId = patientId,
            AbhaAddress = "guard@sbx",
            GatewayRequestId = Guid.NewGuid(),
            ConsentRequestId = Guid.NewGuid().ToString(),
            Status = AbdmConsentRequestStatus.Granted,
            Purpose = "CAREMGT",
            HiTypes = "DischargeSummary",
            RequesterName = "Dr. Test",
            DateFrom = DateTimeOffset.UtcNow.AddYears(-1),
            DateTo = DateTimeOffset.UtcNow,
            DataEraseAt = eraseAt,
        };
        var artefact = new AbdmConsentArtefact
        {
            ConsentRequestEntityId = request.Id,
            PatientId = patientId,
            ArtefactId = Guid.NewGuid().ToString(),
            Status = AbdmHealthInformationService.Granted,
            HipId = "IN2910000001",
            HipName = "City Care Hospital",
            DataEraseAt = eraseAt,
        };
        var transfer = new AbdmHealthInformationRequest
        {
            ArtefactEntityId = artefact.Id,
            PatientId = patientId,
            GatewayRequestId = Guid.NewGuid(),
            Status = AbdmHealthInformationStatus.Received,
            Nonce = "nonce",
            KeyExpiresAt = eraseAt,
        };
        var record = new AbdmReceivedRecord
        {
            RequestEntityId = transfer.Id,
            PatientId = patientId,
            CareContextReference = "visit/1",
            PageNumber = 1,
            Title = "Discharge summary",
            Content = """{"resourceType":"Bundle","type":"document"}""",
            ChecksumMatches = true,
        };
        db.AddRange(request, artefact, transfer, record);
        await db.SaveChangesAsync(Ct);
        return new Received(request.Id, artefact.ArtefactId, record.Id);
    }

    private async Task PutInCategoryAsync(Guid patientId, SensitiveCategory category)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var patient = await db.Set<Patient>().SingleAsync(p => p.Id == patientId, Ct);
        patient.SensitiveCategories |= category;
        await db.SaveChangesAsync(Ct);
    }

    private async Task SwitchAsync(bool enabled)
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        (await admin.SetFeatureAsync(FeatureKeys.Abdm, new SetFeatureRequest(enabled))).Enabled.ShouldBe(enabled);
    }
}
