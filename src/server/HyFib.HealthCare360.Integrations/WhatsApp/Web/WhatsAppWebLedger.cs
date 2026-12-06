using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Integrations.Persistence;
using Npgsql;

namespace HyFib.HealthCare360.Integrations.WhatsApp.Web;

/// <summary>A message in the send ledger, as the provider needs it (the number decrypted).</summary>
internal sealed record WhatsAppWebEntry(
    Guid Id, string Reference, WhatsAppWebSendState State, string Phone, string Fingerprint, string? PrefixFingerprint, string? Error)
{
    /// <summary>The id the notification log keeps for it, which the ticks are matched by.</summary>
    public string ProviderMessageId => WhatsAppWebLedger.ProviderMessageIdOf(Id);
}

/// <summary>The send ledger (WAW-05): what has been sent, by reference, and what has been sent today.</summary>
internal interface IWhatsAppWebLedger
{
    Task<WhatsAppWebEntry?> FindAsync(string reference, CancellationToken cancellationToken);

    Task<WhatsAppWebUsage> UsageAsync(string phone, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Records the message as Pending; returns the row already there when another try recorded it first.</summary>
    Task<WhatsAppWebEntry> AddAsync(string reference, WhatsAppWebOutgoing message, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>The browser begins sending it: from now on it may have gone. Holds the next message back meanwhile.</summary>
    Task MarkSendingAsync(Guid id, DateTimeOffset now, TimeSpan holdNext, CancellationToken cancellationToken);

    Task MarkSentAsync(Guid id, DateTimeOffset sentAt, DateTimeOffset nextSendAfter, WhatsAppWebTick tick, CancellationToken cancellationToken);

    /// <summary>Nothing was sent: back to Pending.</summary>
    Task MarkNotSentAsync(Guid id, string error, CancellationToken cancellationToken);

    /// <summary>It may have gone: it stays Sending, for the next try to look for it.</summary>
    Task MarkUncertainAsync(Guid id, string error, CancellationToken cancellationToken);

    /// <summary>WhatsApp refused it for good.</summary>
    Task MarkFailedAsync(Guid id, string error, CancellationToken cancellationToken);

    /// <summary>The keyed hash that finds a normalized text again without keeping it.</summary>
    string Fingerprint(string normalized);
}

/// <summary>
/// The send ledger in <c>integrations.whatsapp_web_sends</c>. Every write commits at once on a connection of its own, not
/// in the outbox delivery's transaction: what the ledger says about the browser must hold even when that delivery is
/// rolled back or runs out of time.
/// </summary>
internal sealed class WhatsAppWebLedger(IServiceScopeFactory scopes, IFieldProtector protector) : IWhatsAppWebLedger
{
    private const string Prefix = "waweb-";

    public static string ProviderMessageIdOf(Guid id) => Prefix + id.ToString("N");

    public static Guid? IdOf(string? providerMessageId) =>
        providerMessageId is { Length: > 6 } value && value.StartsWith(Prefix, StringComparison.Ordinal) && Guid.TryParseExact(value[Prefix.Length..], "N", out var id)
            ? id
            : null;

    public string Fingerprint(string normalized) => FingerprintOf(protector, normalized);

    /// <summary>A text's keyed hash, kept apart from the other keyed hashes by a prefix of its own.</summary>
    public static string FingerprintOf(IFieldProtector protector, string normalized) => protector.FixedBlindIndex("whatsapp-web-text|" + normalized);

    public async Task<WhatsAppWebEntry?> FindAsync(string reference, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var row = await Db(scope).Set<WhatsAppWebSend>().AsNoTracking().FirstOrDefaultAsync(x => x.Reference == reference, cancellationToken);
        return row is null ? null : Entry(row);
    }

    public async Task<WhatsAppWebUsage> UsageAsync(string phone, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var dayStart = WhatsAppWebDay.StartOf(now);
        var index = protector.FixedBlindIndex(phone);
        await using var scope = scopes.CreateAsyncScope();
        var today = Db(scope).Set<WhatsAppWebSend>().AsNoTracking()
            .Where(x => x.SentAt >= dayStart || (x.State == WhatsAppWebSendState.Sending && x.SendingAt >= dayStart));
        var total = await today.CountAsync(cancellationToken);
        var toRecipient = await today.CountAsync(x => x.RecipientIndex == index, cancellationToken);
        var since = now - TimeSpan.FromDays(1);
        var next = await Db(scope).Set<WhatsAppWebSend>().AsNoTracking()
            .Where(x => x.NextSendAfter != null && x.NextSendAfter > since)
            .MaxAsync(x => x.NextSendAfter, cancellationToken);
        return new WhatsAppWebUsage(total, toRecipient, next);
    }

    public async Task<WhatsAppWebEntry> AddAsync(string reference, WhatsAppWebOutgoing message, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var identity = message.Identity;
        var row = new WhatsAppWebSend
        {
            Reference = reference,
            State = WhatsAppWebSendState.Pending,
            Recipient = protector.Protect(message.Phone),
            RecipientIndex = protector.FixedBlindIndex(message.Phone),
            Fingerprint = Fingerprint(identity),
            PrefixFingerprint = identity.Length > WhatsAppWebText.PrefixLength ? Fingerprint(identity[..WhatsAppWebText.PrefixLength]) : null,
            IsDocument = message.Document is not null,
            CreatedAt = now,
        };
        await using var scope = scopes.CreateAsyncScope();
        var db = Db(scope);
        db.Set<WhatsAppWebSend>().Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return Entry(row);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: WhatsAppWebSendConfiguration.ReferenceIndex })
        {
            return await FindAsync(reference, cancellationToken) ?? throw new InvalidOperationException("The WhatsApp Web ledger lost a message's row.", ex);
        }
    }

