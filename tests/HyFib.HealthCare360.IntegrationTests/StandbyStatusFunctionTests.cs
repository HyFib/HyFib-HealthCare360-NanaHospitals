using System.Diagnostics.CodeAnalysis;
using HyFib.HealthCare360.Platform.Persistence;
using Npgsql;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Code review 2026-12-02, DL-12: hospitals set up between 14 November and 1 December 2026 have the status function
/// Enable-HC360Replication.ps1 made then, without <c>sync_state</c>. HC360 cannot tell through it whether the standby
/// confirms saves, but it still reads whether one streams, which is what clears the saves counted as on the primary alone.
/// The function is made in a transaction of the test's own, rolled back, so nothing else on the shared server meets it.
/// </summary>
public sealed class StandbyStatusFunctionTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Through_the_status_function_made_before_sync_state_whether_a_standby_streams_is_still_read()
    {
        await using var connection = new NpgsqlConnection(server.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await ExecuteAsync(connection, transaction, OlderStatusFunctionSql);

        var state = await StrictReplication.ReadAsync(connection, Ct);

        state.Confirming.ShouldBeNull("it does not say whether a standby confirms saves");
        state.Streaming.ShouldBe(false, "it says whether one streams: none does here");
        await transaction.RollbackAsync(Ct);
    }

    // As Enable-HC360Replication.ps1 made it from 14 November 2026 (Get-ReplicationStatusSql then): no sync_state.
    private const string OlderStatusFunctionSql = """
        CREATE FUNCTION public.hc360_replication_status()
        RETURNS TABLE (application_name text, state text, replay_lag_seconds double precision, flush_lag_seconds double precision, replay_behind_bytes bigint, reply_time timestamptz)
        LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp
        AS $hc360$
            SELECT r.application_name::text, r.state::text, extract(epoch FROM r.replay_lag)::float8, extract(epoch FROM r.flush_lag)::float8,
                   pg_wal_lsn_diff(pg_current_wal_lsn(), r.replay_lsn)::bigint, r.reply_time
            FROM pg_stat_replication r
            WHERE r.application_name LIKE 'hc360\_%'
        $hc360$
        """;

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The test's own statement, run as the test database's superuser.")]
    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
