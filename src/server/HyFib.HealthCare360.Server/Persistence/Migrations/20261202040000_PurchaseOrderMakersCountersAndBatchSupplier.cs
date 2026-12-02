using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseOrderMakersCountersAndBatchSupplier : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_batches_store_id_item_id_batch_number_expiry_date_mrp",
                schema: "supplychain",
                table: "stock_batches");

            migrationBuilder.AddColumn<List<Guid>>(
                name: "counted_by_user_ids",
                schema: "supplychain",
                table: "stock_counts",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");

            migrationBuilder.AddColumn<List<Guid>>(
                name: "edited_by_user_ids",
                schema: "supplychain",
                table: "purchase_orders",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");

            migrationBuilder.AddColumn<Guid>(
                name: "submitted_by_user_id",
                schema: "supplychain",
                table: "purchase_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_stock_batches_batch_supplier",
                schema: "supplychain",
                table: "stock_batches",
                columns: new[] { "store_id", "item_id", "batch_number", "expiry_date", "mrp", "vendor_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_stock_batches_batch_supplier",
                schema: "supplychain",
                table: "stock_batches");

            migrationBuilder.DropColumn(
                name: "counted_by_user_ids",
                schema: "supplychain",
                table: "stock_counts");

            migrationBuilder.DropColumn(
                name: "edited_by_user_ids",
                schema: "supplychain",
                table: "purchase_orders");

            migrationBuilder.DropColumn(
                name: "submitted_by_user_id",
                schema: "supplychain",
                table: "purchase_orders");

            migrationBuilder.CreateIndex(
                name: "ix_stock_batches_store_id_item_id_batch_number_expiry_date_mrp",
                schema: "supplychain",
                table: "stock_batches",
                columns: new[] { "store_id", "item_id", "batch_number", "expiry_date", "mrp" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }
    }
}
