using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// SRS SEC-02: access tokens last at most 15 minutes and a session at most 12 hours. A site setting beyond either stops
/// the server at start-up, naming the setting, rather than quietly weakening every sign-in.
/// </summary>
public sealed class PlatformOptionsValidatorTests
{
    [Fact]
    public void The_shipped_defaults_are_within_the_limits() =>
        PlatformOptionsValidator.Problems(new PlatformOptions()).ShouldBeEmpty();

    [Theory]
    [InlineData(1, 1)]
    [InlineData(15, 12)]
    public void Settings_at_or_under_the_limits_are_accepted(int accessTokenMinutes, int sessionHours) =>
        PlatformOptionsValidator.Problems(Options(accessTokenMinutes, sessionHours)).ShouldBeEmpty();

    [Theory]
    [InlineData(16)]
    [InlineData(120)]
    [InlineData(0)]
    public void An_access_token_lifetime_outside_the_limit_is_refused(int minutes) =>
        PlatformOptionsValidator.Problems(Options(accessTokenMinutes: minutes)).ShouldHaveSingleItem()
            .ShouldContain("HealthCare360:Security:AccessTokenMinutes");

    [Theory]
    [InlineData(13)]
    [InlineData(24)]
    [InlineData(0)]
    public void A_session_length_outside_the_limit_is_refused(int hours) =>
        PlatformOptionsValidator.Problems(Options(sessionHours: hours)).ShouldHaveSingleItem()
            .ShouldContain("HealthCare360:Security:SessionHours");

    [Theory]
    [InlineData("all")]
    [InlineData("API")]
    [InlineData("worker")]
    public void A_known_role_is_accepted(string role) =>
        PlatformOptionsValidator.Problems(new PlatformOptions { Role = role }).ShouldBeEmpty();

    [Theory]
    [InlineData("gateway")]
    [InlineData("")]
    public void An_unknown_role_is_refused(string role) =>
        PlatformOptionsValidator.Problems(new PlatformOptions { Role = role }).ShouldHaveSingleItem().ShouldContain("HealthCare360:Role");

    [Fact]
    public void A_rate_limit_that_would_refuse_everything_or_never_reset_is_refused()
    {
        var options = new PlatformOptions();
        options.RateLimits.SignIn.PermitLimit = 0;
        options.RateLimits.PerUser.ReplenishmentPeriod = TimeSpan.Zero;

        var problems = PlatformOptionsValidator.Problems(options);

        problems.Count.ShouldBe(2);
        problems.ShouldContain(p => p.StartsWith("HealthCare360:RateLimits:SignIn ", StringComparison.Ordinal));
        problems.ShouldContain(p => p.StartsWith("HealthCare360:RateLimits:PerUser ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("nanahospitals.cloudflareaccess.com")]
    [InlineData("https://nanahospitals.cloudflareaccess.com/")]
    [InlineData("NanaHospitals.CloudflareAccess.com")]
    public void The_executive_dashboard_may_stand_behind_cloudflare_access(string teamDomain)
    {
        var executive = Executive(e => (e.CloudflareAccessTeamDomain, e.CloudflareAccessAudience) = (teamDomain, "4714c1358e65fe4b"));

        PlatformOptionsValidator.Problems(executive).ShouldBeEmpty();
        executive.ExecutiveDashboard.RequiresCloudflareAccess.ShouldBeTrue();
        executive.ExecutiveDashboard.CloudflareAccessHost.ShouldBe("nanahospitals.cloudflareaccess.com");
    }

    // Half of the Access settings must not leave the dashboard open as if there were none.
    [Theory]
    [InlineData("nanahospitals.cloudflareaccess.com", null, "CloudflareAccessAudience")]
    [InlineData("nanahospitals.cloudflareaccess.com", "4714c 1358", "CloudflareAccessAudience")]
    [InlineData(null, "4714c1358e65fe4b", "CloudflareAccessTeamDomain")]
    [InlineData("nanahospitals.example.org", "4714c1358e65fe4b", "CloudflareAccessTeamDomain")]
    [InlineData(".cloudflareaccess.com", "4714c1358e65fe4b", "CloudflareAccessTeamDomain")]
    [InlineData("evil.example/x.cloudflareaccess.com", "4714c1358e65fe4b", "CloudflareAccessTeamDomain")]
    [InlineData("http://nanahospitals.cloudflareaccess.com", "4714c1358e65fe4b", "CloudflareAccessTeamDomain")]
    public void Cloudflare_access_settings_that_cannot_work_are_refused(string? teamDomain, string? audience, string setting) =>
        PlatformOptionsValidator.Problems(Executive(e => (e.CloudflareAccessTeamDomain, e.CloudflareAccessAudience) = (teamDomain, audience)))
            .ShouldHaveSingleItem().ShouldContain($"HealthCare360:ExecutiveDashboard:{setting}");

    [Theory]
    [InlineData(1, true)]
    [InlineData(60, true)]
    [InlineData(0, false)]
    [InlineData(61, false)]
    public void An_executive_dashboard_session_may_go_unused_for_an_hour_at_most(int minutes, bool accepted)
    {
        var problems = PlatformOptionsValidator.Problems(Executive(e => e.SessionIdleMinutes = minutes));

        if (accepted)
        {
            problems.ShouldBeEmpty();
        }
        else
        {
            problems.ShouldHaveSingleItem().ShouldContain("HealthCare360:ExecutiveDashboard:SessionIdleMinutes");
        }
    }

    [Fact]
    public void The_visitors_address_is_taken_from_a_header_that_can_exist()
    {
        PlatformOptionsValidator.Problems(Executive(e => e.ClientAddressHeader = "X-Forwarded-For")).ShouldBeEmpty();
        PlatformOptionsValidator.Problems(Executive(e => e.ClientAddressHeader = "")).ShouldBeEmpty();
        PlatformOptionsValidator.Problems(Executive(e => e.ClientAddressHeader = "CF Connecting IP")).ShouldHaveSingleItem()
            .ShouldContain("HealthCare360:ExecutiveDashboard:ClientAddressHeader");
    }

    [Fact]
    public void The_options_fail_validation_when_the_server_reads_them()
    {
        using var services = Services(Environments.Production, accessTokenMinutes: 60);

        var error = Should.Throw<OptionsValidationException>(() => services.GetRequiredService<IOptions<PlatformOptions>>().Value);

        error.Message.ShouldContain("AccessTokenMinutes is 60; it must be between 1 and 15");
    }

    [Fact]
    public void A_development_machine_may_exceed_the_limits()
    {
        using var services = Services(Environments.Development, accessTokenMinutes: 120);

        services.GetRequiredService<IOptions<PlatformOptions>>().Value.Security.AccessTokenMinutes.ShouldBe(120);
    }

    private static PlatformOptions Options(int accessTokenMinutes = 10, int sessionHours = 12) =>
        new() { Security = { AccessTokenMinutes = accessTokenMinutes, SessionHours = sessionHours } };

    private static PlatformOptions Executive(Action<ExecutiveDashboardOptions> set)
    {
        var options = new PlatformOptions { ExecutiveDashboard = { Enabled = true } };
        set(options.ExecutiveDashboard);
        return options;
    }

    private static ServiceProvider Services(string environment, int accessTokenMinutes)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(new TestEnvironment(environment));
        services.AddOptions<PlatformOptions>().Configure(o => o.Security.AccessTokenMinutes = accessTokenMinutes);
        services.AddSingleton<IValidateOptions<PlatformOptions>, PlatformOptionsValidator>();
        return services.BuildServiceProvider();
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "HC360";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
