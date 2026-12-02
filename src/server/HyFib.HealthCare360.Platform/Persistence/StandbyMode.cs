using System.Data.Common;
using System.Globalization;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Networking;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Persistence;

/// <summary>
/// Whether saves wait for the warm standby (strict replication, SRS DED-20), and whether one confirms them now: what
/// <see cref="StandbyMode"/> decides from. Enable-HC360Replication.ps1 -Synchronous names the standby in PostgreSQL's
/// <c>synchronous_standby_names</c> and records <c>hc360.strict_replication = on</c> in the hospital database;
/// -Asynchronous empties the first and keeps the second, and so does a failover until a new standby streams.
/// </summary>
/// <param name="Strict">
/// PostgreSQL makes every save of HC360's wait for a standby: <c>synchronous_standby_names</c> names one, and HC360's
/// sessions ask to wait for it (<c>synchronous_commit</c> on, remote_write or remote_apply, not local or off).
/// </param>
/// <param name="Intended">The hospital database says replication should be strict.</param>
/// <param name="Confirming">
/// A standby confirms saves now (its <c>sync_state</c> sync or quorum, streaming); null when HC360's account cannot tell:
/// the function Enable-HC360Replication.ps1 makes (<see cref="StandbyReplication.StatusFunction"/>) is missing, or
/// older than <c>sync_state</c>.
/// </param>
/// <param name="Streaming">A standby streams now, confirming saves or not; null when it cannot be told.</param>
/// <param name="Waiting">
/// One of HC360's own saves has waited for the standby longer than <see cref="StandbyMode.WaitingAfter"/>. With the network
/// between the servers cut, PostgreSQL still counts the standby as confirming until it gives up on it
/// (<c>wal_sender_timeout</c>, a minute), while every save waits.
/// </param>
/// <param name="Names">What <c>synchronous_standby_names</c> says, for the messages.</param>
public sealed record StrictReplication(bool Strict, bool Intended, bool? Confirming, bool? Streaming, bool Waiting, string Names)
{
    // pg_db_role_setting, not current_setting: a connection opened before Enable-HC360Replication.ps1 changed the setting,
    // as pooled ones are, keeps the value it opened with. Every account may read it, and the hospital database's own row.
    private const string StateSql = $"""
        SELECT CASE WHEN current_setting('synchronous_commit') IN ('on', 'remote_write', 'remote_apply')
                    THEN current_setting('synchronous_standby_names') ELSE '' END,
               EXISTS (SELECT 1 FROM pg_db_role_setting s
                       WHERE s.setdatabase = (SELECT oid FROM pg_database WHERE datname = current_database()) AND s.setrole = 0
                         AND 'hc360.strict_replication=on' = ANY (s.setconfig)),
               pg_get_function_result(to_regprocedure('{StandbyReplication.StatusFunction}')),
               EXISTS (SELECT 1 FROM pg_stat_activity
                       WHERE wait_event = 'SyncRep' AND usename = current_user AND now() - query_start > make_interval(secs => @waiting))
        """;

    private const string StandbysSql = $"""
        SELECT coalesce(bool_or(r.state = 'streaming' AND r.sync_state IN ('sync', 'quorum')), false), coalesce(bool_or(r.state = 'streaming'), false)
        FROM {StandbyReplication.StatusFunction} r
        """;

    // The function as Enable-HC360Replication.ps1 made it before it gave sync_state (14 November to 1 December 2026): whether
    // a standby streams, though not whether it confirms saves.
    private const string StreamingSql = $"""
        SELECT coalesce(bool_or(r.state = 'streaming'), false)
        FROM {StandbyReplication.StatusFunction} r
        """;

    /// <summary>Saves wait for a standby, and none confirms them: every save waits until one does, however long.</summary>
    public bool SavingPaused => Strict && (Confirming == false || Waiting);

    /// <summary>Replication should be strict, and saves do not wait for a standby: for planned work on it, or after a failover.</summary>
    public bool Suspended => Intended && !Strict;

    /// <summary>Saves wait for a standby, and HC360's account cannot tell whether one confirms them.</summary>
    public bool Unmeasured => Strict && Confirming is null;

    /// <summary>Reads it through <paramref name="connection"/>, which must be open. It writes nothing, so it never waits for a standby.</summary>
    public static async Task<StrictReplication> ReadAsync(DbConnection connection, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        string names;
        bool intended;
        string? statusColumns;
        bool waiting;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = StateSql;
            var after = command.CreateParameter();
            after.ParameterName = "waiting";
            after.Value = StandbyMode.WaitingAfter.TotalSeconds;
            command.Parameters.Add(after);
            await using var reader = await command.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            names = reader.GetString(0).Trim();
            intended = reader.GetBoolean(1);
            statusColumns = reader.IsDBNull(2) ? null : reader.GetString(2);
            waiting = reader.GetBoolean(3);
        }