    public Task MarkSendingAsync(Guid id, DateTimeOffset now, TimeSpan holdNext, CancellationToken cancellationToken) =>
        UpdateAsync(id, row =>
        {
            row.State = WhatsAppWebSendState.Sending;
            row.SendingAt = now;
            row.Attempts++;
            row.NextSendAfter = now + holdNext;
        }, cancellationToken);

    public Task MarkSentAsync(Guid id, DateTimeOffset sentAt, DateTimeOffset nextSendAfter, WhatsAppWebTick tick, CancellationToken cancellationToken) =>
        UpdateAsync(id, row =>
        {
            row.State = WhatsAppWebSendState.Sent;
            row.SentAt = sentAt;
            row.NextSendAfter = nextSendAfter;
            row.Error = null;
            Ticks(row, tick, sentAt);
        }, cancellationToken);

    public Task MarkNotSentAsync(Guid id, string error, CancellationToken cancellationToken) =>
        UpdateAsync(id, row =>
        {
            row.State = WhatsAppWebSendState.Pending;
            row.Error = Short(error);
        }, cancellationToken);

    public Task MarkUncertainAsync(Guid id, string error, CancellationToken cancellationToken) =>
        UpdateAsync(id, row => row.Error = Short(error), cancellationToken);

    public Task MarkFailedAsync(Guid id, string error, CancellationToken cancellationToken) =>
        UpdateAsync(id, row =>
        {
            row.State = WhatsAppWebSendState.Failed;
            row.Error = Short(error);
            row.NextSendAfter = null;
        }, cancellationToken);

    /// <summary>The ticks seen at <paramref name="at"/>: two ticks mean delivered, blue ones read.</summary>
    internal static void Ticks(WhatsAppWebSend row, WhatsAppWebTick tick, DateTimeOffset at)
    {
        if (tick >= WhatsAppWebTick.Delivered)
        {
            row.DeliveredAt ??= at;
        }

        if (tick >= WhatsAppWebTick.Read)
        {
            row.ReadAt ??= at;
        }

        row.CheckedAt = at;
    }

    private static string Short(string error) => error.Length > 500 ? error[..500] : error;

    private static HospitalDbContext Db(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<HospitalDbContext>();

    private async Task UpdateAsync(Guid id, Action<WhatsAppWebSend> change, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = Db(scope);
        var row = await db.Set<WhatsAppWebSend>().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (row is null)
        {
            return;
        }

        change(row);
        await db.SaveChangesAsync(cancellationToken);
    }

    private WhatsAppWebEntry Entry(WhatsAppWebSend row) =>
        new(row.Id, row.Reference, row.State, protector.Unprotect(row.Recipient) ?? string.Empty, row.Fingerprint, row.PrefixFingerprint, row.Error);
}
