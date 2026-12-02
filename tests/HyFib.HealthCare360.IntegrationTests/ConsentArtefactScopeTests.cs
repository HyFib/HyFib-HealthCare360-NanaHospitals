using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Modules.Privacy.Domain;
using HyFib.HealthCare360.Modules.Privacy.Services;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A consent manager's artefact for record sharing (DPDP Rules 2025, rule 4) shares what it names, from when it says
/// (review IV-1): an artefact for allergies lets another provider read the patient's allergies through the FHIR API and
/// not their vital signs; an item that names no kind of record is refused, never read as the whole record; and an artefact
/// that starts next week is the patient's consent from next week, not before, unless the patient refuses at the desk
/// meanwhile, which ends it and tells the consent manager.
/// </summary>
public sealed class ConsentArtefactScopeTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_artefact_for_allergies_shares_the_allergies_and_not_the_rest_of_the_record()
    {
        var (patient, principal) = await RegisterPatientAsync();
        var (code, secret) = await RegisterSimulatorAsync();
        var (partner, _, _) = await ScopedRecordSharingTests.PartnerAsync(server);
        var (allergy, vitals) = await RecordsAsync(patient);

        using var answer = await SendEventAsync(code, secret, Granted("art-" + Letters(10), principal, ["allergies"], DateTimeOffset.UtcNow.AddMinutes(-1)));
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync(Ct));

        var consent = (await ConsentsAsync(patient)).ShouldHaveSingleItem();
        consent.ShareKinds.ShouldBe([SharedRecordKind.Allergies]);
        consent.ShareUntil.ShouldNotBeNull();

        (await ScopedRecordSharingTests.FhirAsync(partner, $"AllergyIntolerance/{allergy}", "TREAT")).Status.ShouldBe(200);
        ScopedRecordSharingTests.Matches((await ScopedRecordSharingTests.FhirAsync(partner, $"AllergyIntolerance?patient={patient}", "TREAT")).Body)
            .ShouldBe([allergy.ToString("D")]);
        ScopedRecordSharingTests.Matches((await ScopedRecordSharingTests.FhirAsync(partner, $"Observation?patient={patient}", "TREAT")).Body)
            .ShouldNotContain(id => id.Contains(vitals.ToString("D"), StringComparison.Ordinal), "the patient agreed to share allergies, not vital signs");
    }

    [Fact]
    public async Task An_item_that_names_no_kind_of_record_is_refused_and_nothing_is_shared()
    {
        var (patient, principal) = await RegisterPatientAsync();
        var (code, secret) = await RegisterSimulatorAsync();

        using var answer = await SendEventAsync(code, secret, Granted("art-" + Letters(10), principal, ["lab-reports", "discharge-summary"], DateTimeOffset.UtcNow.AddMinutes(-1)));

        answer.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await answer.Content.ReadAsStringAsync(Ct);
        problem.ShouldContain("privacy.cm_items");
        problem.ShouldContain("discharge-summary");
        (await ConsentsAsync(patient)).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_artefact_that_starts_later_is_the_patients_consent_from_then_and_a_refusal_meanwhile_ends_it()
    {
        var (patient, principal) = await RegisterPatientAsync();
        var (code, secret) = await RegisterSimulatorAsync();
        var later = "art-" + Letters(10);
        var refusedFirst = "art-" + Letters(10);
        var nextWeek = DateTimeOffset.UtcNow.AddDays(7);

        using (var answer = await SendEventAsync(code, secret, Granted(later, principal, ["lab-results", "vital-signs"], nextWeek)))
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await answer.Content.ReadAsStringAsync(Ct)).ShouldContain("in force from");
        }

        (await ConsentsAsync(patient)).ShouldBeEmpty("nothing is shared before the artefact's validity begins");
        var artefact = (await ArtefactsAsync(patient)).Single(a => a.ArtefactId == later);
        (artefact.Status, artefact.IsInForce(DateTimeOffset.UtcNow), artefact.ConsentRecordId).ShouldBe((ConsentArtefactStatus.Active, false, (Guid?)null));

        // Its week comes: the next round records it, as given when it arrived, sharing what it names.
        await StartAsync(later);
        var consent = (await ConsentsAsync(patient)).ShouldHaveSingleItem();
        (consent.Granted, consent.RevokedAt, consent.CapturedAt).ShouldBe((true, (DateTimeOffset?)null, artefact.ReceivedAt));
        consent.ShareKinds.ShouldBe([SharedRecordKind.LabResults, SharedRecordKind.VitalSigns]);
        (await ArtefactsAsync(patient)).Single(a => a.ArtefactId == later).ConsentRecordId.ShouldBe(consent.Id);

        // Another artefact for next week, then the patient refuses record sharing at the desk: their later word ends it.
        using (var second = await SendEventAsync(code, secret, Granted(refusedFirst, principal, ["allergies"], nextWeek)))
        {
            second.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var desk = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        await desk.PostAsync($"/api/v1/patients/{patient}/consents",
            new CaptureConsentRequest(ConsentType.DataSharing, null, false, null, null, null, null, "Does not want records shared"));
        await StartAsync(refusedFirst);
        var ended = (await ArtefactsAsync(patient)).Single(a => a.ArtefactId == refusedFirst);
        (ended.Status, ended.WithdrawnVia, ended.ConsentRecordId).ShouldBe((ConsentArtefactStatus.Withdrawn, (ConsentWithdrawalSource?)ConsentWithdrawalSource.Staff, (Guid?)null));
        ended.WithdrawalSentAt.ShouldNotBeNull("the consent manager (here the simulator) is told");
        (await ConsentsAsync(patient)).ShouldNotContain(c => c.Granted && c.RevokedAt == null && c.ShareKinds.Contains(SharedRecordKind.Allergies));
    }

    /// <summary>The artefact's validity begins (it is moved to a minute ago) and the quarter-hourly round runs.</summary>
    private async Task StartAsync(string artefactId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await db.Set<ConsentArtefact>().Where(a => a.ArtefactId == artefactId)
            .ExecuteUpdateAsync(a => a.SetProperty(x => x.ValidFrom, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct);
        await scope.ServiceProvider.GetRequiredService<ConsentManagerService>().SweepAsync(Ct);
    }

    private async Task<List<PatientConsent>> ConsentsAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PatientConsent>().AsNoTracking()
            .Where(c => c.PatientId == patientId && c.Type == ConsentType.DataSharing && c.Granted).ToListAsync(Ct);
    }

    private async Task<List<ConsentArtefact>> ArtefactsAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<ConsentArtefact>().AsNoTracking()
            .Where(a => a.PatientId == patientId).ToListAsync(Ct);
    }

    /// <summary>An allergy and today's vital signs, as the clinical screens record them.</summary>
    private async Task<(Guid Allergy, Guid Vitals)> RecordsAsync(Guid patientId)
    {
        var facilityId = (await (await server.SignInAsync(HospitalServer.Users.HospitalAdmin)).GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId;
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var now = DateTimeOffset.UtcNow;
        var allergy = new Allergy { PatientId = patientId, Allergen = "Sulfa drugs", Type = AllergyType.Drug, Severity = AllergySeverity.Moderate, RecordedAt = now.AddDays(-1) };
        var vitals = new VitalSigns { PatientId = patientId, FacilityId = facilityId, RecordedAt = now.AddHours(-1), Pulse = 88, SystolicBp = 132, DiastolicBp = 84 };
        db.AddRange(allergy, vitals);
        await db.SaveChangesAsync(Ct);
        return (allergy.Id, vitals.Id);
    }

    private async Task<(Guid Patient, Principal Principal)> RegisterPatientAsync()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var registration = AbdmExportTests.Registration(AbdmExportTests.NewAbha(), null);
        var created = await TestPatients.RegisterAsync(frontOffice, registration);
        return (created.Id, new Principal(created.Uhid, registration.Phone!));
    }

    /// <summary>Who an artefact is about: the UHID and the mobile number registered with it.</summary>
    private sealed record Principal(string Uhid, string Mobile);

    private async Task<(string Code, string Secret)> RegisterSimulatorAsync()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var code = "sim-" + Letters(6);
        var created = await admin.PostAsync<ConsentManagerCreated>("/api/v1/privacy/consent-managers",
            new SaveConsentManagerRequest(code, "Consent manager simulator", "DPB-CM-" + Random.Shared.Next(1000, 9999).ToString(CultureInfo.InvariantCulture), null, IsSimulator: true));
        return (created.Code, created.Secret);
    }

    private static string Granted(string artefactId, Principal principal, string[] items, DateTimeOffset validFrom) =>
        JsonSerializer.Serialize(new
        {
            eventId = Guid.NewGuid().ToString("N"),
            kind = ConsentManagerProtocol.Granted,
            artefact = new
            {
                id = artefactId,
                principal = new { uhid = principal.Uhid, mobile = principal.Mobile },
                purpose = nameof(ConsentType.DataSharing),
                dataItems = items,
                validFrom,
                validUntil = validFrom.AddDays(90),
                givenByGuardian = false,
            },
        });

    /// <summary>A consent manager's call, signed as the protocol says, on the patient portal's address (ListenerPaths).</summary>
    private async Task<HttpResponseMessage> SendEventAsync(string code, string secret, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/consent-managers/{code}/events")
        {
            Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } },
        };
        request.Headers.Add(ConsentManagerProtocol.TimestampHeader, timestamp);
        request.Headers.Add(ConsentManagerProtocol.SignatureHeader, ConsentManagerProtocol.Sign(secret, timestamp, body));
        return await server.AnonymousOnPortal(ownAddress: true).Http.SendAsync(request, Ct);
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
