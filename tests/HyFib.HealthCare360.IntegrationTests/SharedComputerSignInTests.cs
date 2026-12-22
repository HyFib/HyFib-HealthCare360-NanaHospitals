using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// One computer serves many seats (vCloudPoint zero clients, Remote Desktop terminals), so the server sees all the staff
/// at one address. A member of staff in each built-in role signs in there at the same moment, is themselves and nobody
/// else, and goes on working: tokens renewed together, screens locked and unlocked together. Guessing passwords from
/// that address is limited as before.
/// </summary>
public sealed class SharedComputerSignInTests(HospitalServer server)
{
    private const string Login = "/api/v1/auth/login";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private int FailuresAllowed => server.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<PlatformOptions>>().Value.RateLimits.SignIn.PermitLimit;

    [Fact]
    public async Task A_member_of_staff_in_every_role_works_at_one_computer_at_once_each_as_themselves()
    {
        var run = Guid.NewGuid().ToString("N")[..6];
        var staff = new List<(string UserName, string Role)>();
        foreach (var (role, _) in SystemRoles.All.Where(r => r.Name is not (SystemRoles.Patient or SystemRoles.SuperAdmin)))
        {
            var userName = $"it-seat-{run}-{role.ToLowerInvariant()}";
            await server.CreateStaffAccountAsync(userName, role);
            staff.Add((userName, role));
        }

        staff.Count.ShouldBeGreaterThan(20);
        staff.Add((HospitalServer.Users.Admin, SystemRoles.SuperAdmin));
        var computer = NewAddress();

        // The start of a shift: everybody at once.
        var seats = await Task.WhenAll(staff.Select(s => SignInAsync(computer, s.UserName, s.Role)));

        seats.Select(s => s.Cookie).Distinct(StringComparer.Ordinal).Count().ShouldBe(seats.Length, "each seat holds a session of its own");
        foreach (var seat in seats)
        {
            var me = await seat.Client.GetAsync<AuthUser>("/api/v1/auth/me");
            me.UserName.ShouldBe(seat.UserName);
            me.Roles.ShouldBe([seat.Role]);
            me.Permissions.ShouldNotBeEmpty($"a {seat.Role} has screens to open");
        }

        // Signed in together, their tokens run out together: every seat renews its own session, and only its own.
        var renewed = await Task.WhenAll(seats.Select(async seat =>
        {
            using var response = await RefreshAsync(computer, seat.Cookie);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, seat.UserName);
            return (seat.UserName, Result: await response.Content.ReadFromJsonAsync<AuthResult>(ApiClient.Json, Ct));
        }));
        renewed.ShouldAllBe(r => r.Result!.User!.UserName == r.UserName);

