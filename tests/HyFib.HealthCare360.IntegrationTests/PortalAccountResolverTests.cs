using System.Net;
using System.Net.Http.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A portal account belongs to the earliest registered record on its verified number. Two of a family's records registered
/// at the same moment (paper registrations from downtime keep the paper form's time) resolve to the same one on every
/// sign-in, the lower UHID, so the account's name and patient do not change between sign-ins.
/// </summary>
public sealed class PortalAccountResolverTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Two_records_registered_at_the_same_moment_on_one_number_resolve_to_the_same_one_every_time()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var mobile = "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => (char)('0' + Random.Shared.Next(10))));
        var mother = await RegisterAsync(frontOffice, "Lakshmi", Gender.Female, mobile);
        var son = await RegisterAsync(frontOffice, "Arjun", Gender.Male, mobile);

        // A mother and her son on one number (the desk confirms they are two people when the duplicate check holds the second),
        // both entered from the paper forms of a downtime: the same moment, and the number verified on both.
        var paperTime = DateTimeOffset.UtcNow.AddDays(-3);
        string phone;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var records = await db.Set<Patient>().Where(p => p.Id == mother.Id || p.Id == son.Id).ToListAsync(Ct);
            phone = records[0].Phone.ShouldNotBeNull();
            foreach (var record in records)
            {
                record.Phone.ShouldBe(phone);
                record.RegisteredAt = paperTime;
                record.PhoneVerifiedAt = paperTime;
                record.PhoneVerifiedNumber = record.Phone;
            }

            await db.SaveChangesAsync(Ct);
        }

        var first = string.CompareOrdinal(mother.Uhid, son.Uhid) < 0 ? mother.Id : son.Id;
        for (var signIn = 0; signIn < 5; signIn++)
        {
            await using var scope = server.Services.CreateAsyncScope();
            (await scope.ServiceProvider.GetRequiredService<IPortalAccountResolver>().ResolveAsync(phone, Ct)).ShouldNotBeNull().PatientId
                .ShouldBe(first, "the lower UHID of the two, on every sign-in");
        }
    }

    /// <summary>
    /// Registers a family member on <paramref name="mobile"/> as the desk does: a record the duplicate check holds (another of
    /// the family on the same number, or anyone else who looks alike in the shared test database) is confirmed as somebody
    /// else, against the records shown and with a reason.
    /// </summary>
    private static async Task<PatientCreated> RegisterAsync(ApiClient frontOffice, string firstName, Gender gender, string mobile)
    {
        var request = new RegisterPatientRequest(
            Title: null, FirstName: TestPatients.FirstName(firstName), MiddleName: null, LastName: "Portal" + string.Concat(Enumerable.Range(0, 8).Select(_ => (char)('a' + Random.Shared.Next(26)))), Gender: gender,
            DateOfBirth: new DateOnly(1960, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: mobile, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false);
        using var held = await frontOffice.SendRawAsync(HttpMethod.Post, "/api/v1/patients", request);
        if (held.StatusCode != HttpStatusCode.Conflict)
        {
            return await ApiClient.ReadAsync<PatientCreated>(held, HttpMethod.Post, "/api/v1/patients");
        }

        var shown = (await held.Content.ReadFromJsonAsync<Problem>(ApiClient.Json, Ct)).ShouldNotBeNull().Data.ShouldNotBeNull();
        return await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", request with
        {
            ConfirmedNotDuplicate = true,
            NotDuplicateReason = "Another of the family, on the family's one phone",
            NotDuplicateOf = [.. shown.Select(c => c.Id)],
        });
    }

    private sealed record Problem(string Code, List<DuplicateCandidate>? Data);
}
