using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RoomFoodOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "offered_to_rooms",
                schema: "supportservices",
                table: "menu_items",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateTable(
                name: "room_order_points",
                schema: "supportservices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bed_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("pk_room_order_points", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "room_orders",
                schema: "supportservices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_number = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    point_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bed_id = table.Column<Guid>(type: "uuid", nullable: false),
                    admission_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    @for = table.Column<string>(name: "for", type: "character varying(64)", maxLength: 64, nullable: false),
                    notes = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    placed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    dispatched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    delivered_by_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_as = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    cancelled_by_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    charged_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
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
                    table.PrimaryKey("pk_room_orders", x => x.id);
                    table.ForeignKey(
                        name: "fk_room_orders_room_order_point_point_id",
                        column: x => x.point_id,
                        principalSchema: "supportservices",
                        principalTable: "room_order_points",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "room_order_lines",
                schema: "supportservices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    menu_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    gst_rate = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    price_includes_gst = table.Column<bool>(type: "boolean", nullable: false),
                    hsn_sac = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    charge_id = table.Column<Guid>(type: "uuid", nullable: true),
                    charged_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_room_order_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_room_order_lines_room_orders_room_order_id",
                        column: x => x.room_order_id,
                        principalSchema: "supportservices",
                        principalTable: "room_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_room_order_lines_menu_item_id",
                schema: "supportservices",
                table: "room_order_lines",
                column: "menu_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_room_order_lines_room_order_id",
                schema: "supportservices",
                table: "room_order_lines",
                column: "room_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_room_order_points_bed_id",
                schema: "supportservices",
                table: "room_order_points",
                column: "bed_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_room_order_points_facility_id",
                schema: "supportservices",
                table: "room_order_points",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_room_order_points_is_deleted",
                schema: "supportservices",
                table: "room_order_points",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_room_order_points_token",
                schema: "supportservices",
                table: "room_order_points",
                column: "token",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_room_orders_admission_id_business_date",
                schema: "supportservices",
                table: "room_orders",
                columns: new[] { "admission_id", "business_date" });

            migrationBuilder.CreateIndex(
                name: "ix_room_orders_cancelled_at",
                schema: "supportservices",
                table: "room_orders",
                column: "cancelled_at");

            migrationBuilder.CreateIndex(
                name: "ix_room_orders_delivered_at",
                schema: "supportservices",
                table: "room_orders",
                column: "delivered_at");

            migrationBuilder.CreateIndex(
                name: "ix_room_orders_facility_id",
                schema: "supportservices",
                table: "room_orders",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_room_orders_is_deleted",
                schema: "supportservices",
                table: "room_orders",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_room_orders_order_number",
                schema: "supportservices",
                table: "room_orders",
                column: "order_number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_room_orders_patient_id",
                schema: "supportservices",
                table: "room_orders",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "ix_room_orders_point_id_status",
                schema: "supportservices",
                table: "room_orders",
                columns: new[] { "point_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_room_orders_status_placed_at",
                schema: "supportservices",
                table: "room_orders",
                columns: new[] { "status", "placed_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "room_order_lines",
                schema: "supportservices");

            migrationBuilder.DropTable(
                name: "room_orders",
                schema: "supportservices");

            migrationBuilder.DropTable(
                name: "room_order_points",
                schema: "supportservices");

            migrationBuilder.DropColumn(
                name: "offered_to_rooms",
                schema: "supportservices",
                table: "menu_items");
        }
    }
}
