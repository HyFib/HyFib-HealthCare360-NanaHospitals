using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MedicalCampMedicines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "medical_camps",
                schema: "pharmacy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    camp_date = table.Column<DateOnly>(type: "date", nullable: false),
                    place = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    organiser = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    doctor_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    people_seen = table.Column<int>(type: "integer", nullable: true),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    last_moved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("pk_medical_camps", x => x.id);
                    table.ForeignKey(
                        name: "fk_medical_camps_stores_store_id",
                        column: x => x.store_id,
                        principalSchema: "supplychain",
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "camp_issues",
                schema: "pharmacy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    camp_id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    issued_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    remarks = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    seller_gstin = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: true),
                    last_returned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("pk_camp_issues", x => x.id);
                    table.ForeignKey(
                        name: "fk_camp_issues_medical_camp_camp_id",
                        column: x => x.camp_id,
                        principalSchema: "pharmacy",
                        principalTable: "medical_camps",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_camp_issues_stores_store_id",
                        column: x => x.store_id,
                        principalSchema: "supplychain",
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "camp_issue_lines",
                schema: "pharmacy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    camp_issue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    hsn_code = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    batch_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    expiry_date = table.Column<DateOnly>(type: "date", nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    returned_quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    unit_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    unit_mrp = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    gst_rate = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_camp_issue_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_camp_issue_lines_camp_issues_camp_issue_id",
                        column: x => x.camp_issue_id,
                        principalSchema: "pharmacy",
                        principalTable: "camp_issues",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_camp_issue_lines_items_item_id",
                        column: x => x.item_id,
                        principalSchema: "supplychain",
                        principalTable: "items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_camp_issue_lines_stock_batches_batch_id",
                        column: x => x.batch_id,
                        principalSchema: "supplychain",
                        principalTable: "stock_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_camp_issue_lines_batch_id",
                schema: "pharmacy",
                table: "camp_issue_lines",
                column: "batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_camp_issue_lines_camp_issue_id",
                schema: "pharmacy",
                table: "camp_issue_lines",
                column: "camp_issue_id");

            migrationBuilder.CreateIndex(
                name: "ix_camp_issue_lines_item_id",
                schema: "pharmacy",
                table: "camp_issue_lines",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_camp_issues_camp_id_issued_at",
                schema: "pharmacy",
                table: "camp_issues",
                columns: new[] { "camp_id", "issued_at" });

            migrationBuilder.CreateIndex(
                name: "ix_camp_issues_facility_id",
                schema: "pharmacy",
                table: "camp_issues",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_camp_issues_is_deleted",
                schema: "pharmacy",
                table: "camp_issues",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_camp_issues_number",
                schema: "pharmacy",
                table: "camp_issues",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_camp_issues_store_id",
                schema: "pharmacy",
                table: "camp_issues",
                column: "store_id");

            migrationBuilder.CreateIndex(
                name: "ix_medical_camps_camp_date",
                schema: "pharmacy",
                table: "medical_camps",
                column: "camp_date");

            migrationBuilder.CreateIndex(
                name: "ix_medical_camps_facility_id",
                schema: "pharmacy",
                table: "medical_camps",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_medical_camps_is_deleted",
                schema: "pharmacy",
                table: "medical_camps",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_medical_camps_number",
                schema: "pharmacy",
                table: "medical_camps",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_medical_camps_store_id",
                schema: "pharmacy",
                table: "medical_camps",
                column: "store_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "camp_issue_lines",
                schema: "pharmacy");

            migrationBuilder.DropTable(
                name: "camp_issues",
                schema: "pharmacy");

            migrationBuilder.DropTable(
                name: "medical_camps",
                schema: "pharmacy");
        }
    }
}
