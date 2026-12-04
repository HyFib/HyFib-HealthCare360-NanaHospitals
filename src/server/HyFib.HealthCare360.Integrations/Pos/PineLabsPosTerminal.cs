using System.Globalization;
using System.Net;

namespace HyFib.HealthCare360.Integrations.Pos;

/// <summary>
/// Pine Labs Plutus Cloud-style adapter: upload the billed transaction to a terminal, poll its status, cancel it.
/// The security token travels in the body, so request bodies are never logged — only terminal, amount and reference.
/// <para>
/// Only the terminal's own answer declines, cancels or times out a sale that reached it. A status or cancel call that gets
/// no answer HC360 can read (no connection, a server or client error, an unreadable body, a terminal or address no longer
/// configured) says nothing about the sale: the customer may have paid. It reports the sale as still waiting, with why, so
/// the counter and the re-check ask again and an approval is recorded once it is read; a decline there would close the sale
/// for good and the cashier would take the money a second time.
/// </para>
/// </summary>
internal sealed class PineLabsPosTerminal(HttpClient http, IntegrationTrace trace) : IPosProvider
{
    private static readonly Dictionary<string, string> DefaultModes = new(StringComparer.OrdinalIgnoreCase) { ["all"] = "0", ["card"] = "1", ["upi"] = "10" };

    private const string Upload = "sale.upload";

    public string Key => ProviderKeys.PineLabs;

    public async Task<PosTransactionResult> StartSaleAsync(PosSaleRequest request, PosSettings settings, PosSecrets secrets, CancellationToken cancellationToken)
    {
        var terminal = settings.Terminals.FirstOrDefault(t => string.Equals(t.Id, request.TerminalId, StringComparison.OrdinalIgnoreCase));
        if (terminal is null || !PosTransactionIds.IsValidTerminalId(terminal.Id))
        {
            return PosTerminalRouter.Declined(string.Empty, $"Terminal '{request.TerminalId}' is not configured.");
        }

        long paise;
        try
        {
            paise = Payments.PaymentAmounts.ToPaise(request.Amount);
        }
        catch (IntegrationException ex)
        {
            return PosTerminalRouter.Declined(string.Empty, ex.Message);
        }

        var body = Credentials(settings, secrets, terminal);
        body["TransactionNumber"] = IntegrationTrace.Truncate(request.Reference, 30);
        body["SequenceNumber"] = 1;
        body["AllowedPaymentMode"] = PaymentMode(request.Mode, settings);
        body["Amount"] = paise;
        body["UserID"] = settings.UserId;
        body["AutoCancelDurationInMinutes"] = Math.Clamp(settings.AutoCancelMinutes, 1, 30);

        var response = await CallAsync(settings, settings.UploadPath, body, Upload, request.Reference,
            $"{{\"terminal\":\"{terminal.Id}\",\"amount\":{paise}}}", cancellationToken);
        if (response.Result is { } failed)
        {
            return failed;
        }

        return response.Response!.ResponseCode == 0
            ? new PosTransactionResult(PosTransactionIds.Format(terminal.Id, response.Response.ReferenceId, paise), PosTransactionStatus.AwaitingCustomer, null, null, null, response.Response.ResponseMessage)
            : PosTerminalRouter.Declined(string.Empty, response.Response.ResponseMessage ?? $"Terminal response {response.Response.ResponseCode}");
    }

    public async Task<PosTransactionResult> GetStatusAsync(string transactionId, PosSettings settings, PosSecrets secrets, CancellationToken cancellationToken)
    {
        if (!TryTerminal(transactionId, settings, out var terminal, out var reference, out _))
        {
            return PosTerminalRouter.Unusable(transactionId, Unknown(transactionId));
        }

        var body = Credentials(settings, secrets, terminal);
        body["PlutusTransactionReferenceID"] = reference;
        var response = await CallAsync(settings, settings.StatusPath, body, "sale.status", transactionId, null, cancellationToken);
        return response.Result ?? PineLabsResponses.MapStatus(transactionId, response.Response!, settings.PendingResponseCodes ?? [PineLabsResponses.Pending]);
    }

    public async Task<PosTransactionResult> CancelAsync(string transactionId, PosSettings settings, PosSecrets secrets, CancellationToken cancellationToken)
    {
        if (!TryTerminal(transactionId, settings, out var terminal, out var reference, out var paise))
        {
            return PosTerminalRouter.Unusable(transactionId, Unknown(transactionId));
        }

        var body = Credentials(settings, secrets, terminal);
        body["PlutusTransactionReferenceID"] = reference;
        body["Amount"] = paise;
        var response = await CallAsync(settings, settings.CancelPath, body, "sale.cancel", transactionId, null, cancellationToken);
        if (response.Result is { } failed)
        {
            return failed;
        }

        return response.Response!.ResponseCode == 0
            ? new PosTransactionResult(transactionId, PosTransactionStatus.Cancelled, null, null, null, response.Response.ResponseMessage)
            : PineLabsResponses.MapStatus(transactionId, response.Response, settings.PendingResponseCodes ?? [PineLabsResponses.Pending]);
    }

