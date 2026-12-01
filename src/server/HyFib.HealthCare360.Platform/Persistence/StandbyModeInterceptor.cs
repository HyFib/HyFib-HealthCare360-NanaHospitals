using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace HyFib.HealthCare360.Platform.Persistence;

/// <summary>
/// Puts <see cref="StandbyMode"/> into every save of the hospital database:
/// <list type="bullet">
/// <item>while saving is paused, refuses a save of patient data, and a statement that writes, at once
/// (<see cref="SavingPausedException"/>), rather than letting it wait for a standby that does not answer;</item>
/// <item>makes the saves of a context that commits locally (<see cref="HospitalDbContext.CommitLocally"/>) commit on
/// this server alone, without waiting for the standby (<c>synchronous_commit = local</c> on its connection);</item>
/// <item>counts a save PostgreSQL committed on this server alone when its wait for the standby was given up (HC360's
/// command timeout cancels it): PostgreSQL warns from <see cref="SyncRepRoutine"/>, in any language.</item>
/// </list>
/// </summary>
public sealed class StandbyModeInterceptor(StandbyMode mode) : ISaveChangesInterceptor, IDbConnectionInterceptor, IDbCommandInterceptor
{
    /// <summary>The PostgreSQL function that warns when a save's wait for the standby is given up.</summary>
    public const string SyncRepRoutine = "SyncRepWaitForLSN";

    /// <summary>What makes a connection's saves commit on this server alone (<see cref="HospitalDbContext.CommitLocally"/>).</summary>
    internal const string CommitLocallySql = "SET synchronous_commit = local";

    // ---------------------------------------------------------------- saves
    public InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        RefuseWhilePaused(eventData.Context);
        return result;
    }

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        RefuseWhilePaused(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void RefuseWhilePaused(Microsoft.EntityFrameworkCore.DbContext? context)
    {
        if (mode.SavingPaused && context is HospitalDbContext { CommitsLocally: false } && context.ChangeTracker.HasChanges())
        {
            throw new SavingPausedException();
        }
    }

    // ---------------------------------------------------------------- statements outside SaveChanges (ExecuteUpdate, SQL)
    public InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        RefuseWriteWhilePaused(command, eventData.Context);
        return result;
    }

    public ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        RefuseWriteWhilePaused(command, eventData.Context);
        return ValueTask.FromResult(result);
    }

    public InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        RefuseWriteWhilePaused(command, eventData.Context);
        return result;
    }

    public ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        RefuseWriteWhilePaused(command, eventData.Context);
        return ValueTask.FromResult(result);
    }

    public InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        RefuseWriteWhilePaused(command, eventData.Context);
        return result;
    }

    public ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        RefuseWriteWhilePaused(command, eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void RefuseWriteWhilePaused(DbCommand command, Microsoft.EntityFrameworkCore.DbContext? context)
    {
        if (mode.SavingPaused && context is HospitalDbContext { CommitsLocally: false } && Writes(command.CommandText))
        {
            throw new SavingPausedException();
        }
    }

    /// <summary>
    /// Whether <paramref name="sql"/> writes rows: it starts, past blanks and comments, with INSERT, UPDATE, DELETE, MERGE or
    /// TRUNCATE. A query, a lock or a sequence's next number does not wait for the standby while nothing else is written.
    /// </summary>
    internal static bool Writes(string? sql)
    {
        var text = (sql ?? string.Empty).AsSpan();
        while (true)
        {
            text = text.TrimStart();
            if (text.StartsWith("--", StringComparison.Ordinal))
            {
                var end = text.IndexOf('\n');
                text = end < 0 ? [] : text[(end + 1)..];
            }
            else if (text.StartsWith("/*", StringComparison.Ordinal))
            {
                var end = text.IndexOf("*/", StringComparison.Ordinal);
                text = end < 0 ? [] : text[(end + 2)..];
            }
            else
            {
                break;
            }
        }

        var length = 0;
        while (length < text.Length && char.IsAsciiLetter(text[length]))
        {
            length++;
        }

        var word = text[..length];
        return word.Equals("INSERT", StringComparison.OrdinalIgnoreCase) || word.Equals("UPDATE", StringComparison.OrdinalIgnoreCase)
            || word.Equals("DELETE", StringComparison.OrdinalIgnoreCase) || word.Equals("MERGE", StringComparison.OrdinalIgnoreCase)
            || word.Equals("TRUNCATE", StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- connections
    public DbConnection ConnectionCreated(ConnectionCreatedEventData eventData, DbConnection result)
    {
        if (result is NpgsqlConnection connection)
        {
            connection.Notice += OnNotice;
        }

        return result;
    }

    public void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        if (eventData.Context is HospitalDbContext { CommitsLocally: true })
        {
            using var command = connection.CreateCommand();
            command.CommandText = CommitLocallySql;
            command.ExecuteNonQuery();
        }
    }

    public async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is HospitalDbContext { CommitsLocally: true })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = CommitLocallySql;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private void OnNotice(object sender, NpgsqlNoticeEventArgs e)
    {
        if (string.Equals(e.Notice.Routine, SyncRepRoutine, StringComparison.Ordinal))
        {
            mode.RecordSavedHereOnly();
        }
    }
}
