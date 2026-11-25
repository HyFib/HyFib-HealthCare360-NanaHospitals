using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MarkUnclassifiedMedicationOrdersHighAlert : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(Sql);
        }

        /// <summary>
        /// Before M6 a chart line whose drug the drug master could not classify was charted as not high-alert: a line typed
        /// in by hand on an in-patient e-prescription, or naming an item the master no longer has (removed since). One nurse
        /// could give it. New lines are charted high-alert (MedicationOrder.FromPrescriptionLine / FromPharmacyIssue, as ward
        /// orders typed in already were), so their doses need a witness; this re-classes the active lines charted before, so
        /// they need one too from the upgrade on. An uncountersigned, non-emergency verbal or telephone order among them holds
        /// its doses until the doctor countersigns, as a new one would. Stopped and completed lines, and doses given, are
        /// untouched.
        /// </summary>
        internal const string Sql = """
            UPDATE inpatient.medication_orders AS o
            SET is_high_alert = TRUE
            WHERE o.status = 'Active'
              AND NOT o.is_high_alert
              AND NOT o.is_deleted
              AND (o.drug_item_id IS NULL
                   OR NOT EXISTS (SELECT 1 FROM supplychain.items AS i WHERE i.id = o.drug_item_id AND NOT i.is_deleted));
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
