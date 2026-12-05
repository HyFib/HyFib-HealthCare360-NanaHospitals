using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HyFib.HealthCare360.Platform.Messaging;

/// <summary>
/// That an outbox message's handler began to send it to a provider, and whether the provider took it
/// (<see cref="OutboxSendOnce"/>). No foreign key to the message: the message's row is locked by the transaction delivering
/// it, and checking a key would wait for that lock.
/// </summary>
[NotAudited]
public sealed class OutboxSend
{
    public Guid MessageId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
}

internal sealed class OutboxSendConfiguration : IEntityTypeConfiguration<OutboxSend>
{
    public void Configure(EntityTypeBuilder<OutboxSend> b)
    {
        b.ToTable("outbox_sends", "platform");
        b.HasKey(x => x.MessageId);
    }
}

/// <summary>What a handler may do with the send it is about to make (<see cref="OutboxSendOnce.BeginAsync"/>).</summary>
public enum OutboxSendStart
{
    /// <summary>Send it: no earlier run of the message began to.</summary>
    Send,

    /// <summary>An earlier run sent it, and the provider took it: it is not sent again.</summary>
    AlreadySent,

    /// <summary>An earlier run began to send it and stopped before it heard back: it may have gone, so it is not sent again.</summary>
    Interrupted,
}

/// <summary>
/// At most once, for a handler whose provider call has no record of its own to mark (platform-integrity-4, review of
/// 4 December 2026): the send is recorded as begun, committed at once on a connection of its own, before the provider is
/// called, and its outcome after. The outbox delivers at least once, so without it a run interrupted after the provider took
/// the message, or whose commit failed, sent it again on the retry. A send the provider refused is forgotten, so it is tried
/// again.
/// </summary>
public sealed class OutboxSendOnce(IDbContextFactory<HospitalDbContext> contexts, TimeProvider time)
{
    public async Task<OutboxSendStart> BeginAsync(Guid messageId, CancellationToken ct)
    {
        await using var own = await contexts.CreateDbContextAsync(ct);
        // Bookkeeping, as the outbox's own: it goes on while saving is paused (StandbyMode).
        using var bookkeeping = own.CommitLocally();
        var now = time.GetUtcNow();
        var begun = await own.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO platform.outbox_sends (message_id, started_at) VALUES ({messageId}, {now}) ON CONFLICT (message_id) DO NOTHING", ct);
        if (begun == 1)
        {
            return OutboxSendStart.Send;
        }

        var sentAt = await own.Set<OutboxSend>().AsNoTracking().Where(s => s.MessageId == messageId).Select(s => s.SentAt).SingleAsync(ct);
        return sentAt is null ? OutboxSendStart.Interrupted : OutboxSendStart.AlreadySent;
    }

    /// <summary>
    /// The send's outcome, committed at once and whatever the handler's token says: a timeout or a stop right after the send
    /// must not lose that it went.
    /// </summary>
    public async Task EndAsync(Guid messageId, bool sent)
    {
        await using var own = await contexts.CreateDbContextAsync(CancellationToken.None);
        using var bookkeeping = own.CommitLocally();
        var sends = own.Set<OutboxSend>().Where(s => s.MessageId == messageId);
        if (sent)
        {
            var now = time.GetUtcNow();
            await sends.ExecuteUpdateAsync(u => u.SetProperty(s => s.SentAt, now), CancellationToken.None);
        }
        else
        {
            await sends.ExecuteDeleteAsync(CancellationToken.None);
        }
    }
}
