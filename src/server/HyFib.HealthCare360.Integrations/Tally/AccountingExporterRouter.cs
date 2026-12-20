namespace HyFib.HealthCare360.Integrations.Tally;

/// <summary>
/// The platform's <see cref="IAccountingExporter"/>: delegates pushes, pings and day read-backs to the facility's
/// configured provider and builds the manual-import file (Tally → Import → Vouchers) used when the accounts PC is
/// unreachable.
/// <para>
/// "Not configured" means there are no Tally settings, or posting is switched off: nothing is sent and the caller
/// should not retry (the day book is imported from a file instead). Settings that exist but cannot be used (an unknown
/// provider, values of the wrong type) are a failure, so they show as errors until someone corrects them.
/// </para>
/// </summary>
internal sealed class AccountingExporterRouter(
    IEnumerable<IAccountingProvider> providers,
    IntegrationSettingsReader settings,
    ICurrentUser currentUser) : IAccountingExporter
{
    public string Provider => "configured";

    public async Task<bool> PingAsync(CancellationToken cancellationToken)
    {
        var (provider, config, _) = await ResolveAsync(null, cancellationToken);
        return provider is not null && await provider.PingAsync(config.Settings!, cancellationToken);
    }

    public async Task<AccountingConnection> GetConnectionAsync(Guid? facilityId, CancellationToken cancellationToken) =>
        (await ResolveAsync(facilityId, cancellationToken)).Connection;

    public async Task<AccountingExportResult> PushVouchersAsync(IReadOnlyList<AccountingVoucher> vouchers, Guid? facilityId, CancellationToken cancellationToken)
    {
        // Day-book posting runs from the outbox, with no signed-in user: the log rows count against the facility posted for.
        using var facility = IntegrationTrace.ForFacility(facilityId);
        var (provider, config, connection) = await ResolveAsync(facilityId, cancellationToken);
        if (provider is not null)
        {
            // Vouchers of a company of their own (the pharmacy's books, once it supplies under its own GSTIN) go to that
            // company; the rest to the facility's. Each company's import answers for its vouchers, in the order sent.
            var groups = vouchers.GroupBy(v => CompanyOf(v)).ToList();
            if (groups.Count <= 1)
            {
                return await provider.PushVouchersAsync(vouchers, In(config.Settings!, groups.FirstOrDefault()?.Key), cancellationToken);
            }

            var results = new List<AccountingExportResult>();
            foreach (var group in groups)
            {
                results.Add(await provider.PushVouchersAsync(group.ToList(), In(config.Settings!, group.Key), cancellationToken));
            }

            return Merge(vouchers, results);
        }

        var notConfigured = connection.State == AccountingConnectionState.NotConfigured;
        return new AccountingExportResult(false, 0, 0, notConfigured ? 0 : vouchers.Count, connection.Message)
        {
            NotConfigured = notConfigured,
            Vouchers = vouchers.Select(v => new AccountingVoucherAnswer(v.Key, AccountingVoucherOutcome.NotSent, connection.Message)).ToList(),
        };
    }

    public async Task<AccountingReadBack> ReadBackAsync(DateOnly date, IReadOnlyList<AccountingVoucher> expected, Guid? facilityId, CancellationToken cancellationToken)
    {
        using var facility = IntegrationTrace.ForFacility(facilityId);
        var (provider, config, connection) = await ResolveAsync(facilityId, cancellationToken);
        if (provider is null)
        {
            return new AccountingReadBack(false, connection.Message, [], []) { NotConfigured = connection.State == AccountingConnectionState.NotConfigured };
        }

        // Each company the day's vouchers went to is read, the facility's always: what HC360 sent is compared with both.
        var found = new List<TallyVoucherCopy>();
        foreach (var company in expected.Select(CompanyOf).Prepend(null).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var day = await provider.ReadDayAsync(date, In(config.Settings!, company), cancellationToken);
            if (!day.Success)
            {
                return new AccountingReadBack(false, company is null ? day.Error : $"{company}: {day.Error}", [], []);
            }

            found.AddRange(day.Vouchers);
        }

        return TallyReadBack.Compare(date, expected, found, TallyImportOptions.From(config.Settings!));
    }

    /// <summary>The company a voucher names when it is not the facility's own, else null.</summary>
    private static string? CompanyOf(AccountingVoucher voucher) => string.IsNullOrWhiteSpace(voucher.Company) ? null : voucher.Company.Trim();

    /// <summary>The settings for posting into <paramref name="company"/>; null: the facility's own company.</summary>
    private static TallySettings In(TallySettings settings, string? company) => company is null ? settings : settings with { CompanyName = company };

    /// <summary>The answers of the companies' imports, put back in the order the vouchers were sent.</summary>
    internal static AccountingExportResult Merge(IReadOnlyList<AccountingVoucher> sent, IReadOnlyList<AccountingExportResult> results)
    {
        var answers = results.SelectMany(r => r.Vouchers).GroupBy(a => a.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var messages = results.Select(r => r.Message).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct().ToList();
        return new AccountingExportResult(
            results.All(r => r.Success), results.Sum(r => r.Created), results.Sum(r => r.Altered), results.Sum(r => r.Errors),
            messages.Count == 0 ? null : string.Join(" ", messages))
        {
            Vouchers = sent.Select(v => answers.GetValueOrDefault(v.Key) ?? new AccountingVoucherAnswer(v.Key, AccountingVoucherOutcome.NotSent)).ToList(),
            NotConfigured = results.Count > 0 && results.All(r => r.NotConfigured),
        };
    }

    /// <summary>
    /// Same envelope as the live import, so the file can be loaded manually. Throws <see cref="IntegrationException"/>
    /// when a voucher would be rejected. Uses the (cached) settings synchronously because the contract is synchronous;
    /// it works even while the integration is disabled — that is exactly when a file is needed.
    /// </summary>
    public string BuildImportFile(IReadOnlyList<AccountingVoucher> vouchers)
    {
        var invalid = vouchers.Select(v => (v.Number, Problem: TallyXml.Validate(v))).FirstOrDefault(v => v.Problem is not null);
        if (invalid.Problem is not null)
        {
            throw new IntegrationException($"Voucher {invalid.Number} cannot be exported: {invalid.Problem}.");
        }

        // One file is imported into one company: a day book that goes to two (the pharmacy's books kept apart) is not put in one.
        var companies = vouchers.Select(CompanyOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (companies.Count > 1)
        {
            throw new IntegrationException(
                $"The day book goes to two Tally companies (the hospital's and {companies.First(c => c is not null)}): post it through the Tally connection, which sends each voucher to its company.");
        }

        var config = settings.Read<TallySettings, NoSecrets>(IntegrationNames.Tally, null, requireEnabled: false);
        var options = config.Settings is null ? new TallyImportOptions(null, "Primary Cost Category", null) : TallyImportOptions.From(config.Settings);
        if (companies.SingleOrDefault() is { } only)
        {
            options = options with { CompanyName = only };
        }

        return TallyXml.BuildImport(vouchers, options);
    }

    private async Task<(IAccountingProvider? Provider, IntegrationConfig<TallySettings, NoSecrets> Config, AccountingConnection Connection)> ResolveAsync(
        Guid? facilityId, CancellationToken cancellationToken)
    {
        var config = await settings.ReadAsync<TallySettings, NoSecrets>(IntegrationNames.Tally, facilityId, requireEnabled: true, cancellationToken);
        var provider = config.ActiveProvider is { } key ? providers.FirstOrDefault(p => p.Key == key) : null;
        if (provider is not null)
        {
            return (provider, config, new AccountingConnection(AccountingConnectionState.Ready, provider.Key, null));
        }

        if (config.Settings is { Enabled: false })
        {
            return (null, config, new AccountingConnection(AccountingConnectionState.NotConfigured, null,
                "Posting to Tally is switched off in Administration → Integrations."));
        }

        if (config.Settings is null && !await HasSettingsAsync(facilityId, cancellationToken))
        {
            return (null, config, new AccountingConnection(AccountingConnectionState.NotConfigured, null,
                "Tally is not set up. Set it up in Administration → Integrations, or import the day book file into Tally."));
        }

        var problem = config.Problem
            ?? (config.Settings?.Provider is { Length: > 0 } unknown
                ? $"'{unknown}' is not a Tally provider. Choose Tally Prime or the simulator in Administration → Integrations."
                : "Choose the Tally provider in Administration → Integrations.");
        return (null, config, new AccountingConnection(AccountingConnectionState.Invalid, config.Settings?.Provider, problem));
    }

    /// <summary>
    /// Whether any Tally settings row applies to the facility (the reader cannot tell a missing row from one it could not
    /// read). Stored values are JSON, so any row reads as an element.
    /// </summary>
    private async Task<bool> HasSettingsAsync(Guid? facilityId, CancellationToken cancellationToken) =>
        await settings.ReadValueAsync<JsonElement?>(IntegrationNames.SettingsKey(IntegrationNames.Tally), facilityId ?? currentUser.FacilityId, cancellationToken)
            is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) };
}
