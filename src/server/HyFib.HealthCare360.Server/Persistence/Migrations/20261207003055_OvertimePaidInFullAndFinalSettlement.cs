using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OvertimePaidInFullAndFinalSettlement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "payslip_id",
                schema: "hr",
                table: "overtime_settlements",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "payroll_run_id",
                schema: "hr",
                table: "overtime_settlements",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Overtime a full and final settlement paid has no payroll or payslip to point to. Requiring them again would lose that
            // it was paid, and a payroll would then pay it a second time; an empty id is no payroll either (the keys refuse it). So
            // the downgrade stops, saying why, while the ledger holds such a row.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM hr.overtime_settlements WHERE payroll_run_id IS NULL OR payslip_id IS NULL) THEN
                        RAISE EXCEPTION 'Overtime paid by a full and final settlement has no payroll: going back would lose that it was paid.';
                    END IF;
                END $$;
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "payslip_id",
                schema: "hr",
                table: "overtime_settlements",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "payroll_run_id",
                schema: "hr",
                table: "overtime_settlements",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
