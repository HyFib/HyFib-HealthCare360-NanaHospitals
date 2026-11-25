using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAwaitingSerologyAndSurgicalCountsFlag : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "counts_waived_at",
                schema: "specialtycare",
                table: "surgery_bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "counts_waived_by_name",
                schema: "specialtycare",
                table: "surgery_bookings",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "counts_waived_by_user_id",
                schema: "specialtycare",
                table: "surgery_bookings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "counts_waived_reason",
                schema: "specialtycare",
                table: "surgery_bookings",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "needs_no_surgical_counts",
                schema: "org",
                table: "service_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "rescreening_overdue",
                schema: "specialtycare",
                table: "dialysis_sessions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "rescreening_override_by_name",
                schema: "specialtycare",
                table: "dialysis_sessions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rescreening_override_by_user_id",
                schema: "specialtycare",
                table: "dialysis_sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "rescreening_override_reason",
                schema: "specialtycare",
                table: "dialysis_sessions",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.Sql(LegacySeroStatusSql);
        }

        /// <summary>
        /// Before the change a profile took its infection status and test date from the enrolment form, sero-negative unless
        /// someone chose otherwise, with no lab result behind them. A sero-negative patient now stays on the shared machines
        /// only on a verified re-screening, so the test date typed on the form, which no result supports, is cleared (it is
        /// kept in the profile's "changed by" note). The patient stays sero-negative, on the machines they use, but is
        /// overdue for re-screening at once: each booking and start needs the nephrologist's or a consultant's clinical
        /// reason, audited at Critical, until a re-screening is recorded on verified results of the three screens (Change
        /// infection status, sero-negative). Moving every such patient to awaiting serology instead would leave them all to
        /// the one or two machines a unit keeps for it. A positive status typed on the form is kept: it isolates the patient.
        /// A status that came with a lab result is left as it is. It is idempotent.
        /// </summary>
        internal const string LegacySeroStatusSql = """
            UPDATE specialtycare.dialysis_profiles
            SET sero_changed_by_name = left('HealthCare360 upgrade: tested ' || to_char(sero_tested_on, 'DD Mon YYYY')
                                            || ' as typed on the old form, no verified result on record', 200),
                sero_change_requested_by_name = NULL,
                sero_tested_on = NULL
            WHERE sero_status = 'Negative'
              AND sero_lab_result_id IS NULL
              AND sero_tested_on IS NOT NULL;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "counts_waived_at",
                schema: "specialtycare",
                table: "surgery_bookings");

            migrationBuilder.DropColumn(
                name: "counts_waived_by_name",
                schema: "specialtycare",
                table: "surgery_bookings");

            migrationBuilder.DropColumn(
                name: "counts_waived_by_user_id",
                schema: "specialtycare",
                table: "surgery_bookings");

            migrationBuilder.DropColumn(
                name: "counts_waived_reason",
                schema: "specialtycare",
                table: "surgery_bookings");

            migrationBuilder.DropColumn(
                name: "needs_no_surgical_counts",
                schema: "org",
                table: "service_items");

            migrationBuilder.DropColumn(
                name: "rescreening_overdue",
                schema: "specialtycare",
                table: "dialysis_sessions");

            migrationBuilder.DropColumn(
                name: "rescreening_override_by_name",
                schema: "specialtycare",
                table: "dialysis_sessions");

            migrationBuilder.DropColumn(
                name: "rescreening_override_by_user_id",
                schema: "specialtycare",
                table: "dialysis_sessions");

            migrationBuilder.DropColumn(
                name: "rescreening_override_reason",
                schema: "specialtycare",
                table: "dialysis_sessions");
        }
    }
}
