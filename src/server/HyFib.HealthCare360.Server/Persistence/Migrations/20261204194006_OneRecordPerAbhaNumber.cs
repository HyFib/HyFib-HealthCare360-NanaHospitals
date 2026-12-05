using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OneRecordPerAbhaNumber : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_patients_abha_number_index",
                schema: "patients",
                table: "patients");

            // Editing a record looked for the ABHA number and then saved, without the registration's locks, so two UHIDs could
            // hold one number. Should a database hold such a pair, the record registered first keeps the link and the other keeps
            // the number only as it shows it (masked, and encrypted), no longer found by it, so the index can be made without
            // stopping the upgrade. The desk then finds the record that has the number, for the two to be merged.
            migrationBuilder.Sql("""
                UPDATE patients.patients AS later SET abha_number_index = NULL
                WHERE later.abha_number_index IS NOT NULL AND NOT later.is_deleted
                  AND EXISTS (
                      SELECT 1 FROM patients.patients AS earlier
                      WHERE earlier.abha_number_index = later.abha_number_index AND NOT earlier.is_deleted
                        AND (earlier.registered_at, earlier.id) < (later.registered_at, later.id));
                """);

            migrationBuilder.CreateIndex(
                name: "ux_patients_abha_number_index",
                schema: "patients",
                table: "patients",
                column: "abha_number_index",
                unique: true,
                filter: "abha_number_index IS NOT NULL AND is_deleted = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_patients_abha_number_index",
                schema: "patients",
                table: "patients");

            migrationBuilder.CreateIndex(
                name: "ix_patients_abha_number_index",
                schema: "patients",
                table: "patients",
                column: "abha_number_index");
        }
    }
}
