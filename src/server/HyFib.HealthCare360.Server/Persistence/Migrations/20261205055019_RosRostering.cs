using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RosRostering : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "allows_opd",
                schema: "hr",
                table: "shifts",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<Guid>(
                name: "period_id",
                schema: "hr",
                table: "roster_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "roster_coverage_minimums",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: false),
                    shift_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    minimum = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("pk_roster_coverage_minimums", x => x.id);
                    table.ForeignKey(
                        name: "fk_roster_coverage_minimums_shift_shift_id",
                        column: x => x.shift_id,
                        principalSchema: "hr",
                        principalTable: "shifts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "roster_periods",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    from_date = table.Column<DateOnly>(type: "date", nullable: false),
                    to_date = table.Column<DateOnly>(type: "date", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    published_by = table.Column<Guid>(type: "uuid", nullable: true),
                    locked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    locked_by = table.Column<Guid>(type: "uuid", nullable: true),
                    revision_count = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("pk_roster_periods", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "roster_rotation_patterns",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    steps = table.Column<List<string>>(type: "text[]", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("pk_roster_rotation_patterns", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "roster_rule_sets",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    minimum_rest_hours = table.Column<int>(type: "integer", nullable: false),
                    rest_severity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    max_hours_per_day = table.Column<int>(type: "integer", nullable: true),
                    daily_severity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    max_hours_per_week = table.Column<int>(type: "integer", nullable: true),
                    weekly_severity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    max_consecutive_nights = table.Column<int>(type: "integer", nullable: true),
                    nights_severity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    leave_severity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    registration_severity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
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
                    table.PrimaryKey("pk_roster_rule_sets", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "roster_swap_requests",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    requester_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requester_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requester_date = table.Column<DateOnly>(type: "date", nullable: false),
                    requester_duty = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    colleague_id = table.Column<Guid>(type: "uuid", nullable: true),
                    colleague_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    colleague_date = table.Column<DateOnly>(type: "date", nullable: true),
                    colleague_duty = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    requested_shift_id = table.Column<Guid>(type: "uuid", nullable: true),
                    requested_duty = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    approval_id = table.Column<Guid>(type: "uuid", nullable: true),
                    responded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    response_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("pk_roster_swap_requests", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "roster_revisions",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    period_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    changed_by_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    acknowledged = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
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
                    table.PrimaryKey("pk_roster_revisions", x => x.id);
                    table.ForeignKey(
                        name: "fk_roster_revisions_roster_periods_period_id",
                        column: x => x.period_id,
                        principalSchema: "hr",
                        principalTable: "roster_periods",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "roster_revision_changes",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    before = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    after = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_roster_revision_changes", x => x.id);
                    table.ForeignKey(
                        name: "fk_roster_revision_changes_roster_revisions_revision_id",
                        column: x => x.revision_id,
                        principalSchema: "hr",
                        principalTable: "roster_revisions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_roster_entries_period_id_employee_id",
                schema: "hr",
                table: "roster_entries",
                columns: new[] { "period_id", "employee_id" });

            migrationBuilder.CreateIndex(
                name: "ix_roster_coverage_minimums_facility_id",
                schema: "hr",
                table: "roster_coverage_minimums",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_roster_coverage_minimums_facility_id_department_id_shift_id",
                schema: "hr",
                table: "roster_coverage_minimums",
                columns: new[] { "facility_id", "department_id", "shift_id", "category" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_roster_coverage_minimums_is_deleted",
                schema: "hr",
                table: "roster_coverage_minimums",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_roster_coverage_minimums_shift_id",
                schema: "hr",
                table: "roster_coverage_minimums",
                column: "shift_id");

            migrationBuilder.CreateIndex(
                name: "ix_roster_periods_facility_id",
                schema: "hr",
                table: "roster_periods",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_roster_periods_facility_id_from_date",
                schema: "hr",
                table: "roster_periods",
                columns: new[] { "facility_id", "from_date" });

            migrationBuilder.CreateIndex(
                name: "ix_roster_periods_is_deleted",
                schema: "hr",
                table: "roster_periods",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_roster_revision_changes_revision_id",
                schema: "hr",
                table: "roster_revision_changes",
                column: "revision_id");

            migrationBuilder.CreateIndex(
                name: "ix_roster_revisions_facility_id",
                schema: "hr",
                table: "roster_revisions",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_roster_revisions_is_deleted",
                schema: "hr",
                table: "roster_revisions",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_roster_revisions_period_id_number",
                schema: "hr",
                table: "roster_revisions",
                columns: new[] { "period_id", "number" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_roster_rotation_patterns_facility_id",
                schema: "hr",
                table: "roster_rotation_patterns",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_roster_rotation_patterns_is_deleted",
                schema: "hr",
                table: "roster_rotation_patterns",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_roster_rule_sets_facility_id",
                schema: "hr",
                table: "roster_rule_sets",
                column: "facility_id",
                unique: true,
                filter: "category IS NULL AND is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_roster_rule_sets_facility_id_category",
                schema: "hr",
                table: "roster_rule_sets",
                columns: new[] { "facility_id", "category" },
                unique: true,
                filter: "category IS NOT NULL AND is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_roster_rule_sets_is_deleted",
                schema: "hr",
                table: "roster_rule_sets",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_roster_swap_requests_colleague_entry_id",
                schema: "hr",
                table: "roster_swap_requests",
                column: "colleague_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_roster_swap_requests_colleague_id_created_at",
                schema: "hr",
                table: "roster_swap_requests",
                columns: new[] { "colleague_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_roster_swap_requests_facility_id",
                schema: "hr",
                table: "roster_swap_requests",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_roster_swap_requests_is_deleted",
                schema: "hr",
                table: "roster_swap_requests",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_roster_swap_requests_requester_entry_id",
                schema: "hr",
                table: "roster_swap_requests",
                column: "requester_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_roster_swap_requests_requester_id_created_at",
                schema: "hr",
                table: "roster_swap_requests",
                columns: new[] { "requester_id", "created_at" });

            migrationBuilder.AddForeignKey(
                name: "fk_roster_entries_roster_period_period_id",
                schema: "hr",
                table: "roster_entries",
                column: "period_id",
                principalSchema: "hr",
                principalTable: "roster_periods",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_roster_entries_roster_period_period_id",
                schema: "hr",
                table: "roster_entries");

            migrationBuilder.DropTable(
                name: "roster_coverage_minimums",
                schema: "hr");

            migrationBuilder.DropTable(
                name: "roster_revision_changes",
                schema: "hr");

            migrationBuilder.DropTable(
                name: "roster_rotation_patterns",
                schema: "hr");

            migrationBuilder.DropTable(
                name: "roster_rule_sets",
                schema: "hr");

            migrationBuilder.DropTable(
                name: "roster_swap_requests",
                schema: "hr");

            migrationBuilder.DropTable(
                name: "roster_revisions",
                schema: "hr");

            migrationBuilder.DropTable(
                name: "roster_periods",
                schema: "hr");

            migrationBuilder.DropIndex(
                name: "ix_roster_entries_period_id_employee_id",
                schema: "hr",
                table: "roster_entries");

            migrationBuilder.DropColumn(
                name: "allows_opd",
                schema: "hr",
                table: "shifts");

            migrationBuilder.DropColumn(
                name: "period_id",
                schema: "hr",
                table: "roster_entries");
        }
    }
}
