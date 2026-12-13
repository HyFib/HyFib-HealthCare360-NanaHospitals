using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DialysisOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "order_id",
                schema: "specialtycare",
                table: "dialysis_sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "dialysis_orders",
                schema: "specialtycare",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    visit_id = table.Column<Guid>(type: "uuid", nullable: true),
                    admission_id = table.Column<Guid>(type: "uuid", nullable: true),
                    order_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    service_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    sessions_ordered = table.Column<int>(type: "integer", nullable: false),
                    ordered_by_practitioner_id = table.Column<Guid>(type: "uuid", nullable: true),
                    priority = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ordered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("pk_dialysis_orders", x => x.id);
                    table.ForeignKey(
                        name: "fk_dialysis_orders_patients_patient_id",
                        column: x => x.patient_id,
                        principalSchema: "patients",
                        principalTable: "patients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_dialysis_sessions_order_id",
                schema: "specialtycare",
                table: "dialysis_sessions",
                column: "order_id");

            migrationBuilder.CreateIndex(
                name: "ix_dialysis_orders_facility_id",
                schema: "specialtycare",
                table: "dialysis_orders",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_dialysis_orders_is_deleted",
                schema: "specialtycare",
                table: "dialysis_orders",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_dialysis_orders_order_item_id",
                schema: "specialtycare",
                table: "dialysis_orders",
                column: "order_item_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_dialysis_orders_patient_id",
                schema: "specialtycare",
                table: "dialysis_orders",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "ix_dialysis_orders_status_ordered_at",
                schema: "specialtycare",
                table: "dialysis_orders",
                columns: new[] { "status", "ordered_at" });

            migrationBuilder.AddForeignKey(
                name: "fk_dialysis_sessions_dialysis_orders_order_id",
                schema: "specialtycare",
                table: "dialysis_sessions",
                column: "order_id",
                principalSchema: "specialtycare",
                principalTable: "dialysis_orders",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_dialysis_sessions_dialysis_orders_order_id",
                schema: "specialtycare",
                table: "dialysis_sessions");

            migrationBuilder.DropTable(
                name: "dialysis_orders",
                schema: "specialtycare");

            migrationBuilder.DropIndex(
                name: "ix_dialysis_sessions_order_id",
                schema: "specialtycare",
                table: "dialysis_sessions");

            migrationBuilder.DropColumn(
                name: "order_id",
                schema: "specialtycare",
                table: "dialysis_sessions");
        }
    }
}
