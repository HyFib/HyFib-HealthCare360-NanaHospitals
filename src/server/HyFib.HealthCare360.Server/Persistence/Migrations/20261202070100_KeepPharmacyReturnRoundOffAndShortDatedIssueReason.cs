using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KeepPharmacyReturnRoundOffAndShortDatedIssueReason : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "round_off",
                schema: "pharmacy",
                table: "sale_returns",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "short_expiry_reason",
                schema: "pharmacy",
                table: "ip_issue_lines",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "round_off",
                schema: "pharmacy",
                table: "sale_returns");

            migrationBuilder.DropColumn(
                name: "short_expiry_reason",
                schema: "pharmacy",
                table: "ip_issue_lines");
        }
    }
}
