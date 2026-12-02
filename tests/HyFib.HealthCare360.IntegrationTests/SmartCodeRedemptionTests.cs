using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Interop.Domain;
using HyFib.HealthCare360.Modules.Interop.Features;
using HyFib.HealthCare360.Modules.Interop.Services;
using HyFib.HealthCare360.Platform.Approvals;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Tokens;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// An authorization code is good for one token (RFC 6749 §4.1.2), however many exchanges of it arrive at once (review
/// IV-6): before, two exchanges that both read the code unused each got a token. Now one is issued; each other exchange
/// is refused as a code used before, and revokes the token the first was issued, as a code presented twice may have been
/// stolen. Only an exchange with the code's redirect URI and PKCE verifier counts: someone holding only an intercepted
/// code is refused, and cannot so end the app's token.
/// </summary>
public sealed class SmartCodeRedemptionTests(HospitalServer server)
{
    private const string Callback = "https://viewer.test/callback";
    private const int AtOnce = 6;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_code_exchanged_several_times_at_once_issues_one_token_which_the_other_exchanges_revoke()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var patient = await ScopedRecordSharingTests.RegisterAsync(frontOffice);
        var uhid = (await frontOffice.GetAsync<JsonElement>($"/api/v1/patients/{patient}")).GetProperty("uhid").GetString()!;
        var client = await RegisterAndApproveAsync();
        var staff = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);

        for (var round = 0; round < 3; round++)
        {
            var verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(48));
            var decided = await staff.PostAsync<SmartAuthorizeResult>("/api/v1/smart/authorize", new SmartAuthorizeRequest(
                client.ClientId, Callback, "launch/patient patient/*.rs", "s" + round, SmartAuthorization.Challenge(verifier), "S256", uhid, Approve: true));
            var code = QueryHelpers.ParseQuery(new Uri(decided.Redirect).Query)["code"].ToString();

            using var start = new SemaphoreSlim(0, AtOnce);
            var exchanges = Enumerable.Range(0, AtOnce).Select(async _ =>
            {
                await start.WaitAsync(Ct);
                return await ExchangeAsync(client.ClientId, code, verifier);
            }).ToList();
            start.Release(AtOnce);
            var answers = await Task.WhenAll(exchanges);

            var issued = answers.Where(a => a.Status == HttpStatusCode.OK).ToList();
            issued.Count.ShouldBe(1, $"round {round}: one code, one token");
            answers.Where(a => a.Status != HttpStatusCode.OK).ShouldAllBe(a => a.Status == HttpStatusCode.BadRequest && a.Error == "invalid_grant");

            // The code was presented more than once, so the token it was exchanged for no longer works.
            (await ReadAsync(issued[0].Body.GetProperty("access_token").GetString()!, patient))
                .ShouldBe(HttpStatusCode.Unauthorized, $"round {round}: the token was revoked");
        }
    }

    [Fact]
    public async Task A_used_code_presented_without_its_verifier_is_refused_and_leaves_the_token_working()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var patient = await ScopedRecordSharingTests.RegisterAsync(frontOffice);
        var uhid = (await frontOffice.GetAsync<JsonElement>($"/api/v1/patients/{patient}")).GetProperty("uhid").GetString()!;
        var client = await RegisterAndApproveAsync();
        var staff = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(48));
        var decided = await staff.PostAsync<SmartAuthorizeResult>("/api/v1/smart/authorize", new SmartAuthorizeRequest(
            client.ClientId, Callback, "launch/patient patient/*.rs", "stolen", SmartAuthorization.Challenge(verifier), "S256", uhid, Approve: true));
        var code = QueryHelpers.ParseQuery(new Uri(decided.Redirect).Query)["code"].ToString();
        var issued = await ExchangeAsync(client.ClientId, code, verifier);
        issued.Status.ShouldBe(HttpStatusCode.OK);
        var token = issued.Body.GetProperty("access_token").GetString()!;

        // Someone who intercepted the code has the public app's client id but not its verifier: refused, and the app's
        // token goes on working.
        var stolen = await ExchangeAsync(client.ClientId, code, Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(48)));
        (stolen.Status, stolen.Error).ShouldBe((HttpStatusCode.BadRequest, "invalid_grant"));
        (await ReadAsync(token, patient)).ShouldNotBe(HttpStatusCode.Unauthorized, "a code without its verifier proves nothing");

        // Presented again as it was issued, with its verifier, it was used twice: the token it bought stops working.
        var again = await ExchangeAsync(client.ClientId, code, verifier);
        (again.Status, again.Error).ShouldBe((HttpStatusCode.BadRequest, "invalid_grant"));
        (await ReadAsync(token, patient)).ShouldBe(HttpStatusCode.Unauthorized);
    }

    /// <summary>The app reads the patient with the token.</summary>
    private async Task<HttpStatusCode> ReadAsync(string token, Guid patient)
    {
        var app = server.Anonymous();
        app.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/fhir/r4/Patient/{patient}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/fhir+json"));
        using var read = await app.Http.SendAsync(request, Ct);
        return read.StatusCode;
    }

    private sealed record Answer(HttpStatusCode Status, JsonElement Body)
    {
        public string? Error => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("error", out var error) ? error.GetString() : null;
    }

    private async Task<Answer> ExchangeAsync(string clientId, string code, string verifier)
    {
        using var response = await server.Anonymous().SendContentAsync(HttpMethod.Post, SmartEndpoints.TokenPath, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["code"] = code,
            ["redirect_uri"] = Callback,
            ["code_verifier"] = verifier,
        }));
        var text = await response.Content.ReadAsStringAsync(Ct);
        return new Answer(response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private async Task<SmartClientDto> RegisterAndApproveAsync()
    {
        var maker = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        using var response = await maker.SendRawAsync(HttpMethod.Post, "/api/v1/smart/clients", new RegisterSmartClientRequest(
            "Referral viewer " + Guid.NewGuid().ToString("N")[..6], SmartClientKind.App, [Callback], "patient/*.rs", null, null, null, false, "A referral partner's viewer app."));
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        var registered = (await response.Content.ReadFromJsonAsync<SmartClientRegistered>(ApiClient.Json, Ct))!;
        await (await server.SignInAsync(HospitalServer.Users.Admin)).PostAsync($"/api/v1/approvals/{registered.Approval.Id}/approve",
            new ApproveRequest(null, registered.Approval.Version));
        return registered.Client;
    }
}
