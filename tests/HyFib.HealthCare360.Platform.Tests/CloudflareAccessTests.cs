using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Networking;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// With Cloudflare Access in front of the executive dashboard, only a request carrying a token Access signed for the
/// dashboard's application is let in (<see cref="CloudflareAccess"/>), and the team's keys are read so that neither a key
/// Cloudflare adds nor a visitor who leaves, nor Cloudflare out of reach for a while, shuts the others out.
/// </summary>
public sealed class CloudflareAccessTests : IDisposable
{
    private const string Team = "nanahospitals.cloudflareaccess.com";
    private const string Audience = "4714c1358e65fe4b408ad6d432a5f878f08194bdb4752441fd56faefa9b2b6f2";

    private readonly SigningKey _key = new("key-1");
    private readonly SigningKey _next = new("key-2");
    private readonly KeysEndpoint _cloudflare = new();
    private readonly ManualClock _clock = new(DateTimeOffset.UtcNow);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public CloudflareAccessTests() => _cloudflare.Keys = [_key];

    [Fact]
    public async Task A_request_access_let_through_is_admitted()
    {
        (await Access().AdmitsAsync(Request(Token(_key)), Ct)).ShouldBeTrue();

        _cloudflare.Asked.ShouldBe([new Uri($"https://{Team}/cdn-cgi/access/certs")]);
    }

