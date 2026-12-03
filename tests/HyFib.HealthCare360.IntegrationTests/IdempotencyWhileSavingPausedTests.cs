using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The idempotency store while saving is paused (standby mode; review of 2 December 2026, DL-3). Every write the apps send
/// carries an <c>Idempotency-Key</c>, and the store records it first; refused while paused, it refused every such write,
/// the acknowledgement of the very alert that saving is paused among them, which IT then could not make from the web app.
/// The store's records are bookkeeping while saving is paused, as the alerts and acknowledgements they keep are. On a server
/// of the test's own, whose sessions wait for a standby that never connects, as in StandbyModeTests.
/// </summary>
public sealed class IdempotencyWhileSavingPausedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task While_saving_is_paused_an_alert_is_acknowledged_from_the_web_app_and_its_retry_is_answered_as_one()
    {
        await using var hospital = new HospitalServer(sessionOptions: "-c synchronous_commit=on");
        await hospital.InitializeAsync();
        var mode = hospital.Services.GetRequiredService<StandbyMode>();
        var admin = await hospital.SignInAsync(Users.Admin);

        var database = new NpgsqlConnectionStringBuilder(hospital.DatabaseConnectionString).Database!;
        await using var superuser = new NpgsqlConnection(hospital.DatabaseConnectionString);
        await superuser.OpenAsync(Ct);
        try
        {
            // As Enable-HC360Replication.ps1 -Synchronous leaves it, with the standby away.
            await ExecuteAsync(superuser, StatusFunctionSql);
            await ExecuteAsync(superuser, "ALTER SYSTEM SET synchronous_commit = 'local'");
            await ExecuteAsync(superuser, "ALTER SYSTEM SET synchronous_standby_names = 'FIRST 1 (hc360_never_connects)'");
            await ExecuteAsync(superuser, "SELECT pg_reload_conf()");
            await ExecuteAsync(superuser, $"ALTER DATABASE \"{database}\" SET hc360.strict_replication = 'on'");
            await WaitUntilAsync(() => Task.FromResult(mode.SavingPaused), "saving pauses within seconds of no standby confirming saves");

            Guid? alert = null;
            await WaitUntilAsync(async () =>
            {
                await using var scope = hospital.Services.CreateAsyncScope();
                alert = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AlertIncident>().AsNoTracking()
                    .Where(i => i.Code == "replication.saving_paused" && i.ToldAt != null && i.ClearedAt == null)
                    .Select(i => (Guid?)i.Id)
                    .FirstOrDefaultAsync(Ct);
                return alert is not null;
            }, "the alert that saving is paused is recorded and told at once");

            // IT acknowledges it from the web app, which sends every write with a key.
            var path = $"/api/v1/admin/system/alerts/{alert}/acknowledge";
            var key = Guid.NewGuid().ToString();
            using (var acknowledged = await PostWithKeyAsync(admin, path, key, body: null))
            {
                acknowledged.StatusCode.ShouldBe(HttpStatusCode.OK, "the acknowledgement is bookkeeping, and so is the key's record");
            }

            using (var retry = await PostWithKeyAsync(admin, path, key, body: null))
            {
                retry.StatusCode.ShouldBe(HttpStatusCode.OK);
                retry.Headers.Contains("Idempotent-Replayed").ShouldBeTrue("the WiFi retry gets the first answer, recorded though saving is paused");
            }

            // A save of patient data is refused all the same, and leaves no record of its key behind: its retry runs again.
            var frontOffice = await hospital.SignInAsync(Users.FrontOffice);
            var refusedKey = Guid.NewGuid().ToString();
            using (var refused = await PostWithKeyAsync(frontOffice, "/api/v1/patients", refusedKey, JsonSerializer.Serialize(Registration(), ApiClient.Json)))
            {
                refused.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            }

            await using var check = hospital.Services.CreateAsyncScope();
            (await check.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<IdempotencyRecord>().AsNoTracking()
                .CountAsync(r => r.Key == refusedKey, Ct)).ShouldBe(0);
        }
        finally
        {
            await ExecuteAsync(superuser, "ALTER SYSTEM RESET synchronous_standby_names");
            await ExecuteAsync(superuser, "ALTER SYSTEM RESET synchronous_commit");
            await ExecuteAsync(superuser, "SELECT pg_reload_conf()");
            await ExecuteAsync(superuser, $"ALTER DATABASE \"{database}\" RESET hc360.strict_replication");
        }
    }

    // The function Enable-HC360Replication.ps1 makes (Get-ReplicationStatusSql), as StandbyModeTests makes it.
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
        Title: "Ms.", FirstName: TestPatients.FirstName("Malar"), MiddleName: null, LastName: TestPatients.FirstName("Paused"), Gender: Gender.Female,
        DateOfBirth: new DateOnly(1985, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
        Phone: "9" + Random.Shared.Next(100_000_000, 999_999_999), AlternatePhone: null, Email: null, Address: null,
        BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
        EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null,
        AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false);

    /// <summary>A POST as the staff app sends one: with an <c>Idempotency-Key</c>.</summary>
    private static Task<HttpResponseMessage> PostWithKeyAsync(ApiClient client, string path, string key, string? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add(IdempotencyMiddleware.HeaderName, key);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        return client.Http.SendAsync(request, Ct);
    }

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
}
