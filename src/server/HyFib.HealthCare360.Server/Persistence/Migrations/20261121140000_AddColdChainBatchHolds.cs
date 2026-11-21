using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddColdChainBatchHolds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "while_out_of_use",
                schema: "supplychain",
                table: "temperature_readings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "cold_chain_hold_reason",
                schema: "supplychain",
                table: "stock_batches",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "out_of_use_from",
                schema: "supplychain",
                table: "cold_storage_units",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "out_of_use_until",
                schema: "supplychain",
                table: "cold_storage_units",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "out_of_use_by_name",
                schema: "supplychain",
                table: "cold_chain_excursions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "out_of_use_by_user_id",
                schema: "supplychain",
                table: "cold_chain_excursions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "out_of_use_reason",
                schema: "supplychain",
                table: "cold_chain_excursions",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "stock_moved_out",
                schema: "supplychain",
                table: "cold_chain_excursions",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "cold_chain_batch_holds",
                schema: "supplychain",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    excursion_id = table.Column<Guid>(type: "uuid", nullable: false),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    batch_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    quantity_at_hold = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    evidence = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    batch_released = table.Column<bool>(type: "boolean", nullable: false),
                    adjustment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_by_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    spent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cold_chain_batch_holds", x => x.id);
                    table.ForeignKey(
                        name: "fk_cold_chain_batch_holds_cold_chain_excursion_excursion_id",
                        column: x => x.excursion_id,
                        principalSchema: "supplychain",
                        principalTable: "cold_chain_excursions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_cold_chain_batch_holds_stock_batch_batch_id",
                        column: x => x.batch_id,
                        principalSchema: "supplychain",
                        principalTable: "stock_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_cold_chain_batch_holds_batch_id_status",
                schema: "supplychain",
                table: "cold_chain_batch_holds",
                columns: new[] { "batch_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_cold_chain_batch_holds_excursion_id_batch_id",
                schema: "supplychain",
                table: "cold_chain_batch_holds",
                columns: new[] { "excursion_id", "batch_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_cold_chain_batch_holds_facility_id",
                schema: "supplychain",
                table: "cold_chain_batch_holds",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_cold_chain_batch_holds_is_deleted",
                schema: "supplychain",
                table: "cold_chain_batch_holds",
                column: "is_deleted");

            // A unit taken out of use before this update has no out-of-use time. Readings are now taken on a unit out of use
            // (one from before it went out of use is checked as a reading sent late), so such a unit is marked out of use from
            // the update on: its readings since are kept as taken while out of use, and open no excursion.
            migrationBuilder.Sql("""
                UPDATE supplychain.cold_storage_units
                SET out_of_use_from = now()
                WHERE is_active = false AND out_of_use_from IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cold_chain_batch_holds",
                schema: "supplychain");

            migrationBuilder.DropColumn(
                name: "while_out_of_use",
                schema: "supplychain",
                table: "temperature_readings");

            migrationBuilder.DropColumn(
                name: "cold_chain_hold_reason",
                schema: "supplychain",
                table: "stock_batches");

            migrationBuilder.DropColumn(
                name: "out_of_use_from",
                schema: "supplychain",
                table: "cold_storage_units");

            migrationBuilder.DropColumn(
                name: "out_of_use_until",
                schema: "supplychain",
                table: "cold_storage_units");

            migrationBuilder.DropColumn(
                name: "out_of_use_by_name",
                schema: "supplychain",
                table: "cold_chain_excursions");

            migrationBuilder.DropColumn(
                name: "out_of_use_by_user_id",
                schema: "supplychain",
                table: "cold_chain_excursions");

            migrationBuilder.DropColumn(
                name: "out_of_use_reason",
                schema: "supplychain",
                table: "cold_chain_excursions");

            migrationBuilder.DropColumn(
                name: "stock_moved_out",
                schema: "supplychain",
                table: "cold_chain_excursions");
        }
    }
}