    [Fact]
    public async Task The_team_domain_may_be_given_as_a_link()
    {
        (await Access($"https://{Team}/").AdmitsAsync(Request(Token(_key)), Ct)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_request_that_did_not_pass_access_is_refused()
    {
        var access = Access();

        (await access.AdmitsAsync(Request(null), Ct)).ShouldBeFalse("no token");
        (await access.AdmitsAsync(Request("not-a-token"), Ct)).ShouldBeFalse("not a token");
        (await access.AdmitsAsync(Request(Token(_key, audience: "another-application")), Ct)).ShouldBeFalse("signed for another application of the team");
        (await access.AdmitsAsync(Request(Token(_key, issuer: "https://someone-else.cloudflareaccess.com")), Ct)).ShouldBeFalse("another team's");
        (await access.AdmitsAsync(Request(Token(_key, expires: DateTime.UtcNow.AddMinutes(-5))), Ct)).ShouldBeFalse("expired");
        (await access.AdmitsAsync(Request(Token(_next)), Ct)).ShouldBeFalse("signed with a key the team does not have");
        (await access.AdmitsAsync(Request(Unsigned()), Ct)).ShouldBeFalse("not signed");
        (await access.AdmitsAsync(Request(SignedWithThePublicKey()), Ct)).ShouldBeFalse("signed with the public key as a shared secret");
    }

    [Fact]
    public async Task The_keys_are_read_once_an_hour_not_for_every_request()
    {
        var access = Access();
        for (var i = 0; i < 5; i++)
        {
            (await access.AdmitsAsync(Request(Token(_key)), Ct)).ShouldBeTrue();
        }

        _cloudflare.Asked.Count.ShouldBe(1);

        _clock.Advance(CloudflareAccess.KeysFor);
        (await access.AdmitsAsync(Request(Token(_key)), Ct)).ShouldBeTrue();
        _cloudflare.Asked.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_key_cloudflare_adds_works_from_its_first_token()
    {
        var access = Access();
        (await access.AdmitsAsync(Request(Token(_key)), Ct)).ShouldBeTrue();

        _cloudflare.Keys = [_key, _next];
        _clock.Advance(CloudflareAccess.ReadAgainAfter);

        (await access.AdmitsAsync(Request(Token(_next)), Ct)).ShouldBeTrue();
        _cloudflare.Asked.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Tokens_signed_with_unknown_keys_do_not_have_the_keys_read_each_time()
    {
        var access = Access();
        (await access.AdmitsAsync(Request(Token(_key)), Ct)).ShouldBeTrue();
        _clock.Advance(CloudflareAccess.ReadAgainAfter);

        for (var i = 0; i < 5; i++)
        {
            (await access.AdmitsAsync(Request(Token(_next)), Ct)).ShouldBeFalse();
        }

        _cloudflare.Asked.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Nothing_is_admitted_until_the_keys_have_been_read()
    {
        var access = Access();
        _cloudflare.Offline = true;
        (await access.AdmitsAsync(Request(Token(_key)), Ct)).ShouldBeFalse();

        // Tried again after a while, not for every request.
        _cloudflare.Offline = false;
        (await access.AdmitsAsync(Request(Token(_key)), Ct)).ShouldBeFalse();
        _cloudflare.Asked.Count.ShouldBe(1);

        _clock.Advance(CloudflareAccess.ReadAgainAfter);
        (await access.AdmitsAsync(Request(Token(_key)), Ct)).ShouldBeTrue();
    }

    [Fact]
    public async Task System_health_says_since_when_the_keys_cannot_be_read_and_what_that_means()
    {
        var access = Access();
        Warnings(access).ShouldBeEmpty("nobody has visited yet");

        _cloudflare.Offline = true;
        var since = _clock.GetUtcNow();
        await access.AdmitsAsync(Request(Token(_key)), Ct);
        _clock.Advance(CloudflareAccess.ReadAgainAfter);
        await access.AdmitsAsync(Request(Token(_key)), Ct);
        var refusesAll = Warnings(access).ShouldHaveSingleItem();
        refusesAll.Code.ShouldBe(ExecutiveDashboardWarnings.AccessKeysUnreadCode);
        refusesAll.Message.ShouldContain($"from https://{Team} since {since:yyyy-MM-dd HH:mm} UTC, so nobody can open the executive dashboard.");

        _cloudflare.Offline = false;
        _clock.Advance(CloudflareAccess.ReadAgainAfter);
        (await access.AdmitsAsync(Request(Token(_key)), Ct)).ShouldBeTrue();
        Warnings(access).ShouldBeEmpty("they were read");

        _cloudflare.Offline = true;
        _clock.Advance(CloudflareAccess.KeysFor);
        (await access.AdmitsAsync(Request(Token(_key)), Ct)).ShouldBeTrue();
        Warnings(access).ShouldHaveSingleItem().Message.ShouldContain("nobody can open the executive dashboard once Cloudflare changes them.");
    }

    [Theory]
    [InlineData(true, null, ExecutiveDashboardOptions.CloudflareClientAddressHeader, ExecutiveDashboardWarnings.NoAccessCheckCode)]
    [InlineData(true, null, "cf-connecting-ip", ExecutiveDashboardWarnings.NoAccessCheckCode)]
    [InlineData(true, null, "X-Forwarded-For", null)]
    [InlineData(true, Team, ExecutiveDashboardOptions.CloudflareClientAddressHeader, null)]
    [InlineData(false, null, ExecutiveDashboardOptions.CloudflareClientAddressHeader, null)]
    public void System_health_warns_of_a_dashboard_cloudflare_publishes_without_access(bool enabled, string? team, string header, string? expected)
    {
        var dashboard = new ExecutiveDashboardOptions
        {
            Enabled = enabled,
            ClientAddressHeader = header,
            CloudflareAccessTeamDomain = team,
            CloudflareAccessAudience = team is null ? null : Audience,
        };

        ExecutiveDashboardWarnings.Warnings(dashboard, null, holdsKeys: false).Select(w => w.Code)
            .ShouldBe(expected is null ? [] : [expected]);
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("error")]
    [InlineData("nonsense")]
    [InlineData("no keys")]
    public async Task Keys_that_cannot_be_read_again_go_on_checking_tokens(string trouble)
    {
        var access = Access();
        (await access.AdmitsAsync(Request(Token(_key)), Ct)).ShouldBeTrue();

        _cloudflare.Offline = trouble == "offline";
        _cloudflare.Status = trouble == "error" ? HttpStatusCode.BadGateway : HttpStatusCode.OK;
        _cloudflare.Body = trouble switch { "nonsense" => "<html>", "no keys" => """{"keys":[]}""", _ => null };
        _clock.Advance(CloudflareAccess.KeysFor + CloudflareAccess.KeysFor);

        (await access.AdmitsAsync(Request(Token(_key)), Ct)).ShouldBeTrue();
        (await access.AdmitsAsync(Request(Token(_next)), Ct)).ShouldBeFalse();
        _cloudflare.Asked.Count.ShouldBeGreaterThan(1);
    }

    [Fact]
    public async Task A_visitor_who_leaves_while_the_keys_are_read_does_not_shut_the_others_out()
    {
        var access = Access();
        _cloudflare.Hold = new TaskCompletionSource();
        using var visitor = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var first = access.AdmitsAsync(Request(Token(_key)), visitor.Token);
        await visitor.CancelAsync();
        var second = access.AdmitsAsync(Request(Token(_key)), Ct);
        _cloudflare.Hold.SetResult();

        await Record.ExceptionAsync(() => first);
        (await second).ShouldBeTrue();
        _cloudflare.Asked.Count.ShouldBe(1);
    }

    public void Dispose()
    {
        _key.Dispose();
        _next.Dispose();
        _cloudflare.Dispose();
    }

    private CloudflareAccess Access(string teamDomain = Team) =>
        new(new Clients(_cloudflare), Settings(teamDomain), _clock, NullLogger<CloudflareAccess>.Instance);

    private static IOptions<PlatformOptions> Settings(string teamDomain = Team) => Options.Create(new PlatformOptions
    {
        ExecutiveDashboard = new ExecutiveDashboardOptions { Enabled = true, CloudflareAccessTeamDomain = teamDomain, CloudflareAccessAudience = Audience },
    });

    private static IReadOnlyList<HealthWarning> Warnings(CloudflareAccess access) =>
        ExecutiveDashboardWarnings.Warnings(Settings().Value.ExecutiveDashboard, access.KeysUnreadSince, access.HoldsKeys);

    private static HttpRequest Request(string? token)
    {
        var context = new DefaultHttpContext();
        if (token is not null)
        {
            context.Request.Headers[CloudflareAccess.AssertionHeader] = token;
        }

        return context.Request;
    }

    /// <summary>A token as Access signs them: RS256, from the team's domain, for the application's audience tag.</summary>
    private static string Token(SigningKey key, string issuer = $"https://{Team}", string audience = Audience, DateTime? expires = null) =>
        Create(issuer, audience, expires, new SigningCredentials(key.Private, SecurityAlgorithms.RsaSha256));

    private static string Unsigned() => Create($"https://{Team}", Audience, null, null);

    /// <summary>The old trick against checkers that let the token choose its algorithm: HMAC keyed with the published key.</summary>
    private string SignedWithThePublicKey() => Create($"https://{Team}", Audience, null, new SigningCredentials(
        new SymmetricSecurityKey(_key.PublicBytes) { KeyId = _key.Id }, SecurityAlgorithms.HmacSha256));

    private static string Create(string issuer, string audience, DateTime? expires, SigningCredentials? signing)
    {
        var end = expires ?? DateTime.UtcNow.AddHours(24);
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = end.AddHours(-24),
            NotBefore = end.AddHours(-24),
            Expires = end,
            Claims = new Dictionary<string, object> { ["email"] = "md@example.org", ["type"] = "app" },
            SigningCredentials = signing,
        });
    }

    private sealed class SigningKey : IDisposable
    {
        private readonly RSA _rsa = RSA.Create(2048);

        public SigningKey(string id)
        {
            Id = id;
            Private = new RsaSecurityKey(_rsa) { KeyId = id };
        }

        public string Id { get; }

        public RsaSecurityKey Private { get; }

        public byte[] PublicBytes => Encoding.ASCII.GetBytes(_rsa.ExportSubjectPublicKeyInfoPem());

        /// <summary>The key as the team's certs endpoint lists it.</summary>
        public object Listed()
        {
            var key = _rsa.ExportParameters(includePrivateParameters: false);
            return new { kid = Id, kty = "RSA", alg = "RS256", use = "sig", e = Base64UrlEncoder.Encode(key.Exponent), n = Base64UrlEncoder.Encode(key.Modulus) };
        }

        public void Dispose() => _rsa.Dispose();
    }

    /// <summary>The team's <c>/cdn-cgi/access/certs</c>: its keys, and the certificates Cloudflare lists beside them.</summary>
    private sealed class KeysEndpoint : HttpMessageHandler
    {
        public IReadOnlyList<SigningKey> Keys { get; set; } = [];

        public bool Offline { get; set; }

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string? Body { get; set; }

        /// <summary>When set, answers only once this completes.</summary>
        public TaskCompletionSource? Hold { get; set; }

        public List<Uri> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!);
            if (Hold is { } hold)
            {
                await hold.Task.WaitAsync(cancellationToken);
            }

            if (Offline)
            {
                throw new HttpRequestException($"No such host is known. ({Team}:443)");
            }

            var body = Body ?? JsonSerializer.Serialize(new
            {
                keys = Keys.Select(k => k.Listed()),
                public_cert = new { kid = Keys[0].Id, cert = "-----BEGIN CERTIFICATE-----" },
                public_certs = Keys.Select(k => new { kid = k.Id, cert = "-----BEGIN CERTIFICATE-----" }),
            });
            return new HttpResponseMessage(Status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            name.ShouldBe(CloudflareAccess.HttpClientName);
            return new HttpClient(handler, disposeHandler: false);
        }
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
