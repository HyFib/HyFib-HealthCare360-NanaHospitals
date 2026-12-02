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
/// The migration that records a purchase order's makers (SC-3), on a database of its own holding orders made before it: an
/// order waiting for approval at the upgrade keeps whoever submitted it (who saved it last) as a maker, so that person
/// cannot approve it after the upgrade either. A new database never has an order from before, so only this shows what the
/// new columns give the rows already there.
/// </summary>
public sealed class PurchaseOrderMakersMigrationTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_order_waiting_for_approval_at_the_upgrade_keeps_who_submitted_it_as_a_maker()
    {
        await using var database = await TestDatabase.CreateAsync(Ct);
        await using var db = Context(database.ConnectionString);
        var migrator = db.GetService<IMigrator>();
        var target = typeof(PurchaseOrderMakersCountersAndBatchSupplier).GetCustomAttribute<MigrationAttribute>()!.Id;
        var migrations = db.Database.GetMigrations().ToList();
        await migrator.MigrateAsync(migrations[migrations.IndexOf(target) - 1], Ct);

        var (submitter, editor, approver) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var waiting = await InsertOrderAsync(database.ConnectionString, "Submitted", submitter);
        var draft = await InsertOrderAsync(database.ConnectionString, "Draft", editor);
        var approved = await InsertOrderAsync(database.ConnectionString, "Approved", approver);

        await migrator.MigrateAsync(target, Ct);

        (await SubmittersAsync(database.ConnectionString, waiting)).ShouldBe([submitter], "whoever saved a submitted order last submitted it");
        (await SubmittersAsync(database.ConnectionString, draft)).ShouldBeEmpty("a draft is submitted, and recorded, later");
        (await SubmittersAsync(database.ConnectionString, approved)).ShouldBeEmpty("an approved order was last saved by its approver");
    }

    /// <summary>An order as the release before saved it; its store and supplier are not checked (no triggers).</summary>
    private static async Task<Guid> InsertOrderAsync(string connectionString, string status, Guid updatedBy)
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using (var replica = new NpgsqlCommand("SET session_replication_role = replica", connection))
        {
            await replica.ExecuteNonQueryAsync(Ct);
        }

        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO supplychain.purchase_orders (id, facility_id, number, vendor_id, store_id, order_date, is_inter_state, payment_terms_days,
                status, gross_amount, discount_amount, taxable_amount, cgst_amount, sgst_amount, igst_amount, round_off, net_amount,
                created_at, created_by, updated_at, updated_by, is_deleted)
            VALUES (@id, @facility, @number, @vendor, @store, DATE '2026-12-01', false, 30, @status, 0, 0, 0, 0, 0, 0, 0, 0,
                now(), @creator, now(), @updatedBy, false)
            """, connection);
        insert.Parameters.AddWithValue("id", id);
        insert.Parameters.AddWithValue("facility", Guid.NewGuid());
        insert.Parameters.AddWithValue("number", "PO-" + id.ToString("N")[..12]);
        insert.Parameters.AddWithValue("vendor", Guid.NewGuid());
        insert.Parameters.AddWithValue("store", Guid.NewGuid());
        insert.Parameters.AddWithValue("status", status);
        insert.Parameters.AddWithValue("creator", Guid.NewGuid());
        insert.Parameters.AddWithValue("updatedBy", updatedBy);
        await insert.ExecuteNonQueryAsync(Ct);
        return id;
    }

    private static async Task<Guid[]> SubmittersAsync(string connectionString, Guid orderId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("SELECT submitted_by_user_ids FROM supplychain.purchase_orders WHERE id = @id", connection);
        read.Parameters.AddWithValue("id", orderId);
        return (Guid[])(await read.ExecuteScalarAsync(Ct))!;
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
