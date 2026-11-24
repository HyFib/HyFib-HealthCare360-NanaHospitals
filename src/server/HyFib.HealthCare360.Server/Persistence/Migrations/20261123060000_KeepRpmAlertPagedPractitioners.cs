using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KeepRpmAlertPagedPractitioners : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<List<Guid>>(
                name: "paged_practitioner_ids",
                schema: "virtualcare",
                table: "rpm_alerts",
                type: "uuid[]",
                nullable: false,
                // Alerts raised before are kept with nobody listed: their escalation pages the department head.
                defaultValueSql: "'{}'::uuid[]");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "paged_practitioner_ids",
                schema: "virtualcare",
                table: "rpm_alerts");
        }
    }
}
