using System.Reflection;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Server;
using HyFib.HealthCare360.Server.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The migration that records each full and final settlement (HR-12), on a database of its own holding settlements made before
/// it. Every employee the audit trail shows settled is recorded once, from the first settlement (a second, which the release
/// before allowed, makes no other record), with its last working day, net and settler. One whose entry the trail no longer holds
/// is recorded from the leave or the overtime it paid out, with no net. An in-service encashment, overtime a payroll paid, or
/// another audit entry about the employee records nothing. A new database never has a settlement from before, so only this shows
/// what the table gives the settlements already there.
/// </summary>
public sealed class FullAndFinalSettlementRecordsMigrationTests(HospitalServer server)
{
    private static readonly DateOnly October31 = new(2026, 10, 31);
    private static readonly DateTimeOffset Settled = new(2026, 11, 3, 6, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SettledAgain = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_settlement_made_before_the_upgrade_is_recorded_once_from_the_audit_trail_or_what_it_paid_out()
    {
        await using var database = await TestDatabase.CreateAsync(Ct);
        await using var db = Context(database.ConnectionString);
        var migrator = db.GetService<IMigrator>();
        var target = typeof(FullAndFinalSettlementRecords).GetCustomAttribute<MigrationAttribute>()!.Id;
        var migrations = db.Database.GetMigrations().ToList();
        await migrator.MigrateAsync(migrations[migrations.IndexOf(target) - 1], Ct);

        var facility = Guid.NewGuid();
        var (settler, another) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var connection = await OpenAsync(database.ConnectionString))
        {
            // Settled paying out neither leave nor overtime: only the audit trail shows it.
            var neither = await EmployeeAsync(connection, facility, October31);
            await AuditAsync(connection, neither, Settled, settler, October31, 41_234.50m);

            // Settled twice, as the release before let it be: the first is the settlement.
            var twice = await EmployeeAsync(connection, facility, October31);
            await AuditAsync(connection, twice, Settled, settler, October31, 10_000m);
            await AuditAsync(connection, twice, SettledAgain, another, October31, 9_000m);

            // Paid out leave, and overtime only: their audit entries purged with the trail's oldest months.
            var leave = await EmployeeAsync(connection, facility, new DateOnly(2026, 9, 30));
            await EncashmentAsync(connection, leave, "Separation", new DateOnly(2026, 9, 30), settler);
            var overtime = await EmployeeAsync(connection, facility, new DateOnly(2026, 11, 15));
            await OvertimeSettlementAsync(connection, overtime, payrollRunId: null, settler);

            // Not settled: leave encashed in service, overtime a payroll paid, and another entry about the employee.
            var serving = await EmployeeAsync(connection, facility, leaving: null);
            await EncashmentAsync(connection, serving, "InService", lastWorkingDay: null, settler);
            await OvertimeSettlementAsync(connection, serving, payrollRunId: Guid.NewGuid(), settler);
            await AuditAsync(connection, serving, Settled, settler, October31, 1m, action: "employee.updated");

            await migrator.MigrateAsync(target, Ct);

            var records = await RecordsAsync(connection);
            records.Keys.ShouldBe([neither, twice, leave, overtime], ignoreOrder: true);
            records[neither].ShouldBe(new Recorded(facility, October31, Settled, settler, 41_234.50m, NoStatement: true));
            records[twice].ShouldBe(new Recorded(facility, October31, Settled, settler, 10_000m, NoStatement: true), "the first settlement is the one recorded");
            records[leave].ShouldBe(new Recorded(facility, new DateOnly(2026, 9, 30), Settled, settler, null, NoStatement: true));
            records[overtime].ShouldBe(new Recorded(facility, new DateOnly(2026, 11, 15), Settled, settler, null, NoStatement: true),
                "the overtime row holds only the month, so the leaving date is the last working day");
        }
    }

    private sealed record Recorded(Guid FacilityId, DateOnly LastWorkingDay, DateTimeOffset SettledAt, Guid? SettledBy, decimal? NetPayable, bool NoStatement);

