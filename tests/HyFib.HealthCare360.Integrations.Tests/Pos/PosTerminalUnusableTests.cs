using System.Net;
using HyFib.HealthCare360.Integrations.Pos;
using HyFib.HealthCare360.Integrations.Tests.TestSupport;
using HyFib.HealthCare360.Platform.Integrations;

namespace HyFib.HealthCare360.Integrations.Tests.Pos;

/// <summary>
/// A status or cancel call that cannot reach the sale's terminal as configured now (the terminal taken out of the settings,
/// an address that cannot be used, the service refusing the call with a client error) keeps the sale waiting, as any call
/// without the terminal's answer does, and says so (<see cref="PosTransactionResult.TerminalUnusable"/>): asking again will
/// not change it, so Billing tells the counter instead of holding it. A server error or a lost connection is not that: the
/// next poll may get the terminal's answer.
/// </summary>
public sealed class PosTerminalUnusableTests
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
    [InlineData(HttpStatusCode.BadRequest, true)]
    [InlineData(HttpStatusCode.Unauthorized, true)]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.RequestTimeout, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task A_client_error_says_the_terminal_cannot_be_asked_and_a_server_error_does_not(HttpStatusCode status, bool unusable)
    {
        _http.Respond(status, "refused", "text/plain");

        var polled = await Terminal.GetStatusAsync(TransactionId, Settings, Secrets, Ct);
        (polled.Status, polled.TerminalUnusable).ShouldBe((PosTransactionStatus.AwaitingCustomer, unusable));
    }

    [Fact]
    public async Task A_terminal_taken_out_of_the_settings_or_an_unusable_address_cannot_be_asked()
    {
        var withoutTerminal = Settings with { Terminals = [] };
        var polled = await Terminal.GetStatusAsync(TransactionId, withoutTerminal, Secrets, Ct);
        (polled.Status, polled.TerminalUnusable).ShouldBe((PosTransactionStatus.AwaitingCustomer, true));
        polled.Message.ShouldNotBeNull().ShouldContain("not configured any more");
        (await Terminal.CancelAsync(TransactionId, withoutTerminal, Secrets, Ct)).TerminalUnusable.ShouldBeTrue();

        var http = Settings with { BaseUrl = "http://plutus.local" };
        (await Terminal.GetStatusAsync(TransactionId, http, Secrets, Ct)).TerminalUnusable.ShouldBeTrue();
        (await Terminal.CancelAsync(TransactionId, http, Secrets, Ct)).TerminalUnusable.ShouldBeTrue();
        _http.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_lost_connection_is_asked_again()
    {
        _http.Throw(new HttpRequestException("connection reset"));

        (await Terminal.GetStatusAsync(TransactionId, Settings, Secrets, Ct)).TerminalUnusable.ShouldBeFalse();
    }
}
