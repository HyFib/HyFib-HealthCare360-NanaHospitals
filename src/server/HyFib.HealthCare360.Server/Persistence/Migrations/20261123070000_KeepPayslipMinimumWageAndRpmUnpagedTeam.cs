using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KeepPayslipMinimumWageAndRpmUnpagedTeam : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<List<Guid>>(
                name: "unpaged_practitioner_ids",
                schema: "virtualcare",
                table: "rpm_alerts",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");

            migrationBuilder.AddColumn<decimal>(
                name: "minimum_wage",
                schema: "hr",
                table: "payslips",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "unpaged_practitioner_ids",
                schema: "virtualcare",
                table: "rpm_alerts");

            migrationBuilder.DropColumn(
                name: "minimum_wage",
                schema: "hr",
                table: "payslips");
        }
    }
}
