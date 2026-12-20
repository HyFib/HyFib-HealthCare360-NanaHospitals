using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PharmacySaleSellerGstin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "seller_gstin",
                schema: "pharmacy",
                table: "sales",
                type: "character varying(15)",
                maxLength: 15,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "seller_legal_name",
                schema: "pharmacy",
                table: "sales",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "seller_trade_name",
                schema: "pharmacy",
                table: "sales",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "seller_gstin",
                schema: "pharmacy",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "seller_legal_name",
                schema: "pharmacy",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "seller_trade_name",
                schema: "pharmacy",
                table: "sales");
        }
    }
}
