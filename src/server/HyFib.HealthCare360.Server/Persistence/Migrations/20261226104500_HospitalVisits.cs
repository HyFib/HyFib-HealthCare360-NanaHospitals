using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HospitalVisits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Every pass issued until now was for a patient's visitor or a general one.
            migrationBuilder.AddColumn<string>(
                name: "kind",
                schema: "patients",
                table: "visitor_passes",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "Patient");

            migrationBuilder.AddColumn<string>(
                name: "organisation",
                schema: "patients",
                table: "visitor_passes",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "person_to_meet",
                schema: "patients",
                table: "visitor_passes",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "work_done",
                schema: "patients",
                table: "visitor_passes",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "work_finished",
                schema: "patients",
                table: "visitor_passes",
                type: "boolean",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "kind",
                schema: "patients",
                table: "visitor_passes");

            migrationBuilder.DropColumn(
                name: "organisation",
                schema: "patients",
                table: "visitor_passes");

            migrationBuilder.DropColumn(
                name: "person_to_meet",
                schema: "patients",
                table: "visitor_passes");

            migrationBuilder.DropColumn(
                name: "work_done",
                schema: "patients",
                table: "visitor_passes");

            migrationBuilder.DropColumn(
                name: "work_finished",
                schema: "patients",
                table: "visitor_passes");
        }
    }
}
