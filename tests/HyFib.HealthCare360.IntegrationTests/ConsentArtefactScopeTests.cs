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
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A consent manager's artefact for record sharing (DPDP Rules 2025, rule 4) shares what it names, for the patient's care,
/// from when it says (review IV-1): an artefact for allergies lets another provider treating the patient read their
/// allergies through the FHIR API, and not their vital signs, nor anyone read them for research; items are read in the
/// words consent managers use (singular, FHIR and ABDM types); an item that names no kind of record is refused, never read
/// as the whole record, with what to name instead where there is something; an artefact that starts next week is the
/// patient's consent from next week, not before, unless the patient refuses or withdraws record sharing at the desk
/// meanwhile, which ends it and tells the consent manager; and a consent recorded from an artefact before all this shares,
/// from the next round, only what it names.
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
        consent.SharePurposes.ShouldBe(ConsentManagerService.CarePurposes);
        consent.ShareUntil.ShouldNotBeNull();

        (await ScopedRecordSharingTests.FhirAsync(partner, $"AllergyIntolerance/{allergy}", "TREAT")).Status.ShouldBe(200);
        ScopedRecordSharingTests.Matches((await ScopedRecordSharingTests.FhirAsync(partner, $"AllergyIntolerance?patient={patient}", "TREAT")).Body)
            .ShouldBe([allergy.ToString("D")]);
        ScopedRecordSharingTests.Matches((await ScopedRecordSharingTests.FhirAsync(partner, $"Observation?patient={patient}", "TREAT")).Body)
            .ShouldNotContain(id => id.Contains(vitals.ToString("D"), StringComparison.Ordinal), "the patient agreed to share allergies, not vital signs");

        // For the patient's care: not for research, which an artefact cannot name.
        (await ScopedRecordSharingTests.FhirAsync(partner, $"AllergyIntolerance/{allergy}", "HRESCH")).Refusal
            .ShouldBe((403, "consent-required"), "the patient agreed to share for their care, not for research");
    }

    [Fact]
    public async Task Items_are_read_in_the_words_consent_managers_use()
    {
        var (patient, principal) = await RegisterPatientAsync();
        var (code, secret) = await RegisterSimulatorAsync();

        // An ABDM health-information type that is two kinds, a kind in the singular, and a FHIR resource type.
        using var answer = await SendEventAsync(code, secret, Granted("art-" + Letters(10), principal, ["DiagnosticReport", "allergy", "Immunization"], DateTimeOffset.UtcNow.AddMinutes(-1)));

        answer.StatusCode.ShouldBe(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync(Ct));
        (await ConsentsAsync(patient)).ShouldHaveSingleItem().ShareKinds
            .ShouldBe([SharedRecordKind.Allergies, SharedRecordKind.LabResults, SharedRecordKind.ScansAndHeartTests, SharedRecordKind.Immunisations]);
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
        problem.ShouldContain("name documents", Case.Sensitive, "the consent manager is told what to send instead");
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

    [Fact]
    public async Task A_withdrawal_at_the_desk_after_an_artefact_arrived_ends_it_before_it_begins()
    {
        var (code, secret) = await RegisterSimulatorAsync();
        var desk = await server.SignInAsync(HospitalServer.Users.FrontOffice);

        // The patient agreed at the desk to share their lab results. An artefact for next week arrives; then the patient
        // withdraws record sharing at the desk, which withdraws every grant of it: the artefact would have been one.
        var (patient, principal) = await RegisterPatientAsync();
        var deskConsent = await DeskConsentAsync(patient);
        var later = "art-" + Letters(10);
        using (var answer = await SendEventAsync(code, secret, Granted(later, principal, ["allergies"], DateTimeOffset.UtcNow.AddDays(7))))
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await WithdrawAtDeskAsync(desk, deskConsent);
        await StartAsync(later);
        var ended = (await ArtefactsAsync(patient)).Single(a => a.ArtefactId == later);
        (ended.Status, ended.WithdrawnVia, ended.ConsentRecordId).ShouldBe((ConsentArtefactStatus.Withdrawn, (ConsentWithdrawalSource?)ConsentWithdrawalSource.Staff, (Guid?)null));
        ended.WithdrawalSentAt.ShouldNotBeNull("the consent manager (here the simulator) is told");
        (await ConsentsAsync(patient)).ShouldAllBe(c => c.RevokedAt != null, "nothing is shared");

        // The same when what the desk withdraws is another artefact's consent, in force: withdrawing a standing permission
        // on the consents screen withdraws every grant of it, the one next week's artefact would have made too.
        var (second, secondPrincipal) = await RegisterPatientAsync();
        var (now, nextWeek) = ("art-" + Letters(10), "art-" + Letters(10));
        using (var inForce = await SendEventAsync(code, secret, Granted(now, secondPrincipal, ["vital-signs"], DateTimeOffset.UtcNow.AddMinutes(-1))))
        {
            inForce.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using (var starting = await SendEventAsync(code, secret, Granted(nextWeek, secondPrincipal, ["allergies"], DateTimeOffset.UtcNow.AddDays(7))))
        {
            starting.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await WithdrawAtDeskAsync(desk, (await ConsentsAsync(second)).ShouldHaveSingleItem().Id);
        await StartAsync(nextWeek);
        var artefacts = await ArtefactsAsync(second);
        artefacts.ShouldAllBe(a => a.Status == ConsentArtefactStatus.Withdrawn && a.WithdrawnVia == ConsentWithdrawalSource.Staff);
        artefacts.Single(a => a.ArtefactId == nextWeek).ConsentRecordId.ShouldBeNull("it never became the patient's consent");
        (await ConsentsAsync(second)).ShouldAllBe(c => c.RevokedAt != null);
    }

    [Fact]
    public async Task A_consent_recorded_from_an_artefact_before_scoping_shares_from_the_next_round_only_what_it_names()
    {
        var (patient, _) = await RegisterPatientAsync();
        var (code, _) = await RegisterSimulatorAsync();
        var (named, partly, unnamed) = ("art-" + Letters(10), "art-" + Letters(10), "art-" + Letters(10));

        // As recorded before: the whole record, for any purpose.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var managerId = await db.Set<ConsentManager>().Where(m => m.Code == code).Select(m => m.Id).SingleAsync(Ct);
            var received = DateTimeOffset.UtcNow.AddDays(-3);
            foreach (var (artefactId, items) in new[]
                     {
                         (named, new List<string> { "lab-reports" }),
                         (partly, new List<string> { "lab-reports", "discharge-summary" }),
                         (unnamed, new List<string> { "discharge-summary" }),
                     })
            {
                var consent = new PatientConsent
                {
                    PatientId = patient,
                    Type = ConsentType.DataSharing,
                    ConsentVersion = "cm:" + code,
                    Granted = true,
                    CapturedAt = received,
                    ShareUntil = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(60)),
                };
                db.AddRange(consent, new ConsentArtefact
                {
                    ConsentManagerId = managerId,
                    ArtefactId = artefactId,
                    PatientId = patient,
                    Purpose = ConsentType.DataSharing,
                    DataItems = items,
                    ValidFrom = received,
                    ValidUntil = DateTimeOffset.UtcNow.AddDays(60),
                    Status = ConsentArtefactStatus.Active,
                    ReceivedAt = received,
                    ConsentRecordId = consent.Id,
                });
            }

            await db.SaveChangesAsync(Ct);
        }

        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ConsentManagerService>().SweepAsync(Ct);
        }

        var artefacts = await ArtefactsAsync(patient);
        var consents = await ConsentsAsync(patient);
        var scoped = consents.Single(c => c.Id == artefacts.Single(a => a.ArtefactId == named).ConsentRecordId);
        scoped.RevokedAt.ShouldBeNull();
        scoped.ShareKinds.ShouldBe([SharedRecordKind.LabResults]);
        scoped.SharePurposes.ShouldBe(ConsentManagerService.CarePurposes);

        // One with an item that names no kind still shares what the others name; the item dropped is in the audit.
        var narrowed = artefacts.Single(a => a.ArtefactId == partly);
        narrowed.Status.ShouldBe(ConsentArtefactStatus.Active);
        var kept = consents.Single(c => c.Id == narrowed.ConsentRecordId);
        kept.RevokedAt.ShouldBeNull();
        kept.ShareKinds.ShouldBe([SharedRecordKind.LabResults]);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var entityId = narrowed.Id.ToString();
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
                    .SingleAsync(e => e.Action == "privacy.cm_consent_scoped" && e.EntityId == entityId, Ct))
                .Summary.ShouldNotBeNull().ShouldContain("dropped, naming no records the hospital shares: discharge-summary");
        }

        // One none of whose items names a kind is ended by the hospital, not as the patient's withdrawal, rather than read
        // as the whole record, and the consent manager told.
        var ended = artefacts.Single(a => a.ArtefactId == unnamed);
        (ended.Status, ended.WithdrawnVia).ShouldBe((ConsentArtefactStatus.Withdrawn, (ConsentWithdrawalSource?)ConsentWithdrawalSource.Hospital));
        ended.WithdrawalSentAt.ShouldNotBeNull();
        consents.Single(c => c.Id == ended.ConsentRecordId).RevokedReason.ShouldNotBeNull().ShouldStartWith("Ended by the hospital, not withdrawn by the patient");
    }

    /// <summary>A record-sharing consent given at the desk a month ago, for the patient's lab results.</summary>
    private async Task<Guid> DeskConsentAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var consent = new PatientConsent
        {
            PatientId = patientId,
            Type = ConsentType.DataSharing,
            Granted = true,
            CapturedAt = DateTimeOffset.UtcNow.AddDays(-30),
            ShareKinds = [SharedRecordKind.LabResults],
            Notes = "Agreed at the desk to share lab results",
        };
        db.Add(consent);
        await db.SaveChangesAsync(Ct);
        return consent.Id;
    }

    /// <summary>The desk withdraws a consent on the patient's consents screen.</summary>
    private static async Task WithdrawAtDeskAsync(ApiClient desk, Guid consentId)
    {
        using var withdrawn = await desk.SendRawAsync(HttpMethod.Post, $"/api/v1/patients/consents/{consentId}/revoke",
            new RevokeConsentRequest("No longer wants records shared"));
        withdrawn.StatusCode.ShouldBe(HttpStatusCode.NoContent, await withdrawn.Content.ReadAsStringAsync(Ct));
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
