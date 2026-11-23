using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EmergencyCaseDeparture : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "certificate_override_reason",
                schema: "clinical",
                table: "emergency_cases",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "certificate_pending_post_mortem",
                schema: "clinical",
                table: "emergency_cases",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "death_certificate_id",
                schema: "clinical",
                table: "emergency_cases",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "death_certificate_number",
                schema: "clinical",
                table: "emergency_cases",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "died_at",
                schema: "clinical",
                table: "emergency_cases",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "disposition_approval_id",
                schema: "clinical",
                table: "emergency_cases",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "disposition_approved_by_name",
                schema: "clinical",
                table: "emergency_cases",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "disposition_approved_by_user_id",
                schema: "clinical",
                table: "emergency_cases",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "police_informed_by",
                schema: "clinical",
                table: "emergency_cases",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "police_intimated_at",
                schema: "clinical",
                table: "emergency_cases",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "police_reference",
                schema: "clinical",
                table: "emergency_cases",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "police_station",
                schema: "clinical",
                table: "emergency_cases",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "certificate_override_reason",
                schema: "clinical",
                table: "emergency_cases");

            migrationBuilder.DropColumn(
                name: "certificate_pending_post_mortem",
                schema: "clinical",
                table: "emergency_cases");

            migrationBuilder.DropColumn(
                name: "death_certificate_id",
                schema: "clinical",
                table: "emergency_cases");

            migrationBuilder.DropColumn(
                name: "death_certificate_number",
                schema: "clinical",
                table: "emergency_cases");

            migrationBuilder.DropColumn(
                name: "died_at",
                schema: "clinical",
                table: "emergency_cases");

            migrationBuilder.DropColumn(
                name: "disposition_approval_id",
                schema: "clinical",
                table: "emergency_cases");

            migrationBuilder.DropColumn(
                name: "disposition_approved_by_name",
                schema: "clinical",
                table: "emergency_cases");

            migrationBuilder.DropColumn(
                name: "disposition_approved_by_user_id",
                schema: "clinical",
                table: "emergency_cases");

            migrationBuilder.DropColumn(
                name: "police_informed_by",
                schema: "clinical",
                table: "emergency_cases");

            migrationBuilder.DropColumn(
                name: "police_intimated_at",
                schema: "clinical",
                table: "emergency_cases");

            migrationBuilder.DropColumn(
                name: "police_reference",
                schema: "clinical",
                table: "emergency_cases");

            migrationBuilder.DropColumn(
                name: "police_station",
                schema: "clinical",
                table: "emergency_cases");
        }
    }
}
