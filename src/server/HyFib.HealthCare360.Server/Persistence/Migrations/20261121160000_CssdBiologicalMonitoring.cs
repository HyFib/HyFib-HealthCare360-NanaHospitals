using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CssdBiologicalMonitoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "bi_overdue_alerted_at",
                schema: "supportservices",
                table: "sterilization_loads",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "carries_biological_indicator",
                schema: "supportservices",
                table: "sterilization_loads",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "class5integrator",
                schema: "supportservices",
                table: "sterilization_loads",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "early_release",
                schema: "supportservices",
                table: "sterilization_loads",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "early_release_reason",
                schema: "supportservices",
                table: "sterilization_loads",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "recalled_by_load_id",
                schema: "supportservices",
                table: "sterilization_loads",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "requalification_passes",
                schema: "supportservices",
                table: "sterilization_loads",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "requalified_at",
                schema: "supportservices",
                table: "sterilization_loads",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "released_early",
                schema: "supportservices",
                table: "sterile_packs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "is_implant_set",
                schema: "supportservices",
                table: "instrument_sets",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "sterilizer_key",
                schema: "supportservices",
                table: "sterilization_loads",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                computedColumnSql: "COALESCE(NULLIF(upper(regexp_replace(sterilizer_name, '[^A-Za-z0-9]+', '', 'g')), ''), sterilizer_name)",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "ix_sterilization_loads_completed_at",
                schema: "supportservices",
                table: "sterilization_loads",
                column: "completed_at",
                filter: "carries_biological_indicator AND biological_indicator = 'Pending' AND bi_overdue_alerted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_sterilization_loads_facility_id_sterilizer_key_started_at",
                schema: "supportservices",
                table: "sterilization_loads",
                columns: new[] { "facility_id", "sterilizer_key", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_sterilization_loads_recalled_by_load_id",
                schema: "supportservices",
                table: "sterilization_loads",
                column: "recalled_by_load_id");

            // A biological failure recorded before this update has no requalification on record, so it would hold every load
            // of its sterilizer from the update on. It is closed as of the first passing BI of the same sterilizer after it,
            // or else its own time; the sterilizer is still asked for its BI test cycle, as every sterilizer is after the update.
            migrationBuilder.Sql(CloseEarlierFailuresSql);
        }

        /// <summary>
        /// Closes each biological failure recorded before requalification was kept (<c>requalification_passes</c> and
        /// <c>requalified_at</c> both empty): <c>requalified_at</c> becomes the start of the first later passing BI of the same
        /// sterilizer in the same facility, or else the failure's own time (when its BI was read, or the load started).
        /// </summary>
        internal const string CloseEarlierFailuresSql = """
            UPDATE supportservices.sterilization_loads AS f
            SET requalified_at = COALESCE(
                (SELECT min(p.started_at)
                 FROM supportservices.sterilization_loads AS p
                 WHERE p.facility_id = f.facility_id AND p.sterilizer_key = f.sterilizer_key
                   AND p.biological_indicator = 'Pass' AND NOT p.is_deleted
                   AND p.started_at > COALESCE(f.biological_read_at, f.started_at)),
                COALESCE(f.biological_read_at, f.started_at))
            WHERE f.biological_indicator = 'Fail' AND f.requalification_passes IS NULL AND f.requalified_at IS NULL;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_sterilization_loads_completed_at",
                schema: "supportservices",
                table: "sterilization_loads");

            migrationBuilder.DropIndex(
                name: "ix_sterilization_loads_facility_id_sterilizer_key_started_at",
                schema: "supportservices",
                table: "sterilization_loads");

            migrationBuilder.DropIndex(
                name: "ix_sterilization_loads_recalled_by_load_id",
                schema: "supportservices",
                table: "sterilization_loads");

            migrationBuilder.DropColumn(
                name: "sterilizer_key",
                schema: "supportservices",
                table: "sterilization_loads");

            migrationBuilder.DropColumn(
                name: "bi_overdue_alerted_at",
                schema: "supportservices",
                table: "sterilization_loads");

            migrationBuilder.DropColumn(
                name: "carries_biological_indicator",
                schema: "supportservices",
                table: "sterilization_loads");

            migrationBuilder.DropColumn(
                name: "class5integrator",
                schema: "supportservices",
                table: "sterilization_loads");

            migrationBuilder.DropColumn(
                name: "early_release",
                schema: "supportservices",
                table: "sterilization_loads");

            migrationBuilder.DropColumn(
                name: "early_release_reason",
                schema: "supportservices",
                table: "sterilization_loads");

            migrationBuilder.DropColumn(
                name: "recalled_by_load_id",
                schema: "supportservices",
                table: "sterilization_loads");

            migrationBuilder.DropColumn(
                name: "requalification_passes",
                schema: "supportservices",
                table: "sterilization_loads");

            migrationBuilder.DropColumn(
                name: "requalified_at",
                schema: "supportservices",
                table: "sterilization_loads");

            migrationBuilder.DropColumn(
                name: "released_early",
                schema: "supportservices",
                table: "sterile_packs");

            migrationBuilder.DropColumn(
                name: "is_implant_set",
                schema: "supportservices",
                table: "instrument_sets");
        }
    }
}
