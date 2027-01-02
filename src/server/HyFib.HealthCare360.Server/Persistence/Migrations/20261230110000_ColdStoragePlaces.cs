using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ColdStoragePlaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cold_storage_places",
                schema: "supplychain",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rack = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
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
                    table.PrimaryKey("pk_cold_storage_places", x => x.id);
                    table.ForeignKey(
                        name: "fk_cold_storage_places_cold_storage_units_unit_id",
                        column: x => x.unit_id,
                        principalSchema: "supplychain",
                        principalTable: "cold_storage_units",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_cold_storage_places_items_item_id",
                        column: x => x.item_id,
                        principalSchema: "supplychain",
                        principalTable: "items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_cold_storage_places_stores_store_id",
                        column: x => x.store_id,
                        principalSchema: "supplychain",
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_cold_storage_places_facility_id",
                schema: "supplychain",
                table: "cold_storage_places",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_cold_storage_places_is_deleted",
                schema: "supplychain",
                table: "cold_storage_places",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_cold_storage_places_item_id",
                schema: "supplychain",
                table: "cold_storage_places",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_cold_storage_places_store_id_item_id",
                schema: "supplychain",
                table: "cold_storage_places",
                columns: new[] { "store_id", "item_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_cold_storage_places_unit_id",
                schema: "supplychain",
                table: "cold_storage_places",
                column: "unit_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cold_storage_places",
                schema: "supplychain");
        }
    }
}
