using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EarlyWarningChartsPewsMews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "obstetric_stage",
                schema: "clinical",
                table: "vital_signs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "respiratory_distress",
                schema: "clinical",
                table: "vital_signs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "delivered_on",
                schema: "clinical",
                table: "patient_alerts",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "chart",
                schema: "inpatient",
                table: "early_warning_escalations",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "News2");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "obstetric_stage",
                schema: "clinical",
                table: "vital_signs");

            migrationBuilder.DropColumn(
                name: "respiratory_distress",
                schema: "clinical",
                table: "vital_signs");

            migrationBuilder.DropColumn(
                name: "delivered_on",
                schema: "clinical",
                table: "patient_alerts");

            migrationBuilder.DropColumn(
                name: "chart",
                schema: "inpatient",
                table: "early_warning_escalations");
        }
    }
}
