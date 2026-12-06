using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RptSupplierPaymentsUqcSaleCost : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "unit_cost",
                schema: "pharmacy",
                table: "sale_items",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "uqc",
                schema: "supplychain",
                table: "items",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "vendor_opening_balances",
                schema: "supplychain",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vendor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    as_of = table.Column<DateOnly>(type: "date", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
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
                    table.PrimaryKey("pk_vendor_opening_balances", x => x.id);
                    table.ForeignKey(
                        name: "fk_vendor_opening_balances_vendors_vendor_id",
                        column: x => x.vendor_id,
                        principalSchema: "supplychain",
                        principalTable: "vendors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "vendor_payments",
                schema: "supplychain",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    vendor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    paid_on = table.Column<DateOnly>(type: "date", nullable: false),
                    mode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    reference = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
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
                    table.PrimaryKey("pk_vendor_payments", x => x.id);
                    table.ForeignKey(
                        name: "fk_vendor_payments_vendors_vendor_id",
                        column: x => x.vendor_id,
                        principalSchema: "supplychain",
                        principalTable: "vendors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "vendor_payment_allocations",
                schema: "supplychain",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    vendor_payment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    goods_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vendor_payment_allocations", x => x.id);
                    table.ForeignKey(
                        name: "fk_vendor_payment_allocations_goods_receipts_goods_receipt_id",
                        column: x => x.goods_receipt_id,
                        principalSchema: "supplychain",
                        principalTable: "goods_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_vendor_payment_allocations_vendor_payment_vendor_payment_id",
                        column: x => x.vendor_payment_id,
                        principalSchema: "supplychain",
                        principalTable: "vendor_payments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_vendor_opening_balances_facility_id",
                schema: "supplychain",
                table: "vendor_opening_balances",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_vendor_opening_balances_facility_id_vendor_id",
                schema: "supplychain",
                table: "vendor_opening_balances",
                columns: new[] { "facility_id", "vendor_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_vendor_opening_balances_is_deleted",
                schema: "supplychain",
                table: "vendor_opening_balances",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_vendor_opening_balances_vendor_id",
                schema: "supplychain",
                table: "vendor_opening_balances",
                column: "vendor_id");

            migrationBuilder.CreateIndex(
                name: "ix_vendor_payment_allocations_goods_receipt_id",
                schema: "supplychain",
                table: "vendor_payment_allocations",
                column: "goods_receipt_id");

            migrationBuilder.CreateIndex(
                name: "ix_vendor_payment_allocations_vendor_payment_id",
                schema: "supplychain",
                table: "vendor_payment_allocations",
                column: "vendor_payment_id");

            migrationBuilder.CreateIndex(
                name: "ix_vendor_payments_facility_id",
                schema: "supplychain",
                table: "vendor_payments",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_vendor_payments_facility_id_number",
                schema: "supplychain",
                table: "vendor_payments",
                columns: new[] { "facility_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_vendor_payments_facility_id_vendor_id_paid_on",
                schema: "supplychain",
                table: "vendor_payments",
                columns: new[] { "facility_id", "vendor_id", "paid_on" });

            migrationBuilder.CreateIndex(
                name: "ix_vendor_payments_is_deleted",
                schema: "supplychain",
                table: "vendor_payments",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_vendor_payments_vendor_id",
                schema: "supplychain",
                table: "vendor_payments",
                column: "vendor_id");

            // hand-written: begin
            // Sales made before the cost was kept on the line are valued at their batch's purchase rate as it stands now: the best
            // figure there is, and the one the margin report used for them until now.
            migrationBuilder.Sql(
                "UPDATE pharmacy.sale_items AS si SET unit_cost = b.purchase_rate FROM supplychain.stock_batches AS b WHERE b.id = si.batch_id AND si.unit_cost IS NULL;");
            // hand-written: end
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "vendor_opening_balances",
                schema: "supplychain");

            migrationBuilder.DropTable(
                name: "vendor_payment_allocations",
                schema: "supplychain");

            migrationBuilder.DropTable(
                name: "vendor_payments",
                schema: "supplychain");

            migrationBuilder.DropColumn(
                name: "unit_cost",
                schema: "pharmacy",
                table: "sale_items");

            migrationBuilder.DropColumn(
                name: "uqc",
                schema: "supplychain",
                table: "items");
        }
    }
}
