using HyFib.HealthCare360.Modules.Clinical.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OneOpenEncounterPerVisitAndDoctor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Two unsigned encounters of one doctor on one visit, started on or after the rule's first day in a database that
            // kept running the release before (whose starts looked for the open encounter, then saved), would make the index
            // fail: the check stops the upgrade first, naming them, and changes nothing, as they are the doctor's notes
            // (OpenEncounterDuplicates; DEPLOYMENT.md, "Before upgrading: two unsigned encounters of one doctor on one visit").
            migrationBuilder.Sql(OpenEncounterDuplicates.StopUpgradeSql);

            migrationBuilder.CreateIndex(
                name: "ux_encounters_one_open_per_visit_and_doctor",
                schema: "clinical",
                table: "encounters",
                columns: new[] { "visit_id", "practitioner_id" },
                unique: true,
                filter: "visit_id IS NOT NULL AND status = 'InProgress' AND is_deleted = false AND started_at >= TIMESTAMPTZ '2026-11-23 00:00:00+05:30'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_encounters_one_open_per_visit_and_doctor",
                schema: "clinical",
                table: "encounters");
        }
    }
}
