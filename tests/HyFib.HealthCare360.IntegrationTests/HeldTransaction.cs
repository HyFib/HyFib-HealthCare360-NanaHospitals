using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A transaction of the test, held open with the rows it locked or wrote, to stop one side of a race at a known point:
/// released (rolled back) or committed once, then disposed.
/// </summary>
internal sealed class HeldTransaction(AsyncServiceScope scope, IDbContextTransaction transaction) : IAsyncDisposable
{
    private bool done;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Runs <paramref name="sql"/> in a transaction of the test, on its own connection, and keeps it open.</summary>
    public static async Task<HeldTransaction> HoldAsync(HospitalServer server, FormattableString sql)
    {
        var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var transaction = await db.Database.BeginTransactionAsync(Ct);
        await db.Database.ExecuteSqlAsync(sql, Ct);
        return new HeldTransaction(scope, transaction);
    }

    /// <summary>Waits until a transaction holds the lock of the visit or stay (<see cref="EncounterLocks"/>), as pg_locks shows it.</summary>
    public static async Task WaitUntilLockedAsync(HospitalServer server, Guid encounterId)
    {
        var key = (ulong)EncounterLocks.Key(encounterId);
        long high = (long)(key >> 32), low = (long)(key & 0xFFFF_FFFF);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var held = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pg_locks
                WHERE locktype = 'advisory' AND granted AND objsubid = 1 AND classid::bigint = {high} AND objid::bigint = {low}
                  AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """).SingleAsync(Ct);
            if (held > 0)
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        throw new ShouldAssertException($"Nothing took the lock of {encounterId} within 10 seconds.");
    }

    /// <summary>
    /// Waits until another transaction waits for a row a transaction of the test holds, locked or written (pg_locks: a lock on
    /// a transaction id that is not granted, in this database): the side of the race the test let go has reached that row.
    /// </summary>
    public static async Task WaitUntilWaitedOnAsync(HospitalServer server)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var waiting = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid
                WHERE l.locktype = 'transactionid' AND NOT l.granted AND a.datname = current_database()
                """).SingleAsync(Ct);
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        throw new ShouldAssertException("Nothing waited for the rows the test holds within 10 seconds.");
    }

    /// <summary>
    /// Waits until <paramref name="count"/> other transactions wait for rows a transaction of the test holds (pg_locks: a lock on
    /// a transaction id or a row that is not granted, in this database, counted by session), for at most 30 seconds.
    /// </summary>
    public static async Task WaitUntilWaitedOnAsync(HospitalServer server, int count)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            await using var scope = server.Services.CreateAsyncScope();
            var waiting = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database.SqlQuery<int>($"""
                SELECT count(DISTINCT l.pid)::int AS "Value" FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid
                WHERE l.locktype IN ('transactionid', 'tuple') AND NOT l.granted AND a.datname = current_database()
                """).SingleAsync(Ct);
            if (waiting >= count)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        throw new ShouldAssertException($"{count} transactions should wait for the rows the test holds within 30 seconds.");
    }

    /// <summary>
    /// Waits until <paramref name="waiters"/> transactions wait for the advisory lock <paramref name="key"/> (a 64-bit key, as
    /// the front-desk and scheduling locks take them), as pg_locks shows it: the other side of the race has reached its lock.
    /// </summary>
    public static async Task WaitUntilWaitedForAsync(HospitalServer server, long key, int waiters, string what)
    {
        var unsigned = (ulong)key;
        long high = (long)(unsigned >> 32), low = (long)(unsigned & 0xFFFF_FFFF);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var waiting = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pg_locks
                WHERE locktype = 'advisory' AND NOT granted AND objsubid = 1 AND classid::bigint = {high} AND objid::bigint = {low}
                  AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """).SingleAsync(Ct);
            if (waiting >= waiters)
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        throw new ShouldAssertException($"Fewer than {waiters} waited for {what} within 10 seconds: what was asked for took no turn on it.");
    }

    /// <summary>Runs <paramref name="sql"/> in the held transaction, which keeps what it wrote and locked until released or committed.</summary>
    public async Task ExecuteAsync(FormattableString sql) =>
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database.ExecuteSqlAsync(sql, Ct);

    public async Task ReleaseAsync()
    {
        done = true;
        await transaction.RollbackAsync(Ct);
    }

    public async Task CommitAsync()
    {
        done = true;
        await transaction.CommitAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (!done)
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }

        await transaction.DisposeAsync();
        await scope.DisposeAsync();
    }
}
