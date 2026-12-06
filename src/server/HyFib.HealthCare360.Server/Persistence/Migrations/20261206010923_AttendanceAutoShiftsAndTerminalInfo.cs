using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AttendanceAutoShiftsAndTerminalInfo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<List<Guid>>(
                name: "auto_shift_ids",
                schema: "hr",
                table: "employees",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<int>(
                name: "face_capacity",
                schema: "hr",
                table: "biometric_devices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "face_count",
                schema: "hr",
                table: "biometric_devices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "fingerprint_capacity",
                schema: "hr",
                table: "biometric_devices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "fingerprint_count",
                schema: "hr",
                table: "biometric_devices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "firmware",
                schema: "hr",
                table: "biometric_devices",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "info_read_at",
                schema: "hr",
                table: "biometric_devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "memory_warned_at",
                schema: "hr",
                table: "biometric_devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "record_capacity",
                schema: "hr",
                table: "biometric_devices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "record_count",
                schema: "hr",
                table: "biometric_devices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reported_model",
                schema: "hr",
                table: "biometric_devices",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "user_capacity",
                schema: "hr",
                table: "biometric_devices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "user_count",
                schema: "hr",
                table: "biometric_devices",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<List<Guid>>(
                name: "combined_shift_ids",
                schema: "hr",
                table: "attendance_days",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "auto_shift_ids",
                schema: "hr",
                table: "employees");

            migrationBuilder.DropColumn(
                name: "face_capacity",
                schema: "hr",
                table: "biometric_devices");

            migrationBuilder.DropColumn(
                name: "face_count",
                schema: "hr",
                table: "biometric_devices");

            migrationBuilder.DropColumn(
                name: "fingerprint_capacity",
                schema: "hr",
                table: "biometric_devices");

            migrationBuilder.DropColumn(
                name: "fingerprint_count",
                schema: "hr",
                table: "biometric_devices");

            migrationBuilder.DropColumn(
                name: "firmware",
                schema: "hr",
                table: "biometric_devices");

            migrationBuilder.DropColumn(
                name: "info_read_at",
                schema: "hr",
                table: "biometric_devices");

            migrationBuilder.DropColumn(
                name: "memory_warned_at",
                schema: "hr",
                table: "biometric_devices");

            migrationBuilder.DropColumn(
                name: "record_capacity",
                schema: "hr",
                table: "biometric_devices");

            migrationBuilder.DropColumn(
                name: "record_count",
                schema: "hr",
                table: "biometric_devices");

            migrationBuilder.DropColumn(
                name: "reported_model",
                schema: "hr",
                table: "biometric_devices");

            migrationBuilder.DropColumn(
                name: "user_capacity",
                schema: "hr",
                table: "biometric_devices");

            migrationBuilder.DropColumn(
                name: "user_count",
                schema: "hr",
                table: "biometric_devices");

            migrationBuilder.DropColumn(
                name: "combined_shift_ids",
                schema: "hr",
                table: "attendance_days");
        }
    }
}