        bool? confirming = null;
        bool? streaming = null;
        if (Returns(statusColumns, "sync_state"))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = StandbysSql;
            await using var reader = await command.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            confirming = reader.GetBoolean(0);
            streaming = reader.GetBoolean(1);
        }
        else if (Returns(statusColumns, "state"))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = StreamingSql;
            streaming = await command.ExecuteScalarAsync(ct) is true;
        }

        return new StrictReplication(names.Length > 0, intended, confirming, streaming, waiting, names);
    }

    /// <summary>Whether a function's result, as <c>pg_get_function_result</c> gives it (<c>TABLE(name type, …)</c>), has <paramref name="column"/>.</summary>
    internal static bool Returns(string? result, string column) =>
        result is not null && result.Split(['(', ',', ')'], StringSplitOptions.TrimEntries).Any(c => c.StartsWith(column + " ", StringComparison.Ordinal));
}

/// <summary>
/// HC360's standby mode (SRS DED-20, the hospital's decision of 1 December 2026): with replication strict, PostgreSQL
/// confirms a save only once the warm standby has it too, and while none can confirm one (the standby stopped or
/// restarting, the network between the servers down), every save would wait, however long. So HC360 refuses saves of
/// patient data at once, with <see cref="PausedMessage"/>, and every workstation shows it; what only records that
/// someone signed in, viewed a record or was alerted (<see cref="HospitalDbContext.CommitLocally"/>) commits on this
/// server alone and goes on. A save already waiting when the standby went (PostgreSQL commits it here, and says so when
/// the wait is given up) is counted, and System health says how many saves are on this server alone until the standby
/// has them. <see cref="StandbyModeMonitor"/> reads the state every <see cref="Every"/>, on every server.
/// </summary>
public sealed class StandbyMode(TimeProvider time)
{
    /// <summary>How often each server reads whether a standby confirms saves.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    /// <summary>A save that has waited this long for the standby means none confirms: on the hospital network it takes milliseconds.</summary>
    public static readonly TimeSpan WaitingAfter = TimeSpan.FromSeconds(5);

    /// <summary>The problem code of a save refused while saving is paused, which the apps show as standby mode.</summary>
    public const string PausedCode = "saving.paused";

    /// <summary>What a refused save, and every workstation, says while saving is paused.</summary>
    public const string PausedMessage =
        "Saving is paused: the standby server does not confirm saves, so a save now could be lost if this server failed. " +
        "Keep your work on screen and save it again once this message goes. Viewing records goes on. IT has been told.";

    private readonly Lock _lock = new();
    private StrictReplication? _state;
    private DateTimeOffset? _pausedSince;
    private int _savedHereOnly;
    private DateTimeOffset? _savedHereOnlySince;
    private volatile bool _paused;

    /// <summary>Whether saving is paused now: read for every save, so kept apart from the rest.</summary>
    public bool SavingPaused => _paused;

    /// <summary>The state last read; null before the first read.</summary>
    public StrictReplication? State
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    /// <summary>Since when saving is paused; null while it is not.</summary>
    public DateTimeOffset? PausedSince
    {
        get
        {
            lock (_lock)
            {
                return _pausedSince;
            }
        }
    }

    /// <summary>How many saves PostgreSQL committed on this server alone, giving up their wait for the standby, and since when.</summary>
    public (int Count, DateTimeOffset? Since) SavedHereOnly
    {
        get
        {
            lock (_lock)
            {
                return (_savedHereOnly, _savedHereOnlySince);
            }
        }
    }

