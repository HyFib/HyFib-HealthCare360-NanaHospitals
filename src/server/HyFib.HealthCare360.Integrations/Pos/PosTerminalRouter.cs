namespace HyFib.HealthCare360.Integrations.Pos;

/// <summary>
/// The platform's <see cref="IPosTerminal"/>: delegates to the facility's POS provider. It is always registered but
/// inactive until configured: a sale started while POS is not configured, switched off or set to an unknown provider comes
/// back declined with the reason, so the billing counter can fall back to manual card entry. A sale already on a terminal
/// is another matter: switching POS off says nothing about whether its customer paid, so its status and cancel calls come
/// back still waiting, with the reason, and the sale stays open to be asked about again rather than declined for good.
/// <para>
/// Callers store sales keyed by (<see cref="Provider"/>, transaction id), so <see cref="Provider"/> reports the
/// provider that handled the last call in this scope (<c>none</c> when nothing is configured), and a sale that never
/// reached a terminal gets a unique <c>declined-…</c> id instead of an empty one. A sale whose upload answer was lost
/// (<see cref="PosTransactionStatus.Unconfirmed"/>) gets an <c>unconfirmed-…</c> id, so it can be told apart: it may be
/// on the terminal.
/// </para>
/// </summary>
internal sealed class PosTerminalRouter(IEnumerable<IPosProvider> providers, IntegrationSettingsReader settings) : IPosTerminal
{
    private string? _provider;

    public string Provider => _provider ?? "configured";

    public async Task<string> ConfiguredProviderAsync(Guid? facilityId, CancellationToken cancellationToken)
    {
        await ResolveAsync(facilityId, cancellationToken);
        return _provider ?? "none";
    }

    public async Task<PosTransactionResult> StartSaleAsync(PosSaleRequest request, Guid? facilityId, CancellationToken cancellationToken)
    {
        using var facility = IntegrationTrace.ForFacility(facilityId);
        var (provider, config, error) = await ResolveAsync(facilityId, cancellationToken);
        var result = provider is null
            ? Declined(string.Empty, error)
            : await provider.StartSaleAsync(request, config!.Settings!, config.Secrets, cancellationToken);
        return string.IsNullOrEmpty(result.TransactionId)
            ? result with { TransactionId = (result.Status == PosTransactionStatus.Unconfirmed ? PosTransactionIds.UnconfirmedPrefix : PosTransactionIds.DeclinedPrefix) + Guid.CreateVersion7().ToString("N") }
            : result;
    }

    public async Task<PosTransactionResult> GetStatusAsync(string transactionId, Guid? facilityId, CancellationToken cancellationToken)
    {
        // The background re-check has no signed-in user: the log rows count against the sale's facility.
        using var facility = IntegrationTrace.ForFacility(facilityId);
        var (provider, config, error) = await ResolveAsync(facilityId, cancellationToken);
        return provider is null
            ? StillWaiting(transactionId, CannotAsk(error))
            : await provider.GetStatusAsync(transactionId, config!.Settings!, config.Secrets, cancellationToken);
    }

    public async Task<PosTransactionResult> CancelAsync(string transactionId, Guid? facilityId, CancellationToken cancellationToken)
    {
        using var facility = IntegrationTrace.ForFacility(facilityId);
        var (provider, config, error) = await ResolveAsync(facilityId, cancellationToken);
        return provider is null
            ? StillWaiting(transactionId, CannotAsk(error))
            : await provider.CancelAsync(transactionId, config!.Settings!, config.Secrets, cancellationToken);
    }

    internal static PosTransactionResult Declined(string transactionId, string? message) =>
        new(transactionId, PosTransactionStatus.Declined, null, null, null, message);

    /// <summary>
    /// A sale on a terminal that could not be asked about: no answer from the terminal, so nothing is known of the customer's
    /// payment. It stays open, waiting, and is asked about again; only the terminal's own answer closes it.
    /// </summary>
    internal static PosTransactionResult StillWaiting(string transactionId, string? message) =>
        new(transactionId, PosTransactionStatus.AwaitingCustomer, null, null, null, message);

    /// <summary>
    /// A sale whose terminal cannot be asked as configured now (taken out of the settings, an unusable address, a call the
    /// service refuses): nothing is known of the customer's payment, so the sale stays as it was, and the counter is told.
    /// </summary>
    internal static PosTransactionResult Unusable(string transactionId, string? message) =>
        new(transactionId, PosTransactionStatus.AwaitingCustomer, null, null, null, message, TerminalUnusable: true);

    private static string CannotAsk(string? problem) =>
        $"{problem ?? "The POS integration is not available."} The terminal cannot be asked about this sale, so it stays open: check the terminal's screen or slip.";

    internal static PosTransactionResult Unconfirmed(string? message) =>
        new(string.Empty, PosTransactionStatus.Unconfirmed, null, null, null, message);

    private async Task<(IPosProvider? Provider, IntegrationConfig<PosSettings, PosSecrets>? Config, string? Error)> ResolveAsync(
        Guid? facilityId, CancellationToken cancellationToken)
    {
        var config = await settings.ReadAsync<PosSettings, PosSecrets>(IntegrationNames.Pos, facilityId, requireEnabled: true, cancellationToken);
        if (config.ActiveProvider is not { } key)
        {
            _provider = "none";
            return (null, null, config.Problem ?? "The POS integration is not available.");
        }

        var provider = providers.FirstOrDefault(p => p.Key == key);
        _provider = provider?.Key ?? "none";
        return provider is null ? (null, null, $"Unknown POS provider '{key}'. Use pinelabs or simulator.") : (provider, config, null);
    }
}
