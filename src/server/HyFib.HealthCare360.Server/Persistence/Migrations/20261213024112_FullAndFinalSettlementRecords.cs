using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FullAndFinalSettlementRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "full_and_final_settlements",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_working_day = table.Column<DateOnly>(type: "date", nullable: false),
                    settled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    settled_by = table.Column<Guid>(type: "uuid", nullable: true),
                    net_payable = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    statement = table.Column<string>(type: "jsonb", nullable: true),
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
                    table.PrimaryKey("pk_full_and_final_settlements", x => x.id);
                    table.ForeignKey(
                        name: "fk_full_and_final_settlements_employees_employee_id",
                        column: x => x.employee_id,
                        principalSchema: "hr",
                        principalTable: "employees",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_full_and_final_settlements_facility_id",
                schema: "hr",
                table: "full_and_final_settlements",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_full_and_final_settlements_is_deleted",
                schema: "hr",
                table: "full_and_final_settlements",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ux_full_and_final_settlements_employee",
                schema: "hr",
                table: "full_and_final_settlements",
                column: "employee_id",
                unique: true,
                filter: "is_deleted = false");

            // Every settlement made before this release is recorded, once for the employee, so it is not settled again either.
            // Each one wrote the audit trail's settlement.settled entry, with its last working day, net and settler: the first such
            // entry is the settlement, and any later one a second settlement of the same employee, which this release refuses.
            // Where the trail no longer holds the entry (an approved purge of its oldest months), the leave or overtime the
            // settlement paid out shows it was settled, with no net. None keeps a statement: none was saved before.
            migrationBuilder.Sql("""
                WITH audited AS (
                    SELECT DISTINCT ON (employee_id) employee_id, settled_at, settled_by, last_working_day, net_payable
                    FROM (
                        SELECT a.entity_id::uuid AS employee_id, a.occurred_at AS settled_at, a.id AS audit_id,
                            COALESCE(a.user_id, (a.details ->> 'settledBy')::uuid) AS settled_by,
                            (a.details ->> 'lastWorkingDay')::date AS last_working_day,
                            (a.details ->> 'net')::numeric(18,2) AS net_payable
                        FROM audit.audit_events a
                        WHERE a.action = 'settlement.settled' AND a.entity_type = 'Employee'
                            AND a.entity_id ~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
                    ) entries
                    ORDER BY employee_id, settled_at, audit_id
                ),
                encashed AS (
                    SELECT employee_id, min(created_at) AS settled_at, min(last_working_day) AS last_working_day,
                        (array_agg(created_by ORDER BY created_at))[1] AS settled_by
                    FROM hr.leave_encashments
                    WHERE kind = 'Separation' AND NOT is_deleted
                    GROUP BY employee_id
                ),
                overtime AS (
                    SELECT employee_id, min(settled_at) AS settled_at,
                        (min(make_date(year, month, 1)) + interval '1 month - 1 day')::date AS month_end,
                        (array_agg(created_by ORDER BY settled_at))[1] AS settled_by
                    FROM hr.overtime_settlements
                    WHERE payroll_run_id IS NULL AND NOT is_deleted
                    GROUP BY employee_id
                )
                INSERT INTO hr.full_and_final_settlements
                    (id, facility_id, employee_id, last_working_day, settled_at, settled_by, net_payable, statement, created_at, created_by, is_deleted)
                SELECT gen_random_uuid(), e.facility_id, e.id,
                    COALESCE(au.last_working_day, en.last_working_day, e.leaving_date, ot.month_end,
                        COALESCE(au.settled_at, en.settled_at, ot.settled_at)::date),
                    COALESCE(au.settled_at, en.settled_at, ot.settled_at),
                    COALESCE(au.settled_by, en.settled_by, ot.settled_by),
                    au.net_payable, NULL, now(), NULL, false
                FROM hr.employees e
                LEFT JOIN audited au ON au.employee_id = e.id
                LEFT JOIN encashed en ON en.employee_id = e.id
                LEFT JOIN overtime ot ON ot.employee_id = e.id
                WHERE au.employee_id IS NOT NULL OR en.employee_id IS NOT NULL OR ot.employee_id IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The release before reads a settlement from the leave or overtime it paid out, so one that paid out neither may be
            // settled again after going back to it, as before this release. The audit trail still holds every settlement, and
            // this migration records them again from it when the update is applied once more.
            migrationBuilder.DropTable(
                name: "full_and_final_settlements",
                schema: "hr");
        }
    }
}
