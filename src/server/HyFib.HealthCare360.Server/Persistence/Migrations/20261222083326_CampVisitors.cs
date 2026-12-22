using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CampVisitors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "camp_visitors",
                schema: "pharmacy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    camp_id = table.Column<Guid>(type: "uuid", nullable: false),
                    serial_number = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    age_years = table.Column<int>(type: "integer", nullable: false),
                    age_months = table.Column<int>(type: "integer", nullable: true),
                    phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    temperature = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: true),
                    temperature_unit = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    pulse = table.Column<int>(type: "integer", nullable: true),
                    respiratory_rate = table.Column<int>(type: "integer", nullable: true),
                    systolic_bp = table.Column<int>(type: "integer", nullable: true),
                    diastolic_bp = table.Column<int>(type: "integer", nullable: true),
                    sp_o2 = table.Column<int>(type: "integer", nullable: true),
                    height_cm = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: true),
                    weight_kg = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: true),
                    bmi = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: true),
                    blood_glucose = table.Column<decimal>(type: "numeric(6,1)", precision: 6, scale: 1, nullable: true),
                    glucose_timing = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    is_entered_in_error = table.Column<bool>(type: "boolean", nullable: false),
                    entered_in_error_reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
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
                    table.PrimaryKey("pk_camp_visitors", x => x.id);
                    table.ForeignKey(
                        name: "fk_camp_visitors_medical_camp_camp_id",
                        column: x => x.camp_id,
                        principalSchema: "pharmacy",
                        principalTable: "medical_camps",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_camp_visitors_camp_id_serial_number",
                schema: "pharmacy",
                table: "camp_visitors",
                columns: new[] { "camp_id", "serial_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_camp_visitors_facility_id",
                schema: "pharmacy",
                table: "camp_visitors",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_camp_visitors_is_deleted",
                schema: "pharmacy",
                table: "camp_visitors",
                column: "is_deleted");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "camp_visitors",
                schema: "pharmacy");
        }
    }
}
