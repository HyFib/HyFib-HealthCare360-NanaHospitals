using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OvertimePayAndHourlyBasis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "pay_basis",
                schema: "hr",
                table: "salary_structures",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "Monthly");

            migrationBuilder.AlterColumn<decimal>(
                name: "payable_days",
                schema: "hr",
                table: "payslips",
                type: "numeric(8,4)",
                precision: 8,
                scale: 4,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(6,2)",
                oldPrecision: 6,
                oldScale: 2);

            migrationBuilder.AlterColumn<decimal>(
                name: "lop_days",
                schema: "hr",
                table: "payslips",
                type: "numeric(8,4)",
                precision: 8,
                scale: 4,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(6,2)",
                oldPrecision: 6,
                oldScale: 2);

            migrationBuilder.AddColumn<decimal>(
                name: "overtime_amount",
                schema: "hr",
                table: "payslips",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "overtime_items",
                schema: "hr",
                table: "payslips",
                type: "jsonb",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<int>(
                name: "overtime_minutes",
                schema: "hr",
                table: "payslips",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "pay_basis",
                schema: "hr",
                table: "payslips",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "Monthly");

            migrationBuilder.AddColumn<int>(
                name: "shortfall_minutes",
                schema: "hr",
                table: "payslips",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "overtime_settlements",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    overtime_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payroll_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payslip_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    year = table.Column<int>(type: "integer", nullable: false),
                    month = table.Column<int>(type: "integer", nullable: false),
                    paid_minutes = table.Column<int>(type: "integer", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    settled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("pk_overtime_settlements", x => x.id);
                    table.ForeignKey(
                        name: "fk_overtime_settlements_employees_employee_id",
                        column: x => x.employee_id,
                        principalSchema: "hr",
                        principalTable: "employees",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_overtime_settlements_overtime_requests_overtime_request_id",
                        column: x => x.overtime_request_id,
                        principalSchema: "hr",
                        principalTable: "overtime_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_overtime_settlements_payroll_run_payroll_run_id",
                        column: x => x.payroll_run_id,
                        principalSchema: "hr",
                        principalTable: "payroll_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_overtime_settlements_payslip_payslip_id",
                        column: x => x.payslip_id,
                        principalSchema: "hr",
                        principalTable: "payslips",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_overtime_settlements_employee_id",
                schema: "hr",
                table: "overtime_settlements",
                column: "employee_id");

            migrationBuilder.CreateIndex(
                name: "ix_overtime_settlements_facility_id",
                schema: "hr",
                table: "overtime_settlements",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_overtime_settlements_is_deleted",
                schema: "hr",
                table: "overtime_settlements",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_overtime_settlements_payroll_run_id",
                schema: "hr",
                table: "overtime_settlements",
                column: "payroll_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_overtime_settlements_payslip_id",
                schema: "hr",
                table: "overtime_settlements",
                column: "payslip_id");

            migrationBuilder.CreateIndex(
                name: "ux_overtime_settlements_request",
                schema: "hr",
                table: "overtime_settlements",
                column: "overtime_request_id",
                unique: true,
                filter: "is_deleted = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "overtime_settlements",
                schema: "hr");

            migrationBuilder.DropColumn(
                name: "pay_basis",
                schema: "hr",
                table: "salary_structures");

            migrationBuilder.DropColumn(
                name: "overtime_amount",
                schema: "hr",
                table: "payslips");

            migrationBuilder.DropColumn(
                name: "overtime_items",
                schema: "hr",
                table: "payslips");

            migrationBuilder.DropColumn(
                name: "overtime_minutes",
                schema: "hr",
                table: "payslips");

            migrationBuilder.DropColumn(
                name: "pay_basis",
                schema: "hr",
                table: "payslips");

            migrationBuilder.DropColumn(
                name: "shortfall_minutes",
                schema: "hr",
                table: "payslips");

            migrationBuilder.AlterColumn<decimal>(
                name: "payable_days",
                schema: "hr",
                table: "payslips",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(8,4)",
                oldPrecision: 8,
                oldScale: 4);

            migrationBuilder.AlterColumn<decimal>(
                name: "lop_days",
                schema: "hr",
                table: "payslips",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(8,4)",
                oldPrecision: 8,
                oldScale: 4);
        }
    }
}
