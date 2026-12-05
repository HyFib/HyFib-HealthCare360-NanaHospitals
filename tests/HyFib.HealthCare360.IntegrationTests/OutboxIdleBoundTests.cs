using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The transaction that holds a message while its handler runs may sit idle for a bound the outbox sets, above the handler's
/// time limit, whatever the database's own setting (platform-integrity-4, review of 4 December 2026). Before, a database
/// set to end idle transactions sooner dropped the message's lock mid-send, and another server sent it again.
/// </summary>
public sealed class OutboxIdleBoundTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_message_taken_is_held_in_a_transaction_that_may_be_idle_longer_than_its_handler_may_run()
    {
        // Due an hour from now, so that the running outbox leaves it alone; taken as if it were then.
        var type = "test.idle-bound." + Guid.NewGuid().ToString("N")[..8];
        var due = DateTimeOffset.UtcNow.AddHours(1);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            db.Add(new OutboxMessage { Type = type, CreatedAt = DateTimeOffset.UtcNow, NextAttemptAt = due, ExpiresAt = due.AddDays(1) });
            await db.SaveChangesAsync(Ct);
        }

        var store = new OutboxStore(server.Services.GetRequiredService<IServiceScopeFactory>());
        await using var unit = await store.TakeAsync([type], due.AddMinutes(1), null, Ct);

        unit.ShouldNotBeNull();
        var bound = await unit.Services.GetRequiredService<HospitalDbContext>().Database
            .SqlQuery<string>($"SELECT current_setting('idle_in_transaction_session_timeout') AS \"Value\"").SingleAsync(Ct);
        bound.ShouldBe("2min");
        OutboxStore.IdleInTransactionBound.ShouldBeGreaterThan(OutboxDispatcher.HandlerTimeout);

        unit.Message.Status = OutboxStatus.Succeeded;
        await unit.CommitAsync(Ct);
    }
}
