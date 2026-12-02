using System.Net;
using System.Text.Json;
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
/// category. Break-the-glass opens them, as it opens the chart.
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