        // Everybody back from a break: each unlocks their own screen.
        var unlocked = await Task.WhenAll(seats.Select(async seat =>
        {
            using var locked = await seat.Client.SendRawAsync(HttpMethod.Post, "/api/v1/auth/lock");
            locked.StatusCode.ShouldBe(HttpStatusCode.NoContent, seat.UserName);
            return (seat.UserName, Result: await seat.Client.PostAsync<AuthResult>("/api/v1/auth/unlock", new UnlockRequest(null, server.Password)));
        }));
        unlocked.ShouldAllBe(u => u.Result.User!.UserName == u.UserName);
    }

    [Fact]
    public async Task Wrong_passwords_from_one_computer_are_limited_as_before_however_many_are_sent_at_once()
    {
        var computer = NewAddress();
        var attempts = await Task.WhenAll(Enumerable.Range(0, FailuresAllowed * 4).Select(async i =>
        {
            using var response = await server.AnonymousFrom(computer)
                .SendRawAsync(HttpMethod.Post, Login, new LoginRequest($"no-such-user-{i}", "not the password at all"));
            return response.StatusCode;
        }));

        attempts.Count(a => a == HttpStatusCode.Unauthorized).ShouldBe(FailuresAllowed);
        attempts.Count(a => a == HttpStatusCode.TooManyRequests).ShouldBe(attempts.Length - FailuresAllowed);

        // Then nobody signs in there until the window ends, with the right password either; elsewhere they do.
        using (var refused = await server.AnonymousFrom(computer).SendRawAsync(HttpMethod.Post, Login, new LoginRequest(HospitalServer.Users.Nurse, server.Password)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            refused.Headers.RetryAfter?.Delta.ShouldNotBeNull().ShouldBeInRange(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
        }

        using var elsewhere = await server.AnonymousFrom(NewAddress()).SendRawAsync(HttpMethod.Post, Login, new LoginRequest(HospitalServer.Users.Nurse, server.Password));
        elsewhere.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Signing_in_between_wrong_passwords_gives_no_more_of_them()
    {
        var computer = NewAddress();
        for (var i = 0; i < FailuresAllowed; i++)
        {
            using var right = await server.AnonymousFrom(computer).SendRawAsync(HttpMethod.Post, Login, new LoginRequest(HospitalServer.Users.Lab, server.Password));
            right.StatusCode.ShouldBe(HttpStatusCode.OK);
            using var wrong = await server.AnonymousFrom(computer).SendRawAsync(HttpMethod.Post, Login, new LoginRequest($"no-such-user-{i}", "not the password at all"));
            wrong.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using var over = await server.AnonymousFrom(computer).SendRawAsync(HttpMethod.Post, Login, new LoginRequest("no-such-user", "not the password at all"));
        over.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task One_persons_wrong_passwords_at_the_lock_screen_never_hold_up_a_colleagues()
    {
        var run = Guid.NewGuid().ToString("N")[..6];
        var (first, second) = ($"it-lock-a-{run}", $"it-lock-b-{run}");
        await server.CreateStaffAccountAsync(first, SystemRoles.Billing);
        await server.CreateStaffAccountAsync(second, SystemRoles.Billing);
        var computer = NewAddress();
        var one = await SignInAsync(computer, first, SystemRoles.Billing);
        var other = await SignInAsync(computer, second, SystemRoles.Billing);

        // A wrong password asked again (ending the other sessions), as many times as the limit and once more.
        var answers = new List<HttpStatusCode>();
        for (var i = 0; i <= FailuresAllowed; i++)
        {
            using var response = await one.Client.SendRawAsync(HttpMethod.Post, "/api/v1/auth/mfa/setup", new MfaSetupRequest("not the password at all"));
            answers.Add(response.StatusCode);
        }

        answers[^1].ShouldBe(HttpStatusCode.TooManyRequests, "guessing one's password again is still limited");
        using (await other.Client.SendRawAsync(HttpMethod.Post, "/api/v1/auth/lock"))
        {
            (await other.Client.PostAsync<AuthResult>("/api/v1/auth/unlock", new UnlockRequest(null, server.Password))).User!.UserName.ShouldBe(second);
        }
    }

    /// <summary>
    /// HC360 Desktop keeps its enrolment for each Windows account, so two administrators at one computer are two devices, each
    /// told apart in the sessions; revoking one leaves the other's work alone.
    /// </summary>
    [Fact]
    public async Task Each_Windows_account_of_a_shared_computer_is_a_device_of_its_own()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var computer = NewAddress();
        var (it, matron) = (await EnrolAsync(admin, computer, "Shared PC - IT"), await EnrolAsync(admin, computer, "Shared PC - Matron"));
        it.DeviceId.ShouldNotBe(matron.DeviceId);

        var atIt = await SignInAsync(computer, HospitalServer.Users.HospitalAdmin, SystemRoles.HospitalAdmin, it);
        var atMatron = await SignInAsync(computer, HospitalServer.Users.Admin, SystemRoles.SuperAdmin, matron);
        var inBrowser = await SignInAsync(computer, HospitalServer.Users.HospitalAdmin, SystemRoles.HospitalAdmin);

        // Administration opens from the enrolled account only, not from a browser at the same computer.
        await ShowsAsync(atIt.Client, "/api/v1/admin/users?page=1", HttpStatusCode.OK);
        await ShowsAsync(inBrowser.Client, "/api/v1/admin/users?page=1", HttpStatusCode.Forbidden);

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var devices = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserSession>()
                .Where(s => s.DeviceId == it.DeviceId || s.DeviceId == matron.DeviceId).Select(s => s.DeviceId).Distinct().CountAsync(Ct);
            devices.ShouldBe(2);
        }

        using (var revoked = await admin.SendRawAsync(HttpMethod.Post, $"/api/v1/admin/devices/{it.DeviceId}/revoke"))
        {
            revoked.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        await ShowsAsync(atIt.Client, "/api/v1/auth/me", HttpStatusCode.Unauthorized);
        await ShowsAsync(atMatron.Client, "/api/v1/admin/users?page=1", HttpStatusCode.OK);
    }

    private async Task<EnrollDeviceResponse> EnrolAsync(ApiClient admin, string computer, string name)
    {
        var code = await server.EnrollmentCodeAsync(admin, new CreateEnrollmentCodeRequest(DeviceKind.Workstation, null, name, 30));
        return await server.AnonymousFrom(computer).PostAsync<EnrollDeviceResponse>("/api/v1/devices/enroll",
            new EnrollDeviceRequest(code.Code, name, "SHARED-PC", "Windows 11", "1.0.0"));
    }

    private static async Task ShowsAsync(ApiClient client, string path, HttpStatusCode expected)
    {
        using var response = await client.SendRawAsync(HttpMethod.Get, path);
        response.StatusCode.ShouldBe(expected, path);
    }

    private sealed record Seat(string UserName, string Role, ApiClient Client, string Cookie);

    private async Task<Seat> SignInAsync(string computer, string userName, string role, EnrollDeviceResponse? device = null)
    {
        var client = server.AnonymousFrom(computer);
        using var response = await client.SendRawAsync(HttpMethod.Post, Login,
            new LoginRequest(userName, server.Password, DeviceId: device?.DeviceId, DeviceSecret: device?.DeviceSecret));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{userName}: {await response.Content.ReadAsStringAsync(Ct)}");
        var result = (await response.Content.ReadFromJsonAsync<AuthResult>(ApiClient.Json, Ct)).ShouldNotBeNull();
        result.User.ShouldNotBeNull().UserName.ShouldBe(userName);
        client.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", result.AccessToken);
        return new Seat(userName, role, client, HospitalServer.RefreshCookieOf(response).ShouldNotBeNull());
    }

    private async Task<HttpResponseMessage> RefreshAsync(string computer, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        request.Headers.Add("Cookie", cookie);
        request.Headers.Add(AuthService.IdleHeader, "0");
        return await server.AnonymousFrom(computer).Http.SendAsync(request, Ct);
    }

    private static string NewAddress() => $"10.{Random.Shared.Next(1, 255)}.{Random.Shared.Next(0, 255)}.{Random.Shared.Next(1, 255)}";
}
