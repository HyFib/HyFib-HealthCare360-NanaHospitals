using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChargeReturnOf : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "return_of_charge_id",
                schema: "billing",
                table: "charges",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_charges_return_of_charge_id",
                schema: "billing",
                table: "charges",
                column: "return_of_charge_id");

            // Required: a ward return posted before this update names no charge, so a stay billed across the update would place
            // it by its name only, and one left on a draft final bill would go to the payer or the package although the patient
            // paid its interim bill. Each is linked here to the issue charge it returns, where that charge is one it can return.
            migrationBuilder.Sql(LinkEarlierReturnsSql);
        }

        /// <summary>
        /// Links each in-patient pharmacy return charge posted before this update (<c>pharmacy.ip.return</c>, its source the ward
        /// return line) to the issue charge it returns (<c>pharmacy.ip</c>, its source the issue line), when that charge is a live
        /// positive charge of the same patient, stay and service. A return whose issue cannot be found keeps no link and is
        /// placed by its name (docs/modules/billing.md).
        /// </summary>
        internal const string LinkEarlierReturnsSql = """
            UPDATE billing.charges AS r
            SET return_of_charge_id = o.id
            FROM pharmacy.ward_return_lines AS l
            JOIN billing.charges AS o ON o.source_module = 'pharmacy.ip' AND o.source_reference = l.ip_issue_line_id::text
            WHERE r.source_module = 'pharmacy.ip.return' AND r.source_reference = l.id::text
              AND r.return_of_charge_id IS NULL AND r.quantity < 0
              AND o.quantity > 0 AND o.status <> 'Cancelled' AND NOT o.is_deleted
              AND o.patient_id = r.patient_id AND o.admission_id = r.admission_id AND o.service_item_id = r.service_item_id;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_charges_return_of_charge_id",
                schema: "billing",
                table: "charges");

            migrationBuilder.DropColumn(
                name: "return_of_charge_id",
                schema: "billing",
                table: "charges");
        }
    }
}
