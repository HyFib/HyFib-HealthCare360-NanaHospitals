using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StoreVitalSignsPewsSwitch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Whether PEWS was switched on where each set was recorded, so a child's set reads as it was scored then. Sets
            // already recorded predate PEWS (this release brings it, switched off): none was scored on it, so false.
            migrationBuilder.AddColumn<bool>(
                name: "pews_enabled",
                schema: "clinical",
                table: "vital_signs",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "pews_enabled",
                schema: "clinical",
                table: "vital_signs");
        }
    }
}