    /// <summary>A connection that writes rows as the release before saved them, without their triggers or keys.</summary>
    private static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var replica = new NpgsqlCommand("SET session_replication_role = replica", connection);
        await replica.ExecuteNonQueryAsync(Ct);
        return connection;
    }

    private static async Task<Guid> EmployeeAsync(NpgsqlConnection connection, Guid facilityId, DateOnly? leaving)
    {
        var id = Guid.NewGuid();
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO hr.employees (id, facility_id, employee_code, first_name, full_name, gender, employment_type, status, joining_date,
                leaving_date, payment_mode, weekly_off, has_disability, is_attendance_exempt, created_at, is_deleted)
            VALUES (@id, @facility, @code, 'Test', 'Test Employee', 'Female', 'Permanent', @status, DATE '2020-06-01',
                @leaving, 'Cash', 'Sunday', false, false, now(), false)
            """, connection);
        insert.Parameters.AddWithValue("id", id);
        insert.Parameters.AddWithValue("facility", facilityId);
        insert.Parameters.AddWithValue("code", "E" + id.ToString("N")[..10]);
        insert.Parameters.AddWithValue("status", leaving is null ? "Active" : "Separated");
        insert.Parameters.Add(new NpgsqlParameter<DateOnly?>("leaving", leaving));
        await insert.ExecuteNonQueryAsync(Ct);
        return id;
    }

    /// <summary>The audit entry the release before wrote on settling, with the details it wrote.</summary>
    private static async Task AuditAsync(
        NpgsqlConnection connection, Guid employeeId, DateTimeOffset at, Guid settler, DateOnly lastWorkingDay, decimal net, string action = "settlement.settled")
    {
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO audit.audit_events (occurred_at, category, action, severity, entity_type, entity_id, user_id, summary, details)
            VALUES (@at, 'Data', @action, 'Warning', 'Employee', @employee, @settler, 'Full and final settlement settled', @details::jsonb)
            """, connection);
        insert.Parameters.AddWithValue("at", at);
        insert.Parameters.AddWithValue("action", action);
        insert.Parameters.AddWithValue("employee", employeeId.ToString());
        insert.Parameters.AddWithValue("settler", settler);
        insert.Parameters.AddWithValue("details",
            $$"""{"lastWorkingDay":"{{lastWorkingDay:yyyy-MM-dd}}","leaveDays":0,"amount":0,"net":{{net.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"settledBy":"{{settler}}"}""");
        await insert.ExecuteNonQueryAsync(Ct);
    }

    private static async Task EncashmentAsync(NpgsqlConnection connection, Guid employeeId, string kind, DateOnly? lastWorkingDay, Guid createdBy)
    {
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO hr.leave_encashments (id, facility_id, employee_id, leave_type_id, year, kind, days, daily_rate, amount, last_working_day, reason,
                created_at, created_by, is_deleted)
            VALUES (@id, @facility, @employee, @type, 2026, @kind, 5, 600, 3000, @day, 'Full and final settlement', @at, @by, false)
            """, connection);
        insert.Parameters.AddWithValue("id", Guid.NewGuid());
        insert.Parameters.AddWithValue("facility", Guid.NewGuid());
        insert.Parameters.AddWithValue("employee", employeeId);
        insert.Parameters.AddWithValue("type", Guid.NewGuid());
        insert.Parameters.AddWithValue("kind", kind);
        insert.Parameters.Add(new NpgsqlParameter<DateOnly?>("day", lastWorkingDay));
        insert.Parameters.AddWithValue("at", Settled);
        insert.Parameters.AddWithValue("by", createdBy);
        await insert.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>Overtime paid in November 2026, by a payroll or, with none, by the employee's settlement.</summary>
    private static async Task OvertimeSettlementAsync(NpgsqlConnection connection, Guid employeeId, Guid? payrollRunId, Guid createdBy)
    {
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO hr.overtime_settlements (id, facility_id, overtime_request_id, payroll_run_id, payslip_id, employee_id, year, month, paid_minutes,
                amount, settled_at, created_at, created_by, is_deleted)
            VALUES (@id, @facility, @request, @run, @payslip, @employee, 2026, 11, 120, 400, @at, @at, @by, false)
            """, connection);
        insert.Parameters.AddWithValue("id", Guid.NewGuid());
        insert.Parameters.AddWithValue("facility", Guid.NewGuid());
        insert.Parameters.AddWithValue("request", Guid.NewGuid());
        insert.Parameters.Add(new NpgsqlParameter<Guid?>("run", payrollRunId));
        insert.Parameters.Add(new NpgsqlParameter<Guid?>("payslip", payrollRunId is null ? null : Guid.NewGuid()));
        insert.Parameters.AddWithValue("employee", employeeId);
        insert.Parameters.AddWithValue("at", Settled);
        insert.Parameters.AddWithValue("by", createdBy);
        await insert.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<Dictionary<Guid, Recorded>> RecordsAsync(NpgsqlConnection connection)
    {
        await using var read = new NpgsqlCommand(
            """
            SELECT employee_id, facility_id, last_working_day, settled_at, settled_by, net_payable, statement IS NULL
            FROM hr.full_and_final_settlements WHERE NOT is_deleted
            """, connection);
        await using var reader = await read.ExecuteReaderAsync(Ct);
        var records = new Dictionary<Guid, Recorded>();
        while (await reader.ReadAsync(Ct))
        {
            records.Add(reader.GetGuid(0), new Recorded(
                reader.GetGuid(1), reader.GetFieldValue<DateOnly>(2), reader.GetFieldValue<DateTimeOffset>(3),
                reader.IsDBNull(4) ? null : reader.GetGuid(4), reader.IsDBNull(5) ? null : reader.GetDecimal(5), reader.GetBoolean(6)));
        }

        return records;
    }

    private HospitalDbContext Context(string connectionString) => new(
        new DbContextOptionsBuilder<HospitalDbContext>()
            .UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsAssembly(typeof(ServerComposition).Assembly.GetName().Name);
                npgsql.MigrationsHistoryTable(MigrationBaseline.HistoryTable, MigrationBaseline.HistorySchema);
                npgsql.CommandTimeout(300);
            })
            .UseSnakeCaseNamingConvention()
            .Options,
        server.Services.GetRequiredService<ModuleCatalog>());
}
