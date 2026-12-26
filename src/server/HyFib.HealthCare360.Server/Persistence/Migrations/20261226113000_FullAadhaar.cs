using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FullAadhaar : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "aadhaar_cipher",
                schema: "patients",
                table: "patients",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "aadhaar_consent_at",
                schema: "patients",
                table: "patients",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "aadhaar_consent_by",
                schema: "patients",
                table: "patients",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "aadhaar_cipher",
                schema: "patients",
                table: "visitor_passes",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "aadhaar_consent_at",
                schema: "patients",
                table: "visitor_passes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "aadhaar_index",
                schema: "patients",
                table: "visitor_passes",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "attendant_aadhaar_cipher",
                schema: "inpatient",
                table: "admissions",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "attendant_aadhaar_consent_at",
                schema: "inpatient",
                table: "admissions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "attendant_aadhaar_consent_by",
                schema: "inpatient",
                table: "admissions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "attendant_aadhaar_index",
                schema: "inpatient",
                table: "admissions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "attendant_aadhaar_last4",
                schema: "inpatient",
                table: "admissions",
                type: "character varying(4)",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "aadhaar_cipher",
                schema: "pharmacy",
                table: "camp_visitors",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "aadhaar_consent_at",
                schema: "pharmacy",
                table: "camp_visitors",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "aadhaar_consent_by",
                schema: "pharmacy",
                table: "camp_visitors",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_visitor_passes_aadhaar_index",
                schema: "patients",
                table: "visitor_passes",
                column: "aadhaar_index",
                filter: "aadhaar_index IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_admissions_attendant_aadhaar_index",
                schema: "inpatient",
                table: "admissions",
                column: "attendant_aadhaar_index",
                filter: "attendant_aadhaar_index IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_visitor_passes_aadhaar_index",
                schema: "patients",
                table: "visitor_passes");

            migrationBuilder.DropIndex(
                name: "ix_admissions_attendant_aadhaar_index",
                schema: "inpatient",
                table: "admissions");

            migrationBuilder.DropColumn(
                name: "aadhaar_cipher",
                schema: "patients",
                table: "patients");

            migrationBuilder.DropColumn(
                name: "aadhaar_consent_at",
                schema: "patients",
                table: "patients");

            migrationBuilder.DropColumn(
                name: "aadhaar_consent_by",
                schema: "patients",
                table: "patients");

            migrationBuilder.DropColumn(
                name: "aadhaar_cipher",
                schema: "patients",
                table: "visitor_passes");

            migrationBuilder.DropColumn(
                name: "aadhaar_consent_at",
                schema: "patients",
                table: "visitor_passes");

            migrationBuilder.DropColumn(
                name: "aadhaar_index",
                schema: "patients",
                table: "visitor_passes");

            migrationBuilder.DropColumn(
                name: "attendant_aadhaar_cipher",
                schema: "inpatient",
                table: "admissions");

            migrationBuilder.DropColumn(
                name: "attendant_aadhaar_consent_at",
                schema: "inpatient",
                table: "admissions");

            migrationBuilder.DropColumn(
                name: "attendant_aadhaar_consent_by",
                schema: "inpatient",
                table: "admissions");

            migrationBuilder.DropColumn(
                name: "attendant_aadhaar_index",
                schema: "inpatient",
                table: "admissions");

            migrationBuilder.DropColumn(
                name: "attendant_aadhaar_last4",
                schema: "inpatient",
                table: "admissions");

            migrationBuilder.DropColumn(
                name: "aadhaar_cipher",
                schema: "pharmacy",
                table: "camp_visitors");

            migrationBuilder.DropColumn(
                name: "aadhaar_consent_at",
                schema: "pharmacy",
                table: "camp_visitors");

            migrationBuilder.DropColumn(
                name: "aadhaar_consent_by",
                schema: "pharmacy",
                table: "camp_visitors");
        }
    }
}
