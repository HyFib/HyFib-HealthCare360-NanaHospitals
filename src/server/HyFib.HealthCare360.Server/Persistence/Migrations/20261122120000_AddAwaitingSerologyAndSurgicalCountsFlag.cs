using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAwaitingSerologyAndSurgicalCountsFlag : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "counts_waived_at",
                schema: "specialtycare",
                table: "surgery_bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "counts_waived_by_name",
                schema: "specialtycare",
                table: "surgery_bookings",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "counts_waived_by_user_id",
                schema: "specialtycare",
                table: "surgery_bookings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "counts_waived_reason",
                schema: "specialtycare",
                table: "surgery_bookings",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "needs_no_surgical_counts",
                schema: "org",
                table: "service_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "rescreening_overdue",
                schema: "specialtycare",
                table: "dialysis_sessions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "rescreening_override_by_name",
                schema: "specialtycare",
                table: "dialysis_sessions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rescreening_override_by_user_id",
                schema: "specialtycare",
                table: "dialysis_sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "rescreening_override_reason",
                schema: "specialtycare",
                table: "dialysis_sessions",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "counts_waived_at",
                schema: "specialtycare",
                table: "surgery_bookings");

            migrationBuilder.DropColumn(
                name: "counts_waived_by_name",
                schema: "specialtycare",
                table: "surgery_bookings");

            migrationBuilder.DropColumn(
                name: "counts_waived_by_user_id",
                schema: "specialtycare",
                table: "surgery_bookings");

            migrationBuilder.DropColumn(
                name: "counts_waived_reason",
                schema: "specialtycare",
                table: "surgery_bookings");

            migrationBuilder.DropColumn(
                name: "needs_no_surgical_counts",
                schema: "org",
                table: "service_items");

            migrationBuilder.DropColumn(
                name: "rescreening_overdue",
                schema: "specialtycare",
                table: "dialysis_sessions");

            migrationBuilder.DropColumn(
                name: "rescreening_override_by_name",
                schema: "specialtycare",
                table: "dialysis_sessions");

            migrationBuilder.DropColumn(
                name: "rescreening_override_by_user_id",
                schema: "specialtycare",
                table: "dialysis_sessions");

            migrationBuilder.DropColumn(
                name: "rescreening_override_reason",
                schema: "specialtycare",
                table: "dialysis_sessions");
        }
    }
}
