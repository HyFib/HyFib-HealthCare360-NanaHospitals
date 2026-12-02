using System.Net;
using HyFib.HealthCare360.Integrations.Common;
using HyFib.HealthCare360.Integrations.Pos;
using HyFib.HealthCare360.Integrations.Tests.TestSupport;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace HyFib.HealthCare360.Integrations.Tests.Pos;

/// <summary>
/// A status or cancel call that gets no answer from the terminal says nothing of whether the customer paid. Billing applies
/// what comes back to the sale, and a declined sale is closed for good: the approval the terminal gave is never recorded and
/// the cashier takes the money again. So only the terminal's own answer declines a sale on it; an HTTP error, an answer that
/// cannot be read, a service address that cannot be used, or POS switched off since the sale started all keep it waiting,
/// with the reason, to be asked about again.
/// </summary>
public sealed class PosUnansweredStatusTests
{
    private const string TransactionId = "OPD-1:987654:125075";

    private static readonly PosSettings Settings = new()
    {
        Enabled = true,
        Provider = "pinelabs",
        MerchantId = "29610",
        UserId = "billing-1",
        Terminals = [new PosTerminalSettings { Id = "OPD-1", Name = "OPD counter", Imei = "CLOUD_TEST_7000", StorePosCode = "1221258270" }],
    };

    private static readonly PosSecrets Secrets = new() { SecurityToken = "test-security-token-0001" };

    private readonly FakeHttpHandler _http = new();
    private readonly Tracing _tracing = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PineLabsPosTerminal Terminal => new(_http.Client(), _tracing.Trace);

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task A_status_poll_answered_with_an_http_error_keeps_the_sale_waiting(HttpStatusCode status)
    {
        _http.Respond(status, "upstream failure", "text/plain");

        var result = await Terminal.GetStatusAsync(TransactionId, Settings, Secrets, Ct);

        result.Status.ShouldBe(PosTransactionStatus.AwaitingCustomer);
        result.TransactionId.ShouldBe(TransactionId);
        result.Message.ShouldNotBeNull().ShouldContain($"HTTP {(int)status}");
    }

    [Fact]
    public async Task A_status_poll_answered_with_an_unreadable_body_keeps_the_sale_waiting()
    {
        _http.Respond(HttpStatusCode.OK, "<html>maintenance</html>", "text/html");

        var result = await Terminal.GetStatusAsync(TransactionId, Settings, Secrets, Ct);

        result.Status.ShouldBe(PosTransactionStatus.AwaitingCustomer);
        result.TransactionId.ShouldBe(TransactionId);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_cancel_answered_with_an_http_error_leaves_the_sale_open(HttpStatusCode status)
    {
        _http.Respond(status, "refused", "text/plain");

        var result = await Terminal.CancelAsync(TransactionId, Settings, Secrets, Ct);

        // The cancel may never have reached the terminal, where the customer can still pay: the sale is not closed.
        result.Status.ShouldBe(PosTransactionStatus.AwaitingCustomer);
        result.TransactionId.ShouldBe(TransactionId);
    }

    [Fact]
    public async Task A_cancel_whose_connection_was_reset_leaves_the_sale_open()
    {
        _http.Throw(new HttpRequestException("connection reset"));

        (await Terminal.CancelAsync(TransactionId, Settings, Secrets, Ct)).Status.ShouldBe(PosTransactionStatus.AwaitingCustomer);
    }

    [Fact]
    public async Task The_terminals_own_decline_still_declines()
    {
        _http.Respond(HttpStatusCode.OK, """{"ResponseCode":1,"ResponseMessage":"CARD DECLINED"}""");

        (await Terminal.GetStatusAsync(TransactionId, Settings, Secrets, Ct)).Status.ShouldBe(PosTransactionStatus.Declined);
    }

    [Fact]
    public async Task A_service_address_that_cannot_be_used_declines_an_upload_but_not_a_sale_on_a_terminal()
    {
        var http = Settings with { BaseUrl = "http://plutus.local" };

        (await Terminal.StartSaleAsync(new PosSaleRequest("OPD-1", 100m, "BILL-1"), http, Secrets, Ct)).Status.ShouldBe(PosTransactionStatus.Declined);
        (await Terminal.GetStatusAsync(TransactionId, http, Secrets, Ct)).Status.ShouldBe(PosTransactionStatus.AwaitingCustomer);
        (await Terminal.CancelAsync(TransactionId, http, Secrets, Ct)).Status.ShouldBe(PosTransactionStatus.AwaitingCustomer);
        _http.Requests.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false, "pinelabs", "Card/UPI POS is disabled.")]
    [InlineData(true, "ingenico", "Unknown POS provider")]
    public async Task Pos_switched_off_or_misconfigured_since_the_sale_started_keeps_it_waiting(bool enabled, string provider, string reason)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetAsync<PosSecrets>("integrations.pos.secret", Arg.Any<Guid?>(), Arg.Any<CancellationToken>()).Returns(new PosSecrets());
        settings.GetAsync<PosSettings>("integrations.pos", Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(new PosSettings { Enabled = enabled, Provider = provider });
        var pineLabs = Substitute.For<IPosProvider>();
        pineLabs.Key.Returns("pinelabs");
        var router = new PosTerminalRouter(
            [pineLabs], new IntegrationSettingsReader(settings, Substitute.For<ICurrentUser>(), Servers.Live, NullLogger<IntegrationSettingsReader>.Instance));

        var status = await router.GetStatusAsync(TransactionId, null, Ct);
        var cancel = await router.CancelAsync(TransactionId, null, Ct);

        foreach (var result in new[] { status, cancel })
        {
            result.Status.ShouldBe(PosTransactionStatus.AwaitingCustomer);
            result.TransactionId.ShouldBe(TransactionId);
            result.Message.ShouldNotBeNull().ShouldContain(reason);
        }

        // A new sale is still refused at once, so the counter falls back to the slip.
        (await router.StartSaleAsync(new PosSaleRequest("OPD-1", 500m, "0199a1b2c3d4e5f6"), null, Ct)).Status.ShouldBe(PosTransactionStatus.Declined);
    }
}
