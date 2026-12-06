using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OpwMandatoryOutpatientJourney : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "visit_id",
                schema: "clinical",
                table: "vital_signs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "origin",
                schema: "patients",
                table: "visits",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "visit_id",
                schema: "pharmacy",
                table: "sales",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "remainder",
                schema: "pharmacy",
                table: "queue_entries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "no_medicines_prescribed",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    visit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    practitioner_id = table.Column<Guid>(type: "uuid", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("pk_no_medicines_prescribed", x => x.id);
                    table.ForeignKey(
                        name: "fk_no_medicines_prescribed_patients_patient_id",
                        column: x => x.patient_id,
                        principalSchema: "patients",
                        principalTable: "patients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_no_medicines_prescribed_visits_visit_id",
                        column: x => x.visit_id,
                        principalSchema: "patients",
                        principalTable: "visits",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "visit_journey_overrides",
                schema: "patients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    visit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    step = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    hold_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    pending = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    overridden_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    overridden_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("pk_visit_journey_overrides", x => x.id);
                    table.ForeignKey(
                        name: "fk_visit_journey_overrides_patients_patient_id",
                        column: x => x.patient_id,
                        principalSchema: "patients",
                        principalTable: "patients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_visit_journey_overrides_visits_visit_id",
                        column: x => x.visit_id,
                        principalSchema: "patients",
                        principalTable: "visits",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "vitals_not_taken",
                schema: "clinical",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    visit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("pk_vitals_not_taken", x => x.id);
                    table.ForeignKey(
                        name: "fk_vitals_not_taken_patients_patient_id",
                        column: x => x.patient_id,
                        principalSchema: "patients",
                        principalTable: "patients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_vitals_not_taken_visits_visit_id",
                        column: x => x.visit_id,
                        principalSchema: "patients",
                        principalTable: "visits",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_vital_signs_visit_id",
                schema: "clinical",
                table: "vital_signs",
                column: "visit_id",
                filter: "visit_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_sales_visit_id",
                schema: "pharmacy",
                table: "sales",
                column: "visit_id",
                filter: "visit_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_queue_entries_visit_id",
                schema: "pharmacy",
                table: "queue_entries",
                column: "visit_id",
                filter: "visit_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_no_medicines_prescribed_facility_id",
                schema: "clinical",
                table: "no_medicines_prescribed",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_no_medicines_prescribed_is_deleted",
                schema: "clinical",
                table: "no_medicines_prescribed",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_no_medicines_prescribed_patient_id",
                schema: "clinical",
                table: "no_medicines_prescribed",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "ux_no_medicines_prescribed_visit",
                schema: "clinical",
                table: "no_medicines_prescribed",
                column: "visit_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_visit_journey_overrides_facility_id",
                schema: "patients",
                table: "visit_journey_overrides",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_visit_journey_overrides_is_deleted",
                schema: "patients",
                table: "visit_journey_overrides",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_visit_journey_overrides_patient_id",
                schema: "patients",
                table: "visit_journey_overrides",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "ux_visit_journey_overrides_visit_step",
                schema: "patients",
                table: "visit_journey_overrides",
                columns: new[] { "visit_id", "step" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_vitals_not_taken_facility_id",
                schema: "clinical",
                table: "vitals_not_taken",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_vitals_not_taken_is_deleted",
                schema: "clinical",
                table: "vitals_not_taken",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_vitals_not_taken_patient_id",
                schema: "clinical",
                table: "vitals_not_taken",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "ux_vitals_not_taken_visit",
                schema: "clinical",
                table: "vitals_not_taken",
                column: "visit_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "no_medicines_prescribed",
                schema: "clinical");

            migrationBuilder.DropTable(
                name: "visit_journey_overrides",
                schema: "patients");

            migrationBuilder.DropTable(
                name: "vitals_not_taken",
                schema: "clinical");

            migrationBuilder.DropIndex(
                name: "ix_vital_signs_visit_id",
                schema: "clinical",
                table: "vital_signs");

            migrationBuilder.DropIndex(
                name: "ix_sales_visit_id",
                schema: "pharmacy",
                table: "sales");

            migrationBuilder.DropIndex(
                name: "ix_queue_entries_visit_id",
                schema: "pharmacy",
                table: "queue_entries");

            migrationBuilder.DropColumn(
                name: "visit_id",
                schema: "clinical",
                table: "vital_signs");

            migrationBuilder.DropColumn(
                name: "origin",
                schema: "patients",
                table: "visits");

            migrationBuilder.DropColumn(
                name: "visit_id",
                schema: "pharmacy",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "remainder",
                schema: "pharmacy",
                table: "queue_entries");
        }
    }
}
