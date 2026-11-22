using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// FO-01 over the real API: the "not a duplicate" confirmation, and two desks at once. Confirming that a likely duplicate
/// is somebody else takes a reason of at least 10 characters, which the audit trail keeps as a warning naming the records
/// shown, and names the records the desk was shown; without either nobody is registered. Two desks registering the same new person at the same moment take turns on a
/// lock of the person's identity, however each typed the details: one record is made, and the other desk is shown it as a
/// likely duplicate.
/// </summary>
public sealed class DuplicateRegistrationConfirmationTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Confirming_a_likely_duplicate_is_somebody_else_takes_a_reason_which_the_audit_trail_keeps_with_the_records_shown()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var person = Registration(TestPatients.FirstName("Selvi"), NewDateOfBirth(), NewMobile());
        var existing = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", person);

        // Shown the match, the desk says it is somebody else without saying why: refused, and nobody is registered.
        foreach (var reason in new[] { null, "twins" })
        {
            using var refused = await frontOffice.SendRawAsync(HttpMethod.Post, "/api/v1/patients",
                person with { ConfirmedNotDuplicate = true, NotDuplicateReason = reason, NotDuplicateOf = [existing.Id] });
            var body = await refused.Content.ReadAsStringAsync(Ct);
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
            JsonDocument.Parse(body).RootElement.GetProperty("errors").TryGetProperty("notDuplicateReason", out _).ShouldBeTrue(body);
        }

        (await RegisteredWithAsync(frontOffice, person.Phone!)).ShouldHaveSingleItem().Id.ShouldBe(existing.Id);

        // With a reason it goes ahead, and the audit trail keeps it as a warning, with the record the desk was shown.
        const string Reason = "Her twin sister, born the same day, on the family's one phone";
        var confirmed = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients",
            person with { ConfirmedNotDuplicate = true, NotDuplicateReason = Reason, NotDuplicateOf = [existing.Id] });

        var entry = await AuditAsync(confirmed.Id);
        (entry.Severity, entry.PatientId, entry.EntityId).ShouldBe((AuditSeverity.Warning, (Guid?)confirmed.Id, confirmed.Id.ToString()));
        entry.Summary.ShouldNotBeNull().ShouldContain(existing.Uhid);
        entry.Summary.ShouldContain(Reason);
        entry.Details.ShouldNotBeNull().ShouldContain(existing.Id.ToString());
    }

    /// <summary>
    /// A client that confirms "not a duplicate" with a reason but names no records it was shown, as a script or an old client
    /// would: the likely duplicates are shown (409, with the records), and nobody is registered until it confirms against them.
    /// </summary>
    [Fact]
    public async Task A_confirmation_that_names_no_records_shown_is_answered_with_the_records_and_registers_nobody()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var person = Registration(TestPatients.FirstName("Kannagi"), NewDateOfBirth(), NewMobile());
        var existing = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", person);

        foreach (var shown in new[] { null, new List<Guid>() })
        {
            using var refused = await frontOffice.SendRawAsync(HttpMethod.Post, "/api/v1/patients",
                person with { ConfirmedNotDuplicate = true, NotDuplicateReason = "Her twin sister, on the family's one phone", NotDuplicateOf = shown });
            refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync(Ct));
            var problem = (await refused.Content.ReadFromJsonAsync<Problem>(ApiClient.Json, Ct)).ShouldNotBeNull();
            problem.Code.ShouldBe("patient.possible_duplicate");
            problem.Data.ShouldNotBeNull().ShouldContain(c => c.Id == existing.Id);
        }

        (await RegisteredWithAsync(frontOffice, person.Phone!)).ShouldHaveSingleItem().Id.ShouldBe(existing.Id);
    }

    [Fact]
    public async Task Two_desks_registering_the_same_person_at_the_same_moment_make_one_record_and_show_it_to_the_other()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var nurse = await server.SignInAsync(Users.Nurse);
        var person = Registration(TestPatients.FirstName("Vasuki"), NewDateOfBirth(), NewMobile());

        // The same person typed two ways: the name in capitals at one desk, the number with its country code at the other.
        var answers = await Task.WhenAll(
            frontOffice.SendRawAsync(HttpMethod.Post, "/api/v1/patients", person with { FirstName = person.FirstName.ToUpperInvariant() }),
            nurse.SendRawAsync(HttpMethod.Post, "/api/v1/patients", person with { Phone = $"+91 {person.Phone![..5]} {person.Phone[5..]}" }));
        try
        {
            answers.Select(a => a.StatusCode).ShouldBe([HttpStatusCode.Created, HttpStatusCode.Conflict], ignoreOrder: true,
                string.Join(" | ", await Task.WhenAll(answers.Select(a => a.Content.ReadAsStringAsync(Ct)))));
            var created = (await answers.Single(a => a.StatusCode == HttpStatusCode.Created).Content.ReadFromJsonAsync<PatientCreated>(ApiClient.Json, Ct))
                .ShouldNotBeNull();
            var problem = (await answers.Single(a => a.StatusCode == HttpStatusCode.Conflict).Content.ReadFromJsonAsync<Problem>(ApiClient.Json, Ct))
                .ShouldNotBeNull();
            problem.Code.ShouldBe("patient.possible_duplicate");
            problem.Data.ShouldNotBeNull().ShouldContain(c => c.Id == created.Id, "the second desk is shown the record the first made");
            (await RegisteredWithAsync(frontOffice, person.Phone)).ShouldHaveSingleItem().Id.ShouldBe(created.Id);
        }
        finally
        {
            foreach (var answer in answers)
            {
                answer.Dispose();
            }
        }
    }

    private async Task<AuditEvent> AuditAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .SingleAsync(a => a.Action == PatientRegistrationService.NotDuplicateAction && a.EntityId == patientId.ToString(), Ct);
    }

    private static RegisterPatientRequest Registration(string firstName, DateOnly dateOfBirth, string phone) => new(
        Title: null, FirstName: firstName, MiddleName: null, LastName: "Confirm" + Letters(8), Gender: Gender.Female,
        DateOfBirth: dateOfBirth, AgeYears: null, AgeMonths: null, Phone: phone, AlternatePhone: null, Email: null, Address: null,
        BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null,
        EmergencyContactPhone: null, EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null,
        PreferredLanguage: null, Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null,
        IsVip: false, Notes: null, ConfirmedNotDuplicate: false);

    private static async Task<IReadOnlyList<PatientListItem>> RegisteredWithAsync(ApiClient client, string mobile) =>
        (await client.GetAsync<PagedResult<PatientListItem>>($"/api/v1/patients?search={mobile}")).Items;

    private static DateOnly NewDateOfBirth() => new DateOnly(1950, 1, 1).AddDays(Random.Shared.Next(15000));

    // A number of this test's own: nine random digits.
    private static string NewMobile() => "6" + Digits(9);

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    /// <summary>The problem details of a refusal, with the likely duplicates a 409 lists.</summary>
    private sealed record Problem(string Code, string Detail, List<DuplicateCandidate>? Data);
}
