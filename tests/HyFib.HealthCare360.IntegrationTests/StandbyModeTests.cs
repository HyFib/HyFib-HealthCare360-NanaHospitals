using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Server;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Strict replication's standby mode (SRS DED-20, the hospital's decision of 1 December 2026), on a real PostgreSQL told to
/// make every save wait for a standby that never connects, as when the warm standby is stopped: every save would wait for
/// ever. A server of the test's own, whose sessions wait for the standby as a strict server's do, must within seconds
/// refuse saves of patient data at once with the standby mode message, and let signing in, viewing a record (its read
/// audit) and System health go on; it must count a save that was waiting and that PostgreSQL then committed on this server
/// alone; and once replication is no longer strict, take saves again and warn that it should be. Every other connection
/// to the PostgreSQL keeps not waiting (synchronous_commit local by default for the test's span), the shared test server's
/// among them.
/// </summary>
public sealed class StandbyModeTests
{
    private const string Patients = "/api/v1/patients";
    private const string Health = "/api/v1/admin/system/health";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task While_no_standby_confirms_saves_patient_data_is_refused_at_once_and_signing_in_and_viewing_go_on()
    {
        await using var hospital = new HospitalServer(sessionOptions: "-c synchronous_commit=on");
        await hospital.InitializeAsync();
        var mode = hospital.Services.GetRequiredService<StandbyMode>();
        var frontOffice = await hospital.SignInAsync(Users.FrontOffice);
        var registered = await frontOffice.PostAsync<PatientCreated>(Patients, Registration());

        var database = new NpgsqlConnectionStringBuilder(hospital.DatabaseConnectionString).Database!;
        await using var superuser = new NpgsqlConnection(hospital.DatabaseConnectionString);
        await superuser.OpenAsync(Ct);
        try
        {
            // As Enable-HC360Replication.ps1 -Synchronous leaves it, with the standby away: no row in the function's answer.
            await ExecuteAsync(superuser, StatusFunctionSql);
            await ExecuteAsync(superuser, "ALTER SYSTEM SET synchronous_commit = 'local'");
            await ExecuteAsync(superuser, "ALTER SYSTEM SET synchronous_standby_names = 'FIRST 1 (hc360_never_connects)'");
            await ExecuteAsync(superuser, "SELECT pg_reload_conf()");
            await ExecuteAsync(superuser, $"ALTER DATABASE \"{database}\" SET hc360.strict_replication = 'on'");

            await WaitUntilAsync(() => mode.SavingPaused, "saving pauses within seconds of no standby confirming saves");
            mode.State.ShouldNotBeNull().Strict.ShouldBeTrue();

            // IT is told at once, not at the next five-minute check: the alert, and its messages, are recorded though saving
            // is paused.
            await WaitUntilAsync(async () =>
            {
                await using var scope = hospital.Services.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AlertIncident>()
                    .AnyAsync(i => i.Code == "replication.saving_paused" && i.ToldAt != null, Ct);
            }, "the alert that saving is paused is recorded, and told, at once");

            // A save of patient data is refused at once, with the message every workstation shows, and nothing is saved.
            var watch = Stopwatch.StartNew();
            using (var refused = await frontOffice.SendRawAsync(HttpMethod.Post, Patients, Registration()))
            {
                watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(15), "refused at once, not left waiting for the standby");
                refused.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
                var problem = (await refused.Content.ReadFromJsonAsync<JsonObject>(Ct)).ShouldNotBeNull();
                problem["code"]?.GetValue<string>().ShouldBe(StandbyMode.PausedCode);
                problem["detail"]?.GetValue<string>().ShouldBe(StandbyMode.PausedMessage);
                refused.Headers.RetryAfter.ShouldNotBeNull();
            }

            // Signing in, and viewing a record, go on: they only record that someone did so, which commits here at once.
            var viewedFrom = DateTimeOffset.UtcNow.AddSeconds(-1);
            var doctor = await hospital.SignInAsync(Users.Doctor);
            (await doctor.GetAsync<PatientDetail>($"{Patients}/{registered.Id}")).Id.ShouldBe(registered.Id);
            await using (var scope = hospital.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                (await db.Set<AuditEvent>().CountAsync(e => e.PatientId == registered.Id && e.Action == "patient.accessed" && e.OccurredAt >= viewedFrom, Ct))
                    .ShouldBe(1, "the read is in the audit trail, though saving is paused");
            }

            // Every workstation learns it from the liveness check it already makes, and System health is critical.
            using (var live = await doctor.SendRawAsync(HttpMethod.Get, "/health/live"))
            {
                live.StatusCode.ShouldBe(HttpStatusCode.OK);
                live.Headers.TryGetValues(ServerComposition.SavingPausedHeader, out var since).ShouldBeTrue("the liveness check says saving is paused");
                DateTimeOffset.Parse(since.Single(), System.Globalization.CultureInfo.InvariantCulture).ShouldBe(mode.PausedSince.ShouldNotBeNull(), TimeSpan.FromSeconds(1));
            }

            var admin = await hospital.SignInAsync(Users.Admin);
            (await admin.GetAsync<SystemHealthReport>(Health)).Warnings.ShouldContain(w => w.Code == "replication.saving_paused" && w.Severity == "critical");

            // A save already waiting when the standby went: PostgreSQL commits it here when its wait is given up, and says so.
            // A row lock takes a transaction id, so its commit waits for the standby; it is a query, so it is not refused.
            // Only this save's wait is watched and given up. The server's own work can be waiting for the standby too (and is
            // given up when its command times out, even between the two reads of the count): each such save is committed here
            // alone as well, and counted, as it should. So the count rises by this save at least.
            int savedHereOnly;
            await using (var scope = hospital.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync(Ct);
                var backend = await db.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync(Ct);
                await db.Database.ExecuteSqlRawAsync("SELECT id FROM identity.users ORDER BY id LIMIT 1 FOR UPDATE", Ct);
                var commit = transaction.CommitAsync(Ct);
                var waiting = $"FROM pg_stat_activity WHERE pid = {backend} AND wait_event = 'SyncRep'";
                await WaitUntilAsync(async () => await CountAsync(superuser, $"SELECT count(*) {waiting}") > 0, "the commit waits for the standby");
                savedHereOnly = mode.SavedHereOnly.Count;
                await ExecuteAsync(superuser, $"SELECT pg_cancel_backend(pid) {waiting}");
                await commit;
            }

            mode.SavedHereOnly.Count.ShouldBeGreaterThanOrEqualTo(savedHereOnly + 1, "the save PostgreSQL committed on this server alone is counted");
            (await admin.GetAsync<SystemHealthReport>(Health)).Warnings.ShouldContain(w => w.Code == "replication.saved_here_only" && w.Severity == "critical");

            // Strict replication suspended (Enable-HC360Replication.ps1 -Asynchronous): saves go on, and System health warns.
            await ExecuteAsync(superuser, "ALTER SYSTEM RESET synchronous_standby_names");
            await ExecuteAsync(superuser, "SELECT pg_reload_conf()");
            await WaitUntilAsync(() => !mode.SavingPaused, "saving goes on once saves no longer wait for the standby");
            (await frontOffice.PostAsync<PatientCreated>(Patients, Registration())).Id.ShouldNotBe(Guid.Empty);
            using (var live = await doctor.SendRawAsync(HttpMethod.Get, "/health/live"))
            {
                live.Headers.Contains(ServerComposition.SavingPausedHeader).ShouldBeFalse("the liveness check no longer says saving is paused");
            }

            var warnings = (await admin.GetAsync<SystemHealthReport>(Health)).Warnings;
            warnings.ShouldContain(w => w.Code == "replication.strict_suspended", "the hospital database still says replication should be strict");
            warnings.ShouldNotContain(w => w.Code == "replication.saving_paused");
            warnings.ShouldContain(w => w.Code == "replication.saved_here_only", "no standby has the save committed here alone yet");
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

    private static RegisterPatientRequest Registration() => new(
        Title: "Ms.", FirstName: TestPatients.FirstName("Malar"), MiddleName: null, LastName: "Standby" + new string([.. Enumerable.Range(0, 8).Select(_ => (char)('a' + Random.Shared.Next(26)))]), Gender: Gender.Female,
        DateOfBirth: new DateOnly(1985, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
        Phone: "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10))), AlternatePhone: null, Email: null, Address: null,
        BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
        EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null,
        AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false);

    private static async Task WaitUntilAsync(Func<bool> condition, string what) => await WaitUntilAsync(() => Task.FromResult(condition()), what);

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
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

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The test's own queries.")]
    private static async Task<long> CountAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct) ?? 0L);
    }
}
