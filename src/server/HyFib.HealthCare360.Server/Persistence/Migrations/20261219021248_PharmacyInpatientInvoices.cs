using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PharmacyInpatientInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "seller_gstin",
                schema: "pharmacy",
                table: "ward_returns",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "cgst_amount",
                schema: "pharmacy",
                table: "ward_return_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "gst_rate",
                schema: "pharmacy",
                table: "ward_return_lines",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "sgst_amount",
                schema: "pharmacy",
                table: "ward_return_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "taxable_amount",
                schema: "pharmacy",
                table: "ward_return_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "seller_gstin",
                schema: "pharmacy",
                table: "ip_issues",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "seller_legal_name",
                schema: "pharmacy",
                table: "ip_issues",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "seller_trade_name",
                schema: "pharmacy",
                table: "ip_issues",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "cgst_amount",
                schema: "pharmacy",
                table: "ip_issue_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "gst_rate",
                schema: "pharmacy",
                table: "ip_issue_lines",
                type: "numeric(6,2)",
                precision: 6,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "hsn_code",
                schema: "pharmacy",
                table: "ip_issue_lines",
                type: "character varying(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "sgst_amount",
                schema: "pharmacy",
                table: "ip_issue_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "taxable_amount",
                schema: "pharmacy",
                table: "ip_issue_lines",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "supplier_gstin",
                schema: "billing",
                table: "charges",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "supplier_gstin",
                schema: "billing",
                table: "bill_lines",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "seller_gstin",
                schema: "pharmacy",
                table: "ward_returns");

            migrationBuilder.DropColumn(
                name: "cgst_amount",
                schema: "pharmacy",
                table: "ward_return_lines");

            migrationBuilder.DropColumn(
                name: "gst_rate",
                schema: "pharmacy",
                table: "ward_return_lines");

            migrationBuilder.DropColumn(
                name: "sgst_amount",
                schema: "pharmacy",
                table: "ward_return_lines");

            migrationBuilder.DropColumn(
                name: "taxable_amount",
                schema: "pharmacy",
                table: "ward_return_lines");

            migrationBuilder.DropColumn(
                name: "seller_gstin",
                schema: "pharmacy",
                table: "ip_issues");

            migrationBuilder.DropColumn(
                name: "seller_legal_name",
                schema: "pharmacy",
                table: "ip_issues");

            migrationBuilder.DropColumn(
                name: "seller_trade_name",
                schema: "pharmacy",
                table: "ip_issues");

            migrationBuilder.DropColumn(
                name: "cgst_amount",
                schema: "pharmacy",
                table: "ip_issue_lines");

            migrationBuilder.DropColumn(
                name: "gst_rate",
                schema: "pharmacy",
                table: "ip_issue_lines");

            migrationBuilder.DropColumn(
                name: "hsn_code",
                schema: "pharmacy",
                table: "ip_issue_lines");

            migrationBuilder.DropColumn(
                name: "sgst_amount",
                schema: "pharmacy",
                table: "ip_issue_lines");

            migrationBuilder.DropColumn(
                name: "taxable_amount",
                schema: "pharmacy",
                table: "ip_issue_lines");

            migrationBuilder.DropColumn(
                name: "supplier_gstin",
                schema: "billing",
                table: "charges");

            migrationBuilder.DropColumn(
                name: "supplier_gstin",
                schema: "billing",
                table: "bill_lines");
        }
    }
}
