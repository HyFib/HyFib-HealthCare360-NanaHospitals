using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGoodsReceiptRateVarianceApproval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "rate_variance_approval_id",
                schema: "supplychain",
                table: "goods_receipts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_goods_receipts_rate_variance_approval_id",
                schema: "supplychain",
                table: "goods_receipts",
                column: "rate_variance_approval_id",
                unique: true,
                filter: "rate_variance_approval_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_goods_receipts_rate_variance_approval_id",
                schema: "supplychain",
                table: "goods_receipts");

            migrationBuilder.DropColumn(
                name: "rate_variance_approval_id",
                schema: "supplychain",
                table: "goods_receipts");
        }
    }
}
