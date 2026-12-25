using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CampRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "aadhaar_index",
                schema: "pharmacy",
                table: "camp_visitors",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "aadhaar_last4",
                schema: "pharmacy",
                table: "camp_visitors",
                type: "character varying(4)",
                maxLength: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "alternate_phone",
                schema: "pharmacy",
                table: "camp_visitors",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_camp_visitors_alternate_phone",
                schema: "pharmacy",
                table: "camp_visitors",
                column: "alternate_phone");

            migrationBuilder.CreateIndex(
                name: "ix_camp_visitors_phone",
                schema: "pharmacy",
                table: "camp_visitors",
                column: "phone");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_camp_visitors_alternate_phone",
                schema: "pharmacy",
                table: "camp_visitors");

            migrationBuilder.DropIndex(
                name: "ix_camp_visitors_phone",
                schema: "pharmacy",
                table: "camp_visitors");

            migrationBuilder.DropColumn(
                name: "aadhaar_index",
                schema: "pharmacy",
                table: "camp_visitors");

            migrationBuilder.DropColumn(
                name: "aadhaar_last4",
                schema: "pharmacy",
                table: "camp_visitors");

            migrationBuilder.DropColumn(
                name: "alternate_phone",
                schema: "pharmacy",
                table: "camp_visitors");
        }
    }
}
