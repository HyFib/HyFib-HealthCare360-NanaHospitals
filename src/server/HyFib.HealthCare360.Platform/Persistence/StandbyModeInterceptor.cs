using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace HyFib.HealthCare360.Platform.Persistence;

/// <summary>
/// Puts <see cref="StandbyMode"/> into every save of the hospital database:
/// <list type="bullet">
/// <item>while saving is paused, refuses a save of patient data, and a statement that writes, at once
/// (<see cref="SavingPausedException"/>), rather than letting it wait for a standby that does not answer;</item>
/// <item>makes the saves of a context that commits locally (<see cref="HospitalDbContext.CommitLocally"/>) commit on
/// this server alone, without waiting for the standby: <c>SET LOCAL synchronous_commit = local</c> in each transaction it
/// begins, in one EF Core begins for each of its saves, and in one begun here around each statement that writes outside a
/// transaction (ExecuteUpdate, ExecuteDelete, SQL). Never on the connection itself: a pooler that hands server connections
/// from transaction to transaction (PgBouncer's transaction pooling) would carry the setting on to the next client's
/// transaction, a save of patient data among them, which would then not wait for the standby;</item>
/// <item>counts a save PostgreSQL committed on this server alone when its wait for the standby was given up (HC360's
/// command timeout cancels it): PostgreSQL warns from <see cref="SyncRepRoutine"/>, in any language.</item>
/// </list>
/// </summary>
public sealed class StandbyModeInterceptor(StandbyMode mode, ILogger<StandbyModeInterceptor>? logger = null)
    : ISaveChangesInterceptor, IDbConnectionInterceptor, IDbCommandInterceptor, IDbTransactionInterceptor
{
    /// <summary>The PostgreSQL function that warns when a save's wait for the standby is given up.</summary>
    public const string SyncRepRoutine = "SyncRepWaitForLSN";

    /// <summary>
    /// What makes a transaction commit on this server alone (<see cref="HospitalDbContext.CommitLocally"/>): for that
    /// transaction only, so nothing of it stays on the connection.
    /// </summary>
    internal const string CommitLocallySql = "SET LOCAL synchronous_commit = local";

    // The saves made to begin a transaction (the context's own behaviour before), and the transactions begun here around a
    // statement, until it ends.
    private readonly ConditionalWeakTable<DbContext, StrongBox<AutoTransactionBehavior>> _forcedTransactions = [];
    private readonly ConditionalWeakTable<DbCommand, DbTransaction> _wrapped = [];
    private readonly ILogger _logger = logger ?? NullLogger<StandbyModeInterceptor>.Instance;

    // ---------------------------------------------------------------- saves
    public InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        RefuseWhilePaused(eventData.Context);
        ForceTransaction(eventData.Context);
        return result;
    }

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        RefuseWhilePaused(eventData.Context);
        ForceTransaction(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        RestoreTransactionBehavior(eventData.Context);
        return result;
    }

    public ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        RestoreTransactionBehavior(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public void SaveChangesFailed(DbContextErrorEventData eventData) => RestoreTransactionBehavior(eventData.Context);

    public Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        RestoreTransactionBehavior(eventData.Context);
        return Task.CompletedTask;
    }

    public void SaveChangesCanceled(DbContextEventData eventData) => RestoreTransactionBehavior(eventData.Context);

    public Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        RestoreTransactionBehavior(eventData.Context);
        return Task.CompletedTask;
    }

    private void RefuseWhilePaused(DbContext? context)
    {
        if (mode.SavingPaused && context is HospitalDbContext { CommitsLocally: false } && context.ChangeTracker.HasChanges())
        {
            throw new SavingPausedException();
        }
    }

    /// <summary>
    /// A save of a context that commits locally, outside a transaction, gets one of EF Core's own (a single statement would
    /// otherwise run without), which <see cref="TransactionStarted"/> makes commit locally.
    /// </summary>
    private void ForceTransaction(DbContext? context)
    {
        if (context is HospitalDbContext { CommitsLocally: true } local && local.Database.CurrentTransaction is null
            && local.Database.AutoTransactionBehavior != AutoTransactionBehavior.Always)
        {
            _forcedTransactions.AddOrUpdate(local, new StrongBox<AutoTransactionBehavior>(local.Database.AutoTransactionBehavior));
            local.Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
        }
    }

    private void RestoreTransactionBehavior(DbContext? context)
    {
        if (context is not null && _forcedTransactions.TryGetValue(context, out var before))
        {
            _forcedTransactions.Remove(context);
            context.Database.AutoTransactionBehavior = before.Value;
        }
    }

    // ---------------------------------------------------------------- transactions
    public DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        CommitLocallyIn(eventData.Context, connection, result);
        return result;
    }

    public async ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        await CommitLocallyInAsync(eventData.Context, connection, result, cancellationToken);
        return result;
    }

    // A transaction of the caller's own, given to the context (UseTransaction): as one it begins.
    public DbTransaction TransactionUsed(DbConnection connection, TransactionEventData eventData, DbTransaction result)
    {
        CommitLocallyIn(eventData.Context, connection, result);
        return result;
    }

    public async ValueTask<DbTransaction> TransactionUsedAsync(
        DbConnection connection, TransactionEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        await CommitLocallyInAsync(eventData.Context, connection, result, cancellationToken);
        return result;
    }

    private static void CommitLocallyIn(DbContext? context, DbConnection connection, DbTransaction transaction)
    {
        if (context is HospitalDbContext { CommitsLocally: true })
        {
            using var command = LocalCommitCommand(connection, transaction);
            command.ExecuteNonQuery();
        }
    }

    private static async ValueTask CommitLocallyInAsync(DbContext? context, DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken)
    {
        if (context is HospitalDbContext { CommitsLocally: true })
        {
            await using var command = LocalCommitCommand(connection, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static DbCommand LocalCommitCommand(DbConnection connection, DbTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = CommitLocallySql;
        return command;
    }

    // ---------------------------------------------------------------- statements outside SaveChanges (ExecuteUpdate, SQL)
    public InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Prepare(command, eventData.Context);
        return result;
    }

    public async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(command, eventData.Context, cancellationToken);
        return result;
    }

    public int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        Commit(command);
        return result;
    }

    public async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        await CommitAsync(command, cancellationToken);
        return result;
    }

    public InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Prepare(command, eventData.Context);
        return result;
    }

    public async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(command, eventData.Context, cancellationToken);
        return result;
    }

    // A statement read through a reader (INSERT … RETURNING) commits once its reader is closed: first, as a connection takes
    // nothing else while a reader is open on it. PostgreSQL ran the whole statement before its first row came, so a reader
    // left before its end commits too, as the statement would have outside a transaction.
    public InterceptionResult DataReaderClosing(DbCommand command, DataReaderClosingEventData eventData, InterceptionResult result)
    {
        CloseAndCommit(command, eventData.DataReader);
        return result;
    }

    public async ValueTask<InterceptionResult> DataReaderClosingAsync(DbCommand command, DataReaderClosingEventData eventData, InterceptionResult result)
    {
        await CloseAndCommitAsync(command, eventData.DataReader);
        return result;
    }

    public InterceptionResult DataReaderDisposing(DbCommand command, DataReaderDisposingEventData eventData, InterceptionResult result)
    {
        CloseAndCommit(command, eventData.DataReader);
        return result;
    }

    /// <summary>
    /// Closes the reader of a statement wrapped here, then commits it. A reader that cannot be closed (the connection broke
    /// while it was read) rolls the statement back, logged, and throws nothing: this runs as the reader is disposed, often
    /// while the failure that broke it is on its way to the caller, which must be what the caller sees. A commit that fails
    /// after a clean close is thrown: the caller must not take the write for saved.
    /// </summary>
    internal void CloseAndCommit(DbCommand command, DbDataReader reader)
    {
        if (!_wrapped.TryGetValue(command, out _))
        {
            return;
        }

        try
        {
            reader.Close();
        }
        catch (Exception e)
        {
            RollBack(command, e);
            return;
        }

        Commit(command);
    }

    internal async ValueTask CloseAndCommitAsync(DbCommand command, DbDataReader reader)
    {
        if (!_wrapped.TryGetValue(command, out _))
        {
            return;
        }

        try
        {
            await reader.CloseAsync();
        }
        catch (Exception e)
        {
            RollBack(command, e);
            return;
        }

        await CommitAsync(command, CancellationToken.None);
    }

    private void RollBack(DbCommand command, Exception e)
    {
        _logger.LogWarning(e, "A bookkeeping statement read through a reader could not be read to its end; it is rolled back");
        try
        {
            // Disposed uncommitted, it rolls back; on a broken connection there is nothing left to roll back.
            Unwrap(command)?.Dispose();
        }
        catch (Exception disposing)
        {
            _logger.LogWarning(disposing, "Rolling back a bookkeeping statement whose reader broke failed too");
        }
    }

    public InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Prepare(command, eventData.Context);
        return result;
    }

    public async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        await PrepareAsync(command, eventData.Context, cancellationToken);
        return result;
    }

    public object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        Commit(command);
        return result;
    }

    public async ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
    {
        await CommitAsync(command, cancellationToken);
        return result;
    }

    public void CommandFailed(DbCommand command, CommandErrorEventData eventData) => Unwrap(command)?.Dispose();

    public async Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        // Disposed uncommitted, it rolls back.
        if (Unwrap(command) is { } transaction)
        {
            await transaction.DisposeAsync();
        }
    }

    public void CommandCanceled(DbCommand command, CommandEndEventData eventData) => Unwrap(command)?.Dispose();

    public async Task CommandCanceledAsync(DbCommand command, CommandEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (Unwrap(command) is { } transaction)
        {
            await transaction.DisposeAsync();
        }
    }

    /// <summary>Refuses a write while saving is paused; begins a transaction that commits locally around one that needs it.</summary>
    private void Prepare(DbCommand command, DbContext? context)
    {
        RefuseWriteWhilePaused(command, context);
        if (NeedsLocalTransaction(command, context))
        {
            Wrap(command, BeginLocal(command.Connection!));
        }
    }

    private async ValueTask PrepareAsync(DbCommand command, DbContext? context, CancellationToken cancellationToken)
    {
        RefuseWriteWhilePaused(command, context);
        if (NeedsLocalTransaction(command, context))
        {
            Wrap(command, await BeginLocalAsync(command.Connection!, cancellationToken));
        }
    }

    /// <summary>
    /// A transaction that commits locally. One whose <c>SET LOCAL</c> fails, or is cancelled, is rolled back at once rather
    /// than left open on the connection, unknown to EF Core, for the statements after.
    /// </summary>
    internal static DbTransaction BeginLocal(DbConnection connection)
    {
        var transaction = connection.BeginTransaction();
        try
        {
            using var local = LocalCommitCommand(connection, transaction);
            local.ExecuteNonQuery();
            return transaction;
        }
        catch
        {
            transaction.Dispose();
            throw;
        }
    }

    internal static async ValueTask<DbTransaction> BeginLocalAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await using var local = LocalCommitCommand(connection, transaction);
            await local.ExecuteNonQueryAsync(cancellationToken);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private void Commit(DbCommand command)
    {
        if (Unwrap(command) is { } transaction)
        {
            using (transaction)
            {
                transaction.Commit();
            }
        }
    }

    private async ValueTask CommitAsync(DbCommand command, CancellationToken cancellationToken)
    {
        if (Unwrap(command) is { } transaction)
        {
            await using (transaction)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
    }

    /// <summary>A statement that writes, of a context that commits locally, run outside any transaction: one is begun around it.</summary>
    private static bool NeedsLocalTransaction(DbCommand command, DbContext? context) =>
        context is HospitalDbContext { CommitsLocally: true } local && local.Database.CurrentTransaction is null
        && command.Transaction is null && command.Connection is not null && Writes(command.CommandText);

    internal void Wrap(DbCommand command, DbTransaction transaction)
    {
        command.Transaction = transaction;
        _wrapped.AddOrUpdate(command, transaction);
    }

    private DbTransaction? Unwrap(DbCommand command)
    {
        if (_wrapped.TryGetValue(command, out var transaction))
        {
            _wrapped.Remove(command);
            return transaction;
        }

        return null;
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

    private void OnNotice(object sender, NpgsqlNoticeEventArgs e)
    {
        if (string.Equals(e.Notice.Routine, SyncRepRoutine, StringComparison.Ordinal))
        {
            mode.RecordSavedHereOnly();
        }
    }
}
