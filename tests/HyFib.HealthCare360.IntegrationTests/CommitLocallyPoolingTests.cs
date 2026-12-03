using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Code review 2026-12-02, DL-6: bookkeeping commits on this server alone (<see cref="HospitalDbContext.CommitLocally"/>),
/// for its own transactions only. The setting was made on the connection (<c>SET synchronous_commit = local</c>), and a
/// pooler that hands server connections on from transaction to transaction without resetting them (PgBouncer's
/// transaction pooling) carried it to the next client: a save of patient data that then did not wait for the standby.
/// Here a pool of one connection that is not reset when it goes back stands for that pooler: after each kind of
/// bookkeeping write (a save, a statement outside a transaction, a transaction begun before or after), the next use of
/// the connection finds the setting as it was, while the bookkeeping's own transaction had it.
/// </summary>
public sealed class CommitLocallyPoolingTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Committing_locally_never_stays_on_a_pooled_connection()
    {
        var connection = new NpgsqlConnectionStringBuilder(server.DatabaseConnectionString)
        {
            MaxPoolSize = 1,
            NoResetOnClose = true,
            ApplicationName = "hc360-commit-locally-" + Guid.NewGuid().ToString("N")[..8],
        };
        await using var source = new NpgsqlDataSourceBuilder(connection.ConnectionString).Build();
        var options = new DbContextOptionsBuilder<HospitalDbContext>()
            .UseNpgsql(source)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new StandbyModeInterceptor(new StandbyMode(TimeProvider.System)))
            .Options;
        var modules = server.Services.GetRequiredService<ModuleCatalog>();
        HospitalDbContext Context() => new(options, modules);
        async Task<string> FreshAsync()
        {
            await using var db = Context();
            return await SettingAsync(db);
        }

        var before = await FreshAsync();
        before.ShouldNotBe("local");
        var key = "test:commit-locally:" + Guid.NewGuid().ToString("N");

        // A save, its connection opened by the save.
        await using (var db = Context())
        {
            using var bookkeeping = db.CommitLocally();
            db.Add(new ClusterEntry { Key = key, Count = 1, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5) });
            await db.SaveChangesAsync(Ct);
        }

        (await FreshAsync()).ShouldBe(before, "after a save that committed locally");

        // A statement that writes, outside a transaction.
        await using (var db = Context())
        {
            using var bookkeeping = db.CommitLocally();
            (await db.Database.ExecuteSqlAsync($"UPDATE platform.cluster_entries SET count = count + 1 WHERE key = {key}", Ct)).ShouldBe(1);
        }

        (await FreshAsync()).ShouldBe(before, "after a statement that committed locally");

        // A statement that writes and is read (INSERT … RETURNING), outside a transaction.
        await using (var db = Context())
        {
            using var bookkeeping = db.CommitLocally();
            (await db.Database.SqlQuery<long>($"UPDATE platform.cluster_entries SET count = count + 1 WHERE key = {key} RETURNING count AS \"Value\"").ToListAsync(Ct))
                .ShouldBe([3L]);
        }

        (await FreshAsync()).ShouldBe(before, "after a statement read through a reader that committed locally");

        // A transaction of the caller's own, given to the context.
        await using (var db = Context())
        {
            using var bookkeeping = db.CommitLocally();
            await db.Database.OpenConnectionAsync(Ct);
            await using var own = await db.Database.GetDbConnection().BeginTransactionAsync(Ct);
            await db.Database.UseTransactionAsync(own, Ct);
            (await SettingAsync(db)).ShouldBe("local", "a transaction given to the context commits locally too");
            await own.CommitAsync(Ct);
            await db.Database.UseTransactionAsync(null, Ct);
        }

        (await FreshAsync()).ShouldBe(before, "after a transaction given to the context");

        // A transaction begun once the context commits locally, and one begun before: each commits locally, and the setting
        // goes with it.
        await using (var db = Context())
        {
            using var bookkeeping = db.CommitLocally();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            (await SettingAsync(db)).ShouldBe("local", "the bookkeeping's own transaction commits on this server alone");
            await transaction.CommitAsync(Ct);
        }

        (await FreshAsync()).ShouldBe(before, "after a transaction that committed locally");

        await using (var db = Context())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            using (db.CommitLocally())
            {
                (await SettingAsync(db)).ShouldBe("local");
            }

            await db.Database.ExecuteSqlAsync($"DELETE FROM platform.cluster_entries WHERE key = {key}", Ct);
            await transaction.CommitAsync(Ct);
        }

        (await FreshAsync()).ShouldBe(before, "after a transaction made to commit locally once begun");
    }

    /// <summary><c>synchronous_commit</c> as the context's connection has it now.</summary>
    private static async Task<string> SettingAsync(HospitalDbContext db) =>
        await db.Database.SqlQueryRaw<string>("SELECT current_setting('synchronous_commit') AS \"Value\"").SingleAsync(Ct);
}
