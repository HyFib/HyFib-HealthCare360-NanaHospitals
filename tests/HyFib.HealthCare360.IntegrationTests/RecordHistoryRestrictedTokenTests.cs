using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A record's history is read as the record's own endpoints decide (review of 2 December 2026, ID-7): a session whose
/// token is restricted to the step it must take first, a new password or two-step verification set up, uses none of its
/// permissions. The history read the account's roles from the database instead, so a temporary password, before it was
/// changed, read every patient's history the account's roles allowed.
/// </summary>
public sealed class RecordHistoryRestrictedTokenTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_session_that_must_first_change_its_password_reads_no_records_history()
    {
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var hospitalAdmin = await server.SignInAsync(Users.HospitalAdmin);
        var frontOfficeRole = (await hospitalAdmin.GetAsync<List<RoleListItem>>("/api/v1/admin/roles")).Single(r => r.Name == "FrontOffice").Id;
        var facilityId = (await hospitalAdmin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var name = "it-history-" + Guid.NewGuid().ToString("N")[..8];
        var temporary = "It-first-" + Guid.NewGuid().ToString("N");
        await server.CreateUserAsync(hospitalAdmin, new CreateUserRequest(
            name, "IT history reader", Email: null, Phone: null, [frontOfficeRole], [facilityId], facilityId, PractitionerId: null, temporary));

        using var signIn = await server.Anonymous(ownAddress: true).Http.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest(name, temporary, DeviceId: server.Desktop.Id, DeviceSecret: server.Desktop.Secret), ApiClient.Json, Ct);
        var restricted = await ApiClient.ReadAsync<AuthResult>(signIn, HttpMethod.Post, "/api/v1/auth/login");
        restricted.Restriction.ShouldBe(AuthService.RestrictionPasswordChange);

        var client = server.Anonymous(ownAddress: true);
        client.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", restricted.AccessToken.ShouldNotBeNull());
        using var history = await client.SendRawAsync(HttpMethod.Get, $"/api/v1/history/Patient/{patient.Id}");
        history.StatusCode.ShouldBe(HttpStatusCode.Forbidden, "the token may only change the password");
        (await history.Content.ReadAsStringAsync(Ct)).ShouldContain("history.not_permitted");

        // The front desk's own session reads it.
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        using var allowed = await frontOffice.SendRawAsync(HttpMethod.Get, $"/api/v1/history/Patient/{patient.Id}");
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
