using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PayrollProcessorsAndRejoinedSignIns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // One current employee record per sign-in: a separated record keeps its link, and a rejoiner's new record takes it.
            migrationBuilder.DropIndex(
                name: "ix_employees_user_id",
                schema: "hr",
                table: "employees");

            migrationBuilder.AddColumn<List<Guid>>(
                name: "processed_by_user_ids",
                schema: "hr",
                table: "payroll_runs",
                type: "uuid[]",
                nullable: false,
                // Runs processed before are kept with nobody listed: processed_by_user_id still holds who processed them last.
                defaultValueSql: "'{}'::uuid[]");

            migrationBuilder.CreateIndex(
                name: "ix_employees_user_id",
                schema: "hr",
                table: "employees",
                column: "user_id",
                unique: true,
                filter: "user_id IS NOT NULL AND status <> 'Separated' AND is_deleted = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_employees_user_id",
                schema: "hr",
                table: "employees");

            migrationBuilder.DropColumn(
                name: "processed_by_user_ids",
                schema: "hr",
                table: "payroll_runs");

            migrationBuilder.CreateIndex(
                name: "ix_employees_user_id",
                schema: "hr",
                table: "employees",
                column: "user_id",
                unique: true,
                filter: "user_id IS NOT NULL AND is_deleted = false");
        }
    }
}
