using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PharmacyStoreSupplies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "pharmacy_gstin",
                schema: "supplychain",
                table: "vendor_payable_adjustments",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_pharmacy_return",
                schema: "supplychain",
                table: "stock_transfers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "seller_gstin",
                schema: "supplychain",
                table: "stock_transfers",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "cgst_amount",
                schema: "supplychain",
                table: "stock_transfer_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "hsn_code",
                schema: "supplychain",
                table: "stock_transfer_lines",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "sgst_amount",
                schema: "supplychain",
                table: "stock_transfer_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "taxable_amount",
                schema: "supplychain",
                table: "stock_transfer_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "seller_gstin",
                schema: "supplychain",
                table: "indent_issues",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "cgst_amount",
                schema: "supplychain",
                table: "indent_issue_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "gst_rate",
                schema: "supplychain",
                table: "indent_issue_lines",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "hsn_code",
                schema: "supplychain",
                table: "indent_issue_lines",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "sgst_amount",
                schema: "supplychain",
                table: "indent_issue_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "taxable_amount",
                schema: "supplychain",
                table: "indent_issue_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "pharmacy_gstin",
                schema: "supplychain",
                table: "vendor_payable_adjustments");

            migrationBuilder.DropColumn(
                name: "is_pharmacy_return",
                schema: "supplychain",
                table: "stock_transfers");

            migrationBuilder.DropColumn(
                name: "seller_gstin",
                schema: "supplychain",
                table: "stock_transfers");

            migrationBuilder.DropColumn(
                name: "cgst_amount",
                schema: "supplychain",
                table: "stock_transfer_lines");

            migrationBuilder.DropColumn(
                name: "hsn_code",
                schema: "supplychain",
                table: "stock_transfer_lines");

            migrationBuilder.DropColumn(
                name: "sgst_amount",
                schema: "supplychain",
                table: "stock_transfer_lines");

            migrationBuilder.DropColumn(
                name: "taxable_amount",
                schema: "supplychain",
                table: "stock_transfer_lines");

            migrationBuilder.DropColumn(
                name: "seller_gstin",
                schema: "supplychain",
                table: "indent_issues");

            migrationBuilder.DropColumn(
                name: "cgst_amount",
                schema: "supplychain",
                table: "indent_issue_lines");

            migrationBuilder.DropColumn(
                name: "gst_rate",
                schema: "supplychain",
                table: "indent_issue_lines");

            migrationBuilder.DropColumn(
                name: "hsn_code",
                schema: "supplychain",
                table: "indent_issue_lines");

            migrationBuilder.DropColumn(
                name: "sgst_amount",
                schema: "supplychain",
                table: "indent_issue_lines");

            migrationBuilder.DropColumn(
                name: "taxable_amount",
                schema: "supplychain",
                table: "indent_issue_lines");
        }
    }
}
