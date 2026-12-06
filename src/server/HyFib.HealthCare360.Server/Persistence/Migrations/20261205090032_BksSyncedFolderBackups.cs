using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BksSyncedFolderBackups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cloud_checked_at",
                schema: "platform",
                table: "backup_runs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cloud_confirmed_at",
                schema: "platform",
                table: "backup_runs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "cloud_problem",
                schema: "platform",
                table: "backup_runs",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "synced_manifest_sha256",
                schema: "platform",
                table: "backup_runs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "backup_witness_reports",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    database_only = table.Column<bool>(type: "boolean", nullable: false),
                    newest_backup_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    verified_backup_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    verified_backup_started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    verified_manifest_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    verified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    files_verified = table.Column<int>(type: "integer", nullable: false),
                    bytes_verified = table.Column<long>(type: "bigint", nullable: false),
                    not_downloaded = table.Column<int>(type: "integer", nullable: false),
                    problems = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    vault_bytes = table.Column<long>(type: "bigint", nullable: false),
                    vault_quota_bytes = table.Column<long>(type: "bigint", nullable: false),
                    vault_sets = table.Column<int>(type: "integer", nullable: false),
                    agent_version = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_backup_witness_reports", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_backup_witness_reports_device_id_received_at",
                schema: "platform",
                table: "backup_witness_reports",
                columns: new[] { "device_id", "received_at" });

            migrationBuilder.CreateIndex(
                name: "ix_backup_witness_reports_received_at",
                schema: "platform",
                table: "backup_witness_reports",
                column: "received_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "backup_witness_reports",
                schema: "platform");

            migrationBuilder.DropColumn(
                name: "cloud_checked_at",
                schema: "platform",
                table: "backup_runs");

            migrationBuilder.DropColumn(
                name: "cloud_confirmed_at",
                schema: "platform",
                table: "backup_runs");

            migrationBuilder.DropColumn(
                name: "cloud_problem",
                schema: "platform",
                table: "backup_runs");

            migrationBuilder.DropColumn(
                name: "synced_manifest_sha256",
                schema: "platform",
                table: "backup_runs");
        }
    }
}