    /// <summary>
    /// Takes the state just read. Returns true when saving has just paused. Saves on this server alone are counted until a
    /// standby has them: once one streams (PostgreSQL's <c>streaming</c>, which it reaches only once the standby has caught
    /// up with this server) and no save waits for it. Whether it also confirms saves does not matter, nor whether HC360 can
    /// tell (a status function older than <c>sync_state</c>): with saves waiting, as with the network between the servers
    /// cut, PostgreSQL still counts the standby as streaming, and confirming, until it gives up on it.
    /// </summary>
    public bool Update(StrictReplication state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_lock)
        {
            var was = _state?.SavingPaused == true;
            _state = state;
            if (state.SavingPaused && !was)
            {
                _pausedSince = time.GetUtcNow();
            }
            else if (!state.SavingPaused)
            {
                _pausedSince = null;
            }

            if (state.Streaming == true && !state.Waiting)
            {
                _savedHereOnly = 0;
                _savedHereOnlySince = null;
            }

            _paused = state.SavingPaused;
            return state.SavingPaused && !was;
        }
    }

    /// <summary>A save gave up waiting for the standby: PostgreSQL committed it on this server alone.</summary>
    public void RecordSavedHereOnly()
    {
        lock (_lock)
        {
            _savedHereOnly++;
            _savedHereOnlySince ??= time.GetUtcNow();
        }
    }

    /// <summary>The System health warnings of strict replication at <paramref name="now"/>.</summary>
    public IReadOnlyList<HealthWarning> Warnings(DateTimeOffset now)
    {
        StrictReplication? state;
        DateTimeOffset? pausedSince;
        int savedHereOnly;
        DateTimeOffset? savedSince;
        lock (_lock)
        {
            state = _state;
            pausedSince = _pausedSince;
            savedHereOnly = _savedHereOnly;
            savedSince = _savedHereOnlySince;
        }

        var warnings = new List<HealthWarning>();
        if (state is null)
        {
            return warnings;
        }

        if (state.SavingPaused)
        {
            var why = state.Waiting && state.Confirming != false
                ? "saves have waited for it for more than " + WaitingAfter.TotalSeconds.ToString(CultureInfo.InvariantCulture) + " seconds (its network may be cut)"
                : state.Streaming == true ? "it is connected but still catching up" : "it is not connected";
            warnings.Add(new("replication.saving_paused", "critical",
                $"Saving is paused on every workstation since {SystemHealthService.Since(pausedSince ?? now, now)}: replication is strict ({state.Names}), " +
                $"and the standby does not confirm saves: {why}. Viewing records and signing in go on. Start the standby's PostgreSQL service, " +
                "and check the network between the two servers. For planned work on the standby, run Enable-HC360Replication.ps1 -Asynchronous here first, " +
                "and -Synchronous once it streams again."));
        }

        if (savedHereOnly > 0)
        {
            warnings.Add(new("replication.saved_here_only", "critical",
                $"{savedHereOnly} save(s) since {SystemHealthService.Since(savedSince ?? now, now)} are on this server alone: they were waiting for the standby " +
                "when it stopped confirming saves, and PostgreSQL committed them here. The standby receives them once it is back; a failover before then would " +
                "lose them, so do not fail over without listing them (Export-HC360LostWork.ps1) afterwards."));
        }

        if (state.Suspended)
        {
            warnings.Add(new("replication.strict_suspended", "warning",
                "Replication should be strict, but saves do not wait for the standby (Enable-HC360Replication.ps1 -Asynchronous, or a failover): " +
                "what is saved while the standby is away exists on this server alone. Once the standby streams, run Enable-HC360Replication.ps1 -Synchronous here."));
        }

        if (state.Unmeasured)
        {
            warnings.Add(new("replication.strict_unmeasured", "warning",
                "Replication is strict, but HC360's database account cannot see whether the standby confirms saves, so saving pauses only once saves wait. " +
                "Run Enable-HC360Replication.ps1 -StandbyAddress <the standby's address> again on this server, which lets it."));
        }

        return warnings;
    }
}

/// <summary>A save refused while saving is paused (<see cref="StandbyMode"/>): answered 503 with <see cref="StandbyMode.PausedCode"/>.</summary>
public sealed class SavingPausedException() : InvalidOperationException(StandbyMode.PausedMessage);

/// <summary>
/// Reads, every <see cref="StandbyMode.Every"/> on every server, whether a standby confirms saves, so that each refuses
/// saves at once while none does. When saving pauses, the server that runs the jobs tells IT at once, rather than at the
/// next five-minute check (<see cref="SystemHealthAlerts"/>).
/// </summary>
internal sealed class StandbyModeMonitor(
    IServiceScopeFactory scopeFactory, IServiceProvider services, StandbyMode mode, IOptions<PlatformOptions> options, TimeProvider time,
    ILogger<StandbyModeMonitor> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(StandbyMode.Every, time);
        var failing = false;
        do
        {
            try
            {
                var paused = await CheckAsync(stoppingToken);
                failing = false;
                if (paused)
                {
                    logger.LogWarning("Saving is paused: replication is strict and the standby does not confirm saves");
                    if (options.Value.RunsJobs && services.GetService<SystemHealthAlerts>() is { } alerts)
                    {
                        await alerts.CheckAsync(stoppingToken);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The database's own warnings say when it cannot be asked: once in the log, not every two seconds.
                if (!failing)
                {
                    logger.LogWarning(ex, "Whether the standby confirms saves could not be read");
                    failing = true;
                }
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One read: returns true when saving has just paused.</summary>
    internal async Task<bool> CheckAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await db.Database.OpenConnectionAsync(ct);
        var was = mode.SavingPaused;
        var paused = mode.Update(await StrictReplication.ReadAsync(db.Database.GetDbConnection(), ct));
        if (was && !mode.SavingPaused)
        {
            logger.LogInformation("Saving goes on: the standby confirms saves again, or replication is no longer strict");
        }

        return paused;
    }
}

/// <summary>Strict replication's warnings on System health (<see cref="StandbyMode.Warnings"/>).</summary>
internal sealed class StandbyModeWarnings(StandbyMode mode, TimeProvider time) : IHealthWarningSource
{
    public Task<IReadOnlyList<HealthWarning>> WarningsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(mode.Warnings(time.GetUtcNow()));
}
