using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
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

        // A transaction begun once the context commits locally: it commits locally, and the setting goes with it.
        await using (var db = Context())
        {
            using var bookkeeping = db.CommitLocally();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            (await SettingAsync(db)).ShouldBe("local", "the bookkeeping's own transaction commits on this server alone");
            await db.Database.ExecuteSqlAsync($"DELETE FROM platform.cluster_entries WHERE key = {key}", Ct);
            await transaction.CommitAsync(Ct);
        }

        (await FreshAsync()).ShouldBe(before, "after a transaction that committed locally");
    }

    /// <summary>
    /// Review of PR #442: within a transaction open already, committing locally would last to the transaction's end, and a
    /// save of patient data made in it after the bookkeeping would not wait for the standby. It is refused, and the
    /// transaction goes on waiting for the standby.
    /// </summary>
    [Fact]
    public async Task Committing_locally_is_refused_within_a_transaction_open_already()
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);

        Should.Throw<InvalidOperationException>(() => db.CommitLocally());

        db.CommitsLocally.ShouldBeFalse();
        (await SettingAsync(db)).ShouldNotBe("local");
    }

    /// <summary>
    /// Review of PR #442: a statement wrapped in a transaction of its own whose reader broke is rolled back, and nothing is
    /// thrown from the reader's close over the failure that broke it.
    /// </summary>
    [Fact]
    public async Task A_wrapped_statement_whose_reader_breaks_is_rolled_back_without_hiding_the_failure()
    {
        var key = "test:commit-locally-broken:" + Guid.NewGuid().ToString("N");
        var interceptor = new StandbyModeInterceptor(new StandbyMode(TimeProvider.System));
        await using var connection = new NpgsqlConnection(server.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        // Rows enough that most are still on their way when the connection ends: the reader's close has to read them.
        await using var command = new NpgsqlCommand(
            "INSERT INTO platform.cluster_entries (key, count, expires_at) SELECT @key || g, 1, now() + interval '5 minutes' FROM generate_series(1, 200000) g RETURNING key",
            connection);
        command.Parameters.AddWithValue("key", key);
        interceptor.Wrap(command, await StandbyModeInterceptor.BeginLocalAsync(connection, Ct));
        var reader = await command.ExecuteReaderAsync(Ct);
        (await reader.ReadAsync(Ct)).ShouldBeTrue();

        // The server ends the connection while the reader is open: its close fails, as on a network cut.
        await using (var admin = new NpgsqlConnection(server.DatabaseConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var kill = new NpgsqlCommand("SELECT pg_terminate_backend(@pid)", admin);
            kill.Parameters.AddWithValue("pid", connection.ProcessID);
            await kill.ExecuteScalarAsync(Ct);
        }

        await Should.NotThrowAsync(async () => await interceptor.CloseAndCommitAsync(command, reader));

        await using var check = new NpgsqlConnection(server.DatabaseConnectionString);
        await check.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM platform.cluster_entries WHERE starts_with(key, @key)", check);
        count.Parameters.AddWithValue("key", key);
        ((long)(await count.ExecuteScalarAsync(Ct))!).ShouldBe(0L, "the statement was not committed");
    }

    /// <summary>Review of PR #442: a transaction whose <c>SET LOCAL</c> fails is not left open on the connection.</summary>
    [Fact]
    public async Task A_transaction_whose_local_commit_setting_fails_is_rolled_back()
    {
        await using var connection = new NpgsqlConnection(server.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        var failing = new FailingSetConnection(connection);

        await Should.ThrowAsync<InvalidOperationException>(async () => await StandbyModeInterceptor.BeginLocalAsync(failing, Ct));
        Should.Throw<InvalidOperationException>(() => StandbyModeInterceptor.BeginLocal(failing));

        // No transaction stayed open: the connection begins one again.
        await using var next = await connection.BeginTransactionAsync(Ct);
        await next.RollbackAsync(Ct);
    }

    /// <summary>A connection whose transactions are real, and whose every statement fails, as a <c>SET LOCAL</c> cut off would.</summary>
    private sealed class FailingSetConnection(NpgsqlConnection inner) : DbConnection
    {
        [AllowNull]
        public override string ConnectionString
        {
            get => inner.ConnectionString;
            set => throw new NotSupportedException();
        }

        public override string Database => inner.Database;

        public override string DataSource => inner.DataSource;

        public override string ServerVersion => inner.ServerVersion;

        public override ConnectionState State => inner.State;

        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();

        public override void Close() => inner.Close();

        public override void Open() => inner.Open();

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => inner.BeginTransaction(isolationLevel);

        protected override DbCommand CreateDbCommand() => new FailingCommand();
    }

    private sealed class FailingCommand : DbCommand
    {
        [AllowNull]
        public override string CommandText { get; set; } = string.Empty;

        public override int CommandTimeout { get; set; }

        public override CommandType CommandType { get; set; }

        public override bool DesignTimeVisible { get; set; }

        public override UpdateRowSource UpdatedRowSource { get; set; }

        protected override DbConnection? DbConnection { get; set; }

        protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException();

        protected override DbTransaction? DbTransaction { get; set; }

        public override void Cancel()
        {
        }

        public override int ExecuteNonQuery() => throw new InvalidOperationException("The statement was cut off.");

        public override object ExecuteScalar() => throw new NotSupportedException();

        public override void Prepare()
        {
        }

        protected override DbParameter CreateDbParameter() => throw new NotSupportedException();

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new NotSupportedException();
    }

    /// <summary><c>synchronous_commit</c> as the context's connection has it now.</summary>
    private static async Task<string> SettingAsync(HospitalDbContext db) =>
        await db.Database.SqlQueryRaw<string>("SELECT current_setting('synchronous_commit') AS \"Value\"").SingleAsync(Ct);
}
