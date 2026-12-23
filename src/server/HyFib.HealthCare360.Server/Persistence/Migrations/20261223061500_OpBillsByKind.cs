using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OpBillsByKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Bills made until now hold whatever the visit had, tests and consultation together.
            migrationBuilder.AddColumn<string>(
                name: "op_kind",
                schema: "billing",
                table: "bills",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "Whole");

            migrationBuilder.DropIndex(
                name: "ix_bills_visit_id",
                schema: "billing",
                table: "bills");

            migrationBuilder.CreateIndex(
                name: "ix_bills_visit_id_op_kind",
                schema: "billing",
                table: "bills",
                columns: new[] { "visit_id", "op_kind" },
                unique: true,
                filter: "status = 'Draft' AND type = 'OutPatient' AND visit_id IS NOT NULL AND is_deleted = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_bills_visit_id_op_kind",
                schema: "billing",
                table: "bills");

            // Refused while a visit has two open drafts: finalize or discard one of them first.
            migrationBuilder.CreateIndex(
                name: "ix_bills_visit_id",
                schema: "billing",
                table: "bills",
                column: "visit_id",
                unique: true,
                filter: "status = 'Draft' AND type = 'OutPatient' AND visit_id IS NOT NULL AND is_deleted = false");

            migrationBuilder.DropColumn(
                name: "op_kind",
                schema: "billing",
                table: "bills");
        }
    }
}
