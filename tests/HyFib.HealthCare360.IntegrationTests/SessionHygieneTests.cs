using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Realtime;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Sessions on shared ward computers and family phones (review T5), over the real API: a page that has just opened is no
/// sign of its session's user at the screen (W-1); refreshes of one token at once leave one chain of tokens, not two
/// (ID-8); a live connection to the events hub ends with its session (ID-5); and a portal account follows the patient its
/// mobile number finds now (ID-6). Each test signs in a session of its own, so the accounts' cached sessions stay.
/// </summary>
public sealed class SessionHygieneTests(HospitalServer server)
{
    private const HttpStatusCode Locked = (HttpStatusCode)423;

    // Any signed-in user may read it, with no permission needed: the lock is the server's, not only the token's.
    private const string AnyPage = "/api/v1/settings/public";

    /// <summary>What a page that has just opened reports of use (AuthService.NoUseReported), as the apps send it.</summary>
    private const string NoUse = "none";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_page_opened_after_the_idle_lock_time_brings_its_session_back_locked()
    {
        var (client, cookie) = await server.SignInNewSessionAsync(HospitalServer.Users.Pharmacist);
        await IdleAsync(client, TimeSpan.FromMinutes(15));

        // Its user signed out while the server could not be reached, and the next person reloads the page, which has seen
        // no use: it says so, rather than counting its own opening as use.
        using var restored = await RefreshAsync(cookie, NoUse);

        restored.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await restored.Content.ReadFromJsonAsync<AuthResult>(ApiClient.Json, Ct))!.Restriction.ShouldBe(AuthService.RestrictionLocked);
        (await StatusOfAsync(client)).ShouldBe(Locked);
    }

    [Fact]
    public async Task A_page_opened_after_the_idle_limit_does_not_bring_its_session_back()
    {
        var (client, cookie) = await server.SignInNewSessionAsync(HospitalServer.Users.Lab);
        await IdleAsync(client, TimeSpan.FromMinutes(121));

        using var restored = await RefreshAsync(cookie, NoUse);

        restored.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await RevokedReasonAsync(client)).ShouldBe("idle_timeout");
    }

    [Fact]
    public async Task A_page_reloaded_soon_after_its_last_use_keeps_the_session_unlocked()
    {
        var (client, cookie) = await server.SignInNewSessionAsync(HospitalServer.Users.Pharmacist);
        await IdleAsync(client, TimeSpan.FromMinutes(3));

        using var restored = await RefreshAsync(cookie, NoUse);

        (await restored.Content.ReadFromJsonAsync<AuthResult>(ApiClient.Json, Ct))!.Restriction.ShouldBeNull();
        (await StatusOfAsync(client)).ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Refreshes_presenting_one_token_at_once_leave_one_token_to_carry_on_with()
    {
        var cookie = await server.SignInForRefreshCookieAsync(HospitalServer.Users.Nurse);
        var hash = SecretTokens.Hash(cookie[(cookie.IndexOf('=', StringComparison.Ordinal) + 1)..]);
        var sessionId = await SessionOfTokenAsync(hash);

        // The token's row is held, as a slow first refresh would hold it at its save, so that both refreshes are under way
        // before either has saved: each would otherwise find the token unused and start a chain of tokens of its own.
        await using var holder = new NpgsqlConnection(server.DatabaseConnectionString);
        await holder.OpenAsync(Ct);
        await using var hold = await holder.BeginTransactionAsync(Ct);
        await using (var lockToken = new NpgsqlCommand("SELECT 1 FROM identity.refresh_tokens WHERE token_hash = @hash FOR UPDATE", holder, hold))
        {
            lockToken.Parameters.AddWithValue("hash", hash);
            await lockToken.ExecuteNonQueryAsync(Ct);
        }

        var first = server.RefreshAsync(cookie, idleSeconds: 5);
        var second = server.RefreshAsync(cookie, idleSeconds: 5);
        await WaitingOnLocksAsync(holder, 2);
        await hold.RollbackAsync(Ct);
        using var firstAnswer = await first;
        using var secondAnswer = await second;

        // The second is answered as a retry of the first, whose replacement it retires: one token goes on, and a copy of
        // the other, presented later, is caught as reuse.
        firstAnswer.StatusCode.ShouldBe(HttpStatusCode.OK);
        secondAnswer.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await LiveTokensAsync(sessionId)).ShouldBe(1);
    }

    [Fact]
    public async Task A_live_connection_of_a_session_signed_out_follows_nothing_more()
    {
        var (client, _) = await server.SignInNewSessionAsync(HospitalServer.Users.Pharmacist);
        var facilityId = (await client.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        await using var hub = await WebSocketHub.ConnectAsync(server, client, "/hubs/events");
        (await hub.InvokeAsync(nameof(EventsHub.Subscribe), Topics.Facility(facilityId))).Succeeded.ShouldBeTrue();

        await client.PostAsync("/api/v1/auth/logout");

        (await hub.InvokeAsync(nameof(EventsHub.Subscribe), Topics.Facility(facilityId))).Succeeded.ShouldBeFalse();
        (await hub.ClosesWithinAsync(TimeSpan.FromSeconds(10))).ShouldBeTrue("The hub should close the connection of a session that has ended.");
    }

    [Fact]
    public async Task A_live_connection_closes_by_itself_once_its_session_is_signed_out()
    {
        var (client, _) = await server.SignInNewSessionAsync(HospitalServer.Users.Pharmacist);
        await using var hub = await WebSocketHub.ConnectAsync(server, client, "/hubs/events");

        await client.PostAsync("/api/v1/auth/logout");

        (await hub.ClosesWithinAsync(EventsHub.SessionCheckInterval * 3)).ShouldBeTrue("The connection should close once its session has ended.");
    }

    [Fact]
    public async Task A_live_connection_of_a_locked_session_follows_nothing_more()
    {
        var (client, _) = await server.SignInNewSessionAsync(HospitalServer.Users.Pharmacist);
        var facilityId = (await client.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        await using var hub = await WebSocketHub.ConnectAsync(server, client, "/hubs/events");

        await client.PostAsync("/api/v1/auth/lock");

        (await hub.InvokeAsync(nameof(EventsHub.Subscribe), Topics.Facility(facilityId))).Succeeded.ShouldBeFalse();
        (await hub.ClosesWithinAsync(TimeSpan.FromSeconds(10))).ShouldBeTrue("The hub should close the connection of a locked session.");
    }

    [Fact]
    public async Task A_portal_account_stops_following_a_patient_whose_number_moved_away()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var phone = "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => (char)('0' + Random.Shared.Next(10))));
        var mother = await RegisterAsync(frontOffice, "Kamala", phone, new DateOnly(1952, 4, 2));
        var son = await RegisterAsync(frontOffice, "Arun", phone, new DateOnly(1981, 9, 14));
        var (portal, cookie) = await server.SignInToPortalWithCookieAsync(phone);
        PatientClaimOf(portal.Http.DefaultRequestHeaders.Authorization!.Parameter!).ShouldBe(mother.Id);

        // The portal's token, on the staff app's address where the events hub answers.
        var onStaffAddress = new ApiClient(new HttpClient(server.CreateHandler()) { BaseAddress = new Uri("http://localhost/") });
        onStaffAddress.Http.DefaultRequestHeaders.Authorization = portal.Http.DefaultRequestHeaders.Authorization;
        await using var hub = await LongPollingHub.ConnectAsync(onStaffAddress, "/hubs/events");
        (await hub.InvokeAsync(nameof(EventsHub.Subscribe), Topics.Patient(mother.Id))).ShouldBeNull();

        // The mother's record moves to a number of her own; her son's stays on the family's.
        await MoveNumberAsync(mother.Id, "8" + phone[1..]);

        // Her record is no longer the account's to follow, with the token it holds...
        (await hub.InvokeAsync(nameof(EventsHub.Subscribe), Topics.Patient(mother.Id))).ShouldNotBeNull();

        // ...nor with the next one: the account now names the patient its number finds, her son.
        using var refreshed = await RefreshPortalAsync(cookie);
        refreshed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var result = (await refreshed.Content.ReadFromJsonAsync<AuthResult>(ApiClient.Json, Ct))!;
        PatientClaimOf(result.AccessToken.ShouldNotBeNull()).ShouldBe(son.Id);
        result.User!.PatientId.ShouldBe(son.Id);
    }

    /// <summary>A refresh as the app sends it, with <paramref name="idle"/> as its report of when the app was last used.</summary>
    private async Task<HttpResponseMessage> RefreshAsync(string refreshCookie, string idle)
    {
        using var http = new HttpClient(server.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        request.Headers.Add("Cookie", refreshCookie);
        request.Headers.Add(AuthService.IdleHeader, idle);
        return await http.SendAsync(request, Ct);
    }

    /// <summary>A refresh of a portal session on the portal's address, as the portal sends it.</summary>
    private async Task<HttpResponseMessage> RefreshPortalAsync(string refreshCookie)
    {
        var http = server.AnonymousOnPortal(ownAddress: true).Http;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        request.Headers.Add("Cookie", refreshCookie);
        request.Headers.Add(AuthService.IdleHeader, "5");
        return await http.SendAsync(request, Ct);
    }

    private static async Task<HttpStatusCode> StatusOfAsync(ApiClient client)
    {
        using var response = await client.SendRawAsync(HttpMethod.Get, AnyPage);
        return response.StatusCode;
    }

    private static Guid SessionIdOf(ApiClient client) =>
        Guid.Parse(ClaimOf(client.Http.DefaultRequestHeaders.Authorization?.Parameter ?? throw new InvalidOperationException("The client has no token."), "sid"));

    private static Guid PatientClaimOf(string accessToken) => Guid.Parse(ClaimOf(accessToken, HcClaims.Patient));

    private static string ClaimOf(string accessToken, string claim)
    {
        using var payload = JsonDocument.Parse(Base64UrlEncoder.Decode(accessToken.Split('.')[1]));
        return payload.RootElement.GetProperty(claim).GetString()!;
    }

    /// <summary>As if nobody had used the client's session for <paramref name="idle"/>.</summary>
    private async Task IdleAsync(ApiClient client, TimeSpan idle)
    {
        var id = SessionIdOf(client);
        var at = DateTimeOffset.UtcNow - idle;
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserSession>()
            .Where(s => s.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastActiveAt, at), Ct);
    }

    private async Task<string?> RevokedReasonAsync(ApiClient client)
    {
        var id = SessionIdOf(client);
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserSession>()
            .Where(s => s.Id == id)
            .Select(s => s.RevokedReason)
            .SingleAsync(Ct);
    }

    private async Task<Guid> SessionOfTokenAsync(string tokenHash)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<RefreshToken>()
            .Where(t => t.TokenHash == tokenHash)
            .Select(t => t.SessionId)
            .SingleAsync(Ct);
    }

    /// <summary>The session's refresh tokens that can still be presented: neither used nor retired.</summary>
    private async Task<int> LiveTokensAsync(Guid sessionId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<RefreshToken>()
            .CountAsync(t => t.SessionId == sessionId && t.UsedAt == null && t.RetiredAt == null, Ct);
    }

    /// <summary>Waits until <paramref name="count"/> of the database's other connections wait for a lock.</summary>
    private static async Task WaitingOnLocksAsync(NpgsqlConnection connection, int count)
    {
        for (var tries = 0; tries < 200; tries++)
        {
            await using var waiting = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND pid <> pg_backend_pid()",
                connection);
            if ((long)(await waiting.ExecuteScalarAsync(Ct))! >= count)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);
        }

        throw new InvalidOperationException($"{count} requests should be waiting for the held token.");
    }

    private async Task MoveNumberAsync(Guid patientId, string mobile)
    {
        var number = Phone.Normalize(mobile) ?? mobile;
        var now = DateTimeOffset.UtcNow;
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>()
            .Where(p => p.Id == patientId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Phone, number).SetProperty(p => p.PhoneVerifiedNumber, number).SetProperty(p => p.PhoneVerifiedAt, now), Ct);
    }

    private static Task<PatientCreated> RegisterAsync(ApiClient frontOffice, string firstName, string phone, DateOnly born) =>
        TestPatients.RegisterAsync(frontOffice, new RegisterPatientRequest(
            Title: null, FirstName: firstName, MiddleName: null, LastName: "Hygiene" + Letters(8), Gender: Gender.Female,
            DateOfBirth: born, AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: true, NotDuplicateReason: TestPatients.NotDuplicateReason));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