    internal static string PaymentMode(string? mode, PosSettings settings)
    {
        var key = string.IsNullOrWhiteSpace(mode) ? "all" : mode.Trim();
        return settings.PaymentModes?.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase)).Value
               ?? DefaultModes.GetValueOrDefault(key)
               ?? DefaultModes["all"];
    }

    private static Dictionary<string, object?> Credentials(PosSettings settings, PosSecrets secrets, PosTerminalSettings terminal) => new(StringComparer.Ordinal)
    {
        // Plutus expects a numeric merchant id; keep the configured text when it is not numeric.
        ["MerchantID"] = int.TryParse(settings.MerchantId, NumberStyles.None, CultureInfo.InvariantCulture, out var merchant) ? merchant : settings.MerchantId,
        ["SecurityToken"] = secrets.SecurityToken,
        ["IMEI"] = terminal.Imei,
        ["MerchantStorePosCode"] = terminal.StorePosCode,
    };

    private static bool TryTerminal(string transactionId, PosSettings settings, out PosTerminalSettings terminal, out long reference, out long paise)
    {
        terminal = new PosTerminalSettings();
        if (!PosTransactionIds.TryParse(transactionId, out var terminalId, out reference, out paise))
        {
            return false;
        }

        var match = settings.Terminals.FirstOrDefault(t => string.Equals(t.Id, terminalId, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            return false;
        }

        terminal = match;
        return true;
    }

    private async Task<(PineLabsResponse? Response, PosTransactionResult? Result)> CallAsync(
        PosSettings settings, string path, Dictionary<string, object?> body, string operation, string? reference, string? summary, CancellationToken cancellationToken)
    {
        var started = trace.Start();
        if (!IntegrationHttp.TryCreateEndpoint(settings.BaseUrl, requireHttps: true, out var baseUri))
        {
            const string invalid = "The POS base URL must be an https address.";
            await trace.LogAsync(IntegrationNames.Pos, Key, operation, false, started, reference, summary, error: invalid);

            // Nothing was sent: an upload never reached a terminal, and a sale already on one is not asked about.
            return (null, operation == Upload
                ? PosTerminalRouter.Declined(reference ?? string.Empty, invalid)
                : PosTerminalRouter.Unusable(reference ?? string.Empty, invalid));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, IntegrationHttp.Combine(baseUri, path)) { Content = IntegrationHttp.JsonBody(body) };
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            var parsed = response.IsSuccessStatusCode ? PineLabsResponses.Parse(text) : null;
            var error = parsed is null ? $"The POS service returned HTTP {(int)response.StatusCode} without a readable response." : null;
            await trace.LogAsync(IntegrationNames.Pos, Key, operation, parsed is not null, started, reference, summary,
                parsed is null ? $"HTTP {(int)response.StatusCode}" : $"code={parsed.ResponseCode} message={parsed.ResponseMessage}", error);
            if (parsed is not null)
            {
                return (parsed, null);
            }

            // An upload: a server error, or an answer that cannot be read, may follow the sale reaching the terminal, so it is
            // unconfirmed; a client error (4xx) refused the upload. A status or cancel call: no answer the terminal gave, so
            // the sale is still waiting, whatever the error, and is asked about again.
            // A client error (4xx) on a status or cancel call is the service refusing the call as configured (credentials,
            // terminal, address), which asking again will not change: the sale stays as it was and the counter is told.
            if (operation != Upload)
            {
                // A timeout (408) or a rate limit (429) passes: those are asked again, as a server error is.
                return (null, response.StatusCode is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError
                                 and not HttpStatusCode.RequestTimeout and not HttpStatusCode.TooManyRequests
                    ? PosTerminalRouter.Unusable(reference ?? string.Empty, error)
                    : PosTerminalRouter.StillWaiting(reference ?? string.Empty, error));
            }

            return (null, response.StatusCode is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError
                ? PosTerminalRouter.Declined(reference ?? string.Empty, error)
                : PosTerminalRouter.Unconfirmed(error));
        }
        catch (Exception ex) when (IntegrationErrors.IsCallFailure(ex, cancellationToken))
        {
            var error = IntegrationErrors.Describe(ex, "The POS service");
            await trace.LogAsync(IntegrationNames.Pos, Key, operation, false, started, reference, summary, error: error);
            // A lost status/cancel response is not a decline: report "still waiting" so the counter polls again. A lost
            // upload answer is not a decline either: the terminal may have the sale, and Pine Labs' reference to it was in
            // the answer, so it cannot be asked about. It is reported as unconfirmed, never as declined.
            return (null, operation == Upload
                ? PosTerminalRouter.Unconfirmed(error)
                : PosTerminalRouter.StillWaiting(reference ?? string.Empty, error));
        }
    }

    /// <summary>Why a sale cannot be asked about: its id names no terminal configured now (one taken out of the settings, say).</summary>
    private static string Unknown(string transactionId) =>
        PosTransactionIds.TryParse(transactionId, out var terminalId, out _, out _)
            ? $"Terminal '{terminalId}' is not configured any more, so the sale on it cannot be checked. Check the terminal's screen or slip."
            : "This sale's terminal reference cannot be read, so the sale cannot be checked. Check the terminal's screen or slip.";
}
