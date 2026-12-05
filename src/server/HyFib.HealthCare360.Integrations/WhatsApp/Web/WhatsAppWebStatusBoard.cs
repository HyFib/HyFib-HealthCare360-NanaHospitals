using HyFib.HealthCare360.Integrations.Domain;

namespace HyFib.HealthCare360.Integrations.WhatsApp.Web;

/// <summary>The session's state as the server that runs it publishes it.</summary>
internal sealed record WhatsAppWebSnapshot(
    WhatsAppWebState State, DateTimeOffset Since, string? Detail, string? Qr, int SentToday, DateTimeOffset? LastSentAt, string SelectorVersion);

/// <summary>
/// The session's state in <c>integrations.whatsapp_web_status</c>, for the other servers, the administration page and
/// system health (WAW-02, WAW-08). Times that decide whether the row and its QR code still hold come from the database's
/// clock, as the lab status shared between servers does, so servers whose clocks differ agree.
/// </summary>
internal sealed class WhatsAppWebStatusBoard(IServiceScopeFactory scopes)
{
    /// <summary>How long a published state holds without being published again: the session's server has stopped after that.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    /// <summary>How long a QR code is kept: WhatsApp shows a new one every 20 seconds or so.</summary>
    public static readonly TimeSpan QrLifetime = TimeSpan.FromSeconds(60);

    public async Task PublishAsync(string node, WhatsAppWebSnapshot snapshot, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var key = WhatsAppWebStatus.SessionKey;
        var state = snapshot.State.ToString();
        var detail = snapshot.Detail is { Length: > 500 } text ? text[..500] : snapshot.Detail;
        var hasQr = snapshot.Qr is not null;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO integrations.whatsapp_web_status
                (key, node, state, state_since, detail, qr, qr_expires_at, sent_today, last_sent_at, selector_version, updated_at, expires_at)
            VALUES ({key}, {node}, {state}, {snapshot.Since}, {detail}, {snapshot.Qr},
                CASE WHEN {hasQr} THEN now() + {QrLifetime} END,
                {snapshot.SentToday}, {snapshot.LastSentAt}, {snapshot.SelectorVersion}, now(), now() + {Lifetime})
            ON CONFLICT (key) DO UPDATE SET
                node = EXCLUDED.node, state = EXCLUDED.state, state_since = EXCLUDED.state_since, detail = EXCLUDED.detail,
                qr = EXCLUDED.qr, qr_expires_at = EXCLUDED.qr_expires_at, sent_today = EXCLUDED.sent_today,
                last_sent_at = EXCLUDED.last_sent_at, selector_version = EXCLUDED.selector_version,
                updated_at = EXCLUDED.updated_at, expires_at = EXCLUDED.expires_at
            """, cancellationToken);
    }

    /// <summary>The published state; <c>Live</c> is false once its server stopped publishing it. The QR code only while it holds.</summary>
    public async Task<(WhatsAppWebStatus Status, bool Live)?> ReadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var key = WhatsAppWebStatus.SessionKey;
        var row = await db.Set<WhatsAppWebStatus>()
            .FromSql($"""
                SELECT key, node, state, state_since, detail, CASE WHEN qr_expires_at > now() THEN qr END AS qr, qr_expires_at,
                       sent_today, last_sent_at, selector_version, updated_at, expires_at
                FROM integrations.whatsapp_web_status WHERE key = {key}
                """)
            .AsNoTracking()
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var live = await db.Database
            .SqlQuery<bool>($"SELECT expires_at > now() AS \"Value\" FROM integrations.whatsapp_web_status WHERE key = {key}")
            .FirstOrDefaultAsync(cancellationToken);
        return (row, live);
    }
}
