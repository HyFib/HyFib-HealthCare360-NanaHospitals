using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OvertimeRequestsAndPolicies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "overtime_policies",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    standard_monthly_hours = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    rate_multiplier = table.Column<decimal>(type: "numeric(4,2)", precision: 4, scale: 2, nullable: false),
                    block_minutes = table.Column<int>(type: "integer", nullable: false),
                    apply_within_days = table.Column<int>(type: "integer", nullable: false),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("pk_overtime_policies", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "overtime_requests",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_date = table.Column<DateOnly>(type: "date", nullable: false),
                    start_time = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    end_time = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    minutes = table.Column<int>(type: "integer", nullable: false),
                    category = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    location = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    place = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    raised_on_behalf = table.Column<bool>(type: "boolean", nullable: false),
                    operations_approver_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    operations_approver_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    operations_decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    operations_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    hr_approver_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    hr_approver_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    hr_decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    hr_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    rejected_at_stage = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    rejection_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("pk_overtime_requests", x => x.id);
                    table.ForeignKey(
                        name: "fk_overtime_requests_employees_employee_id",
                        column: x => x.employee_id,
                        principalSchema: "hr",
                        principalTable: "employees",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_overtime_policies_facility_id",
                schema: "hr",
                table: "overtime_policies",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_overtime_policies_facility_id_effective_from",
                schema: "hr",
                table: "overtime_policies",
                columns: new[] { "facility_id", "effective_from" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_overtime_policies_is_deleted",
                schema: "hr",
                table: "overtime_policies",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_overtime_requests_employee_id_work_date",
                schema: "hr",
                table: "overtime_requests",
                columns: new[] { "employee_id", "work_date" });

            migrationBuilder.CreateIndex(
                name: "ix_overtime_requests_facility_id",
                schema: "hr",
                table: "overtime_requests",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_overtime_requests_facility_id_status_work_date",
                schema: "hr",
                table: "overtime_requests",
                columns: new[] { "facility_id", "status", "work_date" });

            migrationBuilder.CreateIndex(
                name: "ix_overtime_requests_is_deleted",
                schema: "hr",
                table: "overtime_requests",
                column: "is_deleted");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "overtime_policies",
                schema: "hr");

            migrationBuilder.DropTable(
                name: "overtime_requests",
                schema: "hr");
        }
    }
}
