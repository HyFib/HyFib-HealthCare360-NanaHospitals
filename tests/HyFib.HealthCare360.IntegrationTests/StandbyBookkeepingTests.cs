using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Jobs;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Code review 2026-12-02, DL-4, DL-5 and DL-9: while saving is paused for the standby (replication strict, and no standby
/// confirming saves), what only keeps the server's own books commits on this server at once, as sign-ins and read audits
/// do. The shared store of counts and one-time claims (a sign-in's attempts, a job's turn) no longer waits for the standby
/// up to the command's timeout; a backup starts, is recorded, and runs; and the audit and IT on-call's SMS of a network
/// cable pulled, often why the standby is away, are kept. On a real PostgreSQL told to make every save wait for a standby
/// that never connects, set up as StandbyModeTests sets it up; every other connection keeps not waiting.
/// </summary>
public sealed class StandbyBookkeepingTests
{
    private const string OnCallPhone = "+919800000171";

    /// <summary>Far longer than any of these takes, far shorter than the 60 seconds a statement waiting for the standby is given.</summary>
    private static readonly TimeSpan PromptlyEnough = TimeSpan.FromSeconds(20);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task While_saving_is_paused_the_servers_own_bookkeeping_goes_on()
    {
        await using var hospital = new HospitalServer(sessionOptions: "-c synchronous_commit=on");
        await hospital.InitializeAsync();
        var mode = hospital.Services.GetRequiredService<StandbyMode>();
        await using (var scope = hospital.Services.CreateAsyncScope())
        {
            // A setting is no bookkeeping: set while saves are taken.
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync("alerts.oncallPhone", OnCallPhone, cancellationToken: Ct);
        }

        var database = new NpgsqlConnectionStringBuilder(hospital.DatabaseConnectionString).Database!;
        await using var superuser = new NpgsqlConnection(hospital.DatabaseConnectionString);
        await superuser.OpenAsync(Ct);
        try
        {
            await ExecuteAsync(superuser, StatusFunctionSql);
            await ExecuteAsync(superuser, "ALTER SYSTEM SET synchronous_commit = 'local'");
            await ExecuteAsync(superuser, "ALTER SYSTEM SET synchronous_standby_names = 'FIRST 1 (hc360_never_connects)'");
            await ExecuteAsync(superuser, "SELECT pg_reload_conf()");
            await ExecuteAsync(superuser, $"ALTER DATABASE \"{database}\" SET hc360.strict_replication = 'on'");
            await WaitUntilAsync(() => mode.SavingPaused, "saving pauses within seconds of no standby confirming saves");

            // DL-5: the cluster store's statements are Npgsql's own; they commit here at once rather than wait for the standby.
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct))
            {
                limit.CancelAfter(PromptlyEnough);
                var store = hospital.Services.GetRequiredService<IClusterStore>();
                var watch = Stopwatch.StartNew();
                (await store.IncrementAsync("rate:standby-bookkeeping", TimeSpan.FromMinutes(5), limit.Token)).Count.ShouldBe(1);
                (await store.TryAddAsync("job:standby-bookkeeping", TimeSpan.FromMinutes(5), limit.Token)).ShouldBeTrue("a job's turn is claimed");
                (await store.TryAddAsync("job:standby-bookkeeping", TimeSpan.FromMinutes(5), limit.Token)).ShouldBeFalse("once");
                await store.RemoveAsync("rate:standby-bookkeeping", limit.Token);
                (await store.GetCountAsync("rate:standby-bookkeeping", limit.Token)).ShouldBe(0);
                watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10), "each commits here at once");
            }

            // DL-4: a backup starts and is recorded, with its audit entry. Where the tests run without PostgreSQL's client tools
            // (pg_dump), the backup itself fails: recorded, audited and told all the same, which is what a refusal never was.
            BackupRunDto backup;
            await using (var scope = hospital.Services.CreateAsyncScope())
            {
                backup = await scope.ServiceProvider.GetRequiredService<BackupService>().RunAsync(BackupKind.Manual, null, Ct);
            }

            backup.CompletedAt.ShouldNotBeNull();
            (backup.Error ?? string.Empty).ShouldNotContain(StandbyMode.PausedMessage);
            await using (var scope = hospital.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                (await db.Set<BackupRun>().SingleAsync(r => r.Id == backup.Id, Ct)).Status.ShouldBe(backup.Status, "in the backup history");
                var action = backup.Status == BackupStatus.Succeeded ? "backup.succeeded" : "backup.failed";
                (await db.Set<AuditEvent>().AnyAsync(e => e.Action == action && e.OccurredAt >= backup.StartedAt, Ct)).ShouldBeTrue("and the audit trail");
                if (backup.Status == BackupStatus.Failed)
                {
                    (await db.Set<UserNotification>().AnyAsync(n => n.Title == "Backup failed" && n.CreatedAt >= backup.StartedAt, Ct))
                        .ShouldBeTrue("the administrators are told");
                }
            }

            // DL-9: a network cable pulled is audited, and IT on-call's SMS is queued with it.
            var pulledAt = DateTimeOffset.UtcNow;
            var monitor = ActivatorUtilities.CreateInstance<WifiMonitor>(hospital.Services);
            await monitor.PersistAsync(null, pulledAt,
                [new WifiEvent(pulledAt, WifiEventKind.CableDisconnected, "The server's network cable Ethernet is out.") { Cables = ["Ethernet"] }], Ct);
            await using (var scope = hospital.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                (await db.Set<AuditEvent>().AnyAsync(e => e.Action == "network.cable_disconnected" && e.OccurredAt >= pulledAt.AddSeconds(-1), Ct))
                    .ShouldBeTrue("the cable's loss is in the audit trail");
                (await db.Set<NotificationLog>().AnyAsync(l => l.TemplateKey == "system.alert" && l.Channel == NotificationChannel.Sms && l.CreatedAt >= pulledAt.AddSeconds(-1), Ct))
                    .ShouldBeTrue("IT on-call's SMS is queued, to go as soon as it can");
            }

            mode.SavingPaused.ShouldBeTrue("all of it while saving was paused");
        }
        finally
        {
            await ExecuteAsync(superuser, "ALTER SYSTEM RESET synchronous_standby_names");
            await ExecuteAsync(superuser, "ALTER SYSTEM RESET synchronous_commit");
            await ExecuteAsync(superuser, "SELECT pg_reload_conf()");
            await ExecuteAsync(superuser, $"ALTER DATABASE \"{database}\" RESET hc360.strict_replication");
        }
    }

    // The function Enable-HC360Replication.ps1 makes (Get-ReplicationStatusSql), here as the test database's superuser.
    private const string StatusFunctionSql = """
        CREATE FUNCTION public.hc360_replication_status()
        RETURNS TABLE (application_name text, state text, replay_lag_seconds double precision, flush_lag_seconds double precision, replay_behind_bytes bigint, reply_time timestamptz, sync_state text)
        LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp
        AS $hc360$
            SELECT r.application_name::text, r.state::text, extract(epoch FROM r.replay_lag)::float8, extract(epoch FROM r.flush_lag)::float8,
                   pg_wal_lsn_diff(pg_current_wal_lsn(), r.replay_lsn)::bigint, r.reply_time, r.sync_state::text
            FROM pg_stat_replication r
            WHERE r.application_name LIKE 'hc360\_%'
        $hc360$
        """;

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, what);
            await Task.Delay(200, Ct);
        }
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The test's own statements, run as the test database's superuser.")]
    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
