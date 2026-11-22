using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWardOrderToAntimicrobialApprovals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "drug_item_id",
                schema: "clinical",
                table: "antimicrobial_approvals",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "first_dose_due_by",
                schema: "clinical",
                table: "antimicrobial_approvals",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "follows_rejection",
                schema: "clinical",
                table: "antimicrobial_approvals",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "prescribed_by_practitioner_id",
                schema: "clinical",
                table: "antimicrobial_approvals",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "visit_id",
                schema: "clinical",
                table: "antimicrobial_approvals",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ward_order_id",
                schema: "clinical",
                table: "antimicrobial_approvals",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "withdrawn_at",
                schema: "clinical",
                table: "antimicrobial_approvals",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "withdrawn_reason",
                schema: "clinical",
                table: "antimicrobial_approvals",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_antimicrobial_approvals_ward_order_id",
                schema: "clinical",
                table: "antimicrobial_approvals",
                column: "ward_order_id",
                unique: true);

            // Requests raised before this update have no visit; and a prescription cancelled or a stay ended before it left
            // its requests pending, which would sit in the team's queue and carry their first-dose window over.
            migrationBuilder.Sql(CloseEarlierRequestsSql);
        }

        /// <summary>
        /// Brings the requests raised before this update into line with what is now recorded as they are raised and closed:
        /// each takes its prescription's visit, and one still pending whose prescription was cancelled, or whose stay ended,
        /// before the update is withdrawn, as the prescription's cancel or the discharge now withdraws it.
        /// </summary>
        internal const string CloseEarlierRequestsSql = """
            UPDATE clinical.antimicrobial_approvals AS a
            SET visit_id = p.visit_id
            FROM clinical.prescriptions AS p
            WHERE a.prescription_id = p.id AND a.visit_id IS NULL AND p.visit_id IS NOT NULL;

            UPDATE clinical.antimicrobial_approvals AS a
            SET status = 'Withdrawn', withdrawn_at = now(), withdrawn_reason = 'Prescription cancelled before the update'
            FROM clinical.prescriptions AS p
            WHERE a.prescription_id = p.id AND a.status = 'Pending' AND p.status = 'Cancelled';

            UPDATE clinical.antimicrobial_approvals AS a
            SET status = 'Withdrawn', withdrawn_at = now(), withdrawn_reason = 'Stay ended before the update'
            FROM inpatient.admissions AS s
            WHERE a.admission_id = s.id AND a.status = 'Pending' AND s.status NOT IN ('Admitted', 'DischargeInitiated');
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_antimicrobial_approvals_ward_order_id",
                schema: "clinical",
                table: "antimicrobial_approvals");

            migrationBuilder.DropColumn(
                name: "drug_item_id",
                schema: "clinical",
                table: "antimicrobial_approvals");

            migrationBuilder.DropColumn(
                name: "first_dose_due_by",
                schema: "clinical",
                table: "antimicrobial_approvals");

            migrationBuilder.DropColumn(
                name: "follows_rejection",
                schema: "clinical",
                table: "antimicrobial_approvals");

            migrationBuilder.DropColumn(
                name: "prescribed_by_practitioner_id",
                schema: "clinical",
                table: "antimicrobial_approvals");

            migrationBuilder.DropColumn(
                name: "visit_id",
                schema: "clinical",
                table: "antimicrobial_approvals");

            migrationBuilder.DropColumn(
                name: "ward_order_id",
                schema: "clinical",
                table: "antimicrobial_approvals");

            migrationBuilder.DropColumn(
                name: "withdrawn_at",
                schema: "clinical",
                table: "antimicrobial_approvals");

            migrationBuilder.DropColumn(
                name: "withdrawn_reason",
                schema: "clinical",
                table: "antimicrobial_approvals");
        }
    }
}
