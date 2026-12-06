using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Integrations.WhatsApp.Web;
using HyFib.HealthCare360.Platform.Networking;

namespace HyFib.HealthCare360.Integrations.Tests.WhatsApp.Web;

/// <summary>
/// SRS WAW-08: what system health says about the WhatsApp Web provider while it is the chosen one: its risks not yet
/// acknowledged, no server running its session, the session waiting to be linked or cut off for longer than the
/// administrator's threshold, the day's cap reached, and page selectors older than the ones this version ships.
/// </summary>
public sealed class WhatsAppWebHealthWarningsTests
{
    private const string Server = "HC360-APP1";

    private static readonly DateTimeOffset Now = new(2026, 12, 5, 4, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Until_an_administrator_acknowledges_the_risks_that_is_the_one_warning()
    {
        var warning = Warnings(Live(WhatsAppWebState.NeedsQr, TimeSpan.FromHours(2)), acknowledged: false).ShouldHaveSingleItem();

        (warning.Code, warning.Severity, warning.Message).ShouldBe(("whatsapp_web.unacknowledged", "warning", WhatsAppWebSender.NotAcknowledged));
    }

    [Fact]
    public void With_no_server_publishing_a_live_status_it_says_that_the_messages_wait()
    {
        var stale = (Status(WhatsAppWebState.Linked, TimeSpan.FromHours(1)), false);

        foreach (var published in new (WhatsAppWebStatus, bool)?[] { null, stale })
        {
            var warning = Warnings(published).ShouldHaveSingleItem();
            warning.Code.ShouldBe("whatsapp_web.not_running");
            warning.Message.ShouldContain("wait in the outbox");
        }
    }

    [Theory]
    [InlineData(nameof(WhatsAppWebState.NeedsQr), "QR code")]
    [InlineData(nameof(WhatsAppWebState.LoggedOut), "logged out")]
    [InlineData(nameof(WhatsAppWebState.Disconnected), "disconnected")]
    [InlineData(nameof(WhatsAppWebState.Starting), "loading")]
    public void A_session_not_linked_for_longer_than_the_threshold_is_a_warning_naming_its_server(string state, string says)
    {
        Warnings(Live(Enum.Parse<WhatsAppWebState>(state), TimeSpan.FromMinutes(29))).ShouldBeEmpty("Not for 30 minutes yet.");

        var warning = Warnings(Live(Enum.Parse<WhatsAppWebState>(state), TimeSpan.FromMinutes(31))).ShouldHaveSingleItem();
        (warning.Code, warning.Server).ShouldBe(("whatsapp_web.not_linked", Server));
        warning.Message.ShouldContain(says);
    }

    [Fact]
    public void The_threshold_is_the_administrators_a_failing_browser_says_why_and_a_linked_session_is_fine()
    {
        var web = new WhatsAppWebSettings { AlertAfterMinutes = 10 };

        var failed = Warnings(Live(WhatsAppWebState.Failed, TimeSpan.FromMinutes(11), detail: "The browser was not found."), web: web).ShouldHaveSingleItem();
        failed.Code.ShouldBe("whatsapp_web.not_linked");
        failed.Message.ShouldContain("The browser was not found.");
        Warnings(Live(WhatsAppWebState.Failed, TimeSpan.FromMinutes(9)), web: web).ShouldBeEmpty();
        Warnings(Live(WhatsAppWebState.Linked, TimeSpan.FromDays(3))).ShouldBeEmpty();
    }

    [Fact]
    public void Reaching_the_days_cap_is_a_warning()
    {
        var web = new WhatsAppWebSettings { DailyCap = 120 };

        Warnings(Live(WhatsAppWebState.Linked, TimeSpan.FromHours(1), sentToday: 119), web: web).ShouldBeEmpty();
        var warning = Warnings(Live(WhatsAppWebState.Linked, TimeSpan.FromHours(1), sentToday: 120), web: web).ShouldHaveSingleItem();
        (warning.Code, warning.Server).ShouldBe(("whatsapp_web.cap_reached", Server));
        warning.Message.ShouldContain("its 120 messages for today");
    }

    [Fact]
    public void Page_selectors_older_than_the_shipped_ones_are_a_warning()
    {
        var old = Warnings(Live(WhatsAppWebState.Linked, TimeSpan.FromHours(1), selectors: "2026.03")).ShouldHaveSingleItem();
        old.Code.ShouldBe("whatsapp_web.old_selectors");
        old.Message.ShouldContain($"version 2026.03, older than the {WhatsAppWebSelectors.ShippedVersion}");

        Warnings(Live(WhatsAppWebState.Linked, TimeSpan.FromHours(1), selectors: "2027.01")).ShouldBeEmpty();
        Warnings(Live(WhatsAppWebState.Linked, TimeSpan.FromHours(1), selectors: null)).ShouldBeEmpty();
    }

    [Fact]
    public void Every_warning_that_holds_is_given()
    {
        var warnings = Warnings(Live(WhatsAppWebState.Disconnected, TimeSpan.FromHours(1), sentToday: 200, selectors: "2025.01"));

        warnings.Select(w => w.Code).ShouldBe(["whatsapp_web.not_linked", "whatsapp_web.cap_reached", "whatsapp_web.old_selectors"]);
    }

    private static IReadOnlyList<HealthWarning> Warnings((WhatsAppWebStatus, bool)? published, bool acknowledged = true, WhatsAppWebSettings? web = null) =>
        WhatsAppWebHealthWarnings.Of(web ?? new WhatsAppWebSettings(), acknowledged, published, Now);

    private static (WhatsAppWebStatus, bool) Live(
        WhatsAppWebState state, TimeSpan since, int sentToday = 0, string? selectors = WhatsAppWebSelectors.ShippedVersion, string? detail = null) =>
        (Status(state, since, sentToday, selectors, detail), true);

    private static WhatsAppWebStatus Status(
        WhatsAppWebState state, TimeSpan since, int sentToday = 0, string? selectors = WhatsAppWebSelectors.ShippedVersion, string? detail = null) => new()
        {
            Node = Server,
            State = state.ToString(),
            StateSince = Now - since,
            Detail = detail,
            SentToday = sentToday,
            SelectorVersion = selectors,
            UpdatedAt = Now,
            ExpiresAt = Now.AddMinutes(2),
        };
}
