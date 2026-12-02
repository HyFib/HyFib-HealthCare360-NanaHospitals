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

            migrationBuilder.AddColumn<List<Guid>>(
                name: "submitted_by_user_ids",
                schema: "supplychain",
                table: "purchase_orders",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");

            // An order waiting for approval now was last saved when it was submitted: whoever saved it submitted it, and may
            // not approve it. Who changed its draft before is not recorded anywhere this can read (the data-change audit trail
            // is not indexed by record, and is too large to scan here), nor who entered a pending count's counts.
            migrationBuilder.Sql(
                "UPDATE supplychain.purchase_orders SET submitted_by_user_ids = ARRAY[updated_by] WHERE status = 'Submitted' AND updated_by IS NOT NULL;");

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
                name: "submitted_by_user_ids",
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
