using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWaveSixSevenSafetyAndPayrollFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "overdue_alert_closed_at",
                schema: "supportservices",
                table: "waste_bags",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "overdue_alerted_at",
                schema: "supportservices",
                table: "waste_bags",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "yellow_sub_category",
                schema: "supportservices",
                table: "waste_bags",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "escalated_at",
                schema: "virtualcare",
                table: "rpm_alerts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "escalation_level",
                schema: "virtualcare",
                table: "rpm_alerts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "escalations",
                schema: "virtualcare",
                table: "rpm_alerts",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "nobody_paged",
                schema: "virtualcare",
                table: "rpm_alerts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "paging_gap",
                schema: "virtualcare",
                table: "rpm_alerts",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "minimum_wage_held",
                schema: "hr",
                table: "payslips",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "minimum_wage_shortfall",
                schema: "hr",
                table: "payslips",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "minimum_wage_unchecked",
                schema: "hr",
                table: "payslips",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "disability_certificate_file_id",
                schema: "hr",
                table: "employees",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "disability_certificate_number",
                schema: "hr",
                table: "employees",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "disability_issued_by",
                schema: "hr",
                table: "employees",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "disability_valid_until",
                schema: "hr",
                table: "employees",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "has_disability",
                schema: "hr",
                table: "employees",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "completed_by_user_id",
                schema: "quality",
                table: "capas",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "police_clearance",
                schema: "supportservices",
                table: "body_records",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);

            migrationBuilder.AddColumn<string>(
                name: "clearance_case_number",
                schema: "supportservices",
                table: "body_records",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "clearance_date",
                schema: "supportservices",
                table: "body_records",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "clearance_officer_name",
                schema: "supportservices",
                table: "body_records",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "clearance_officer_number",
                schema: "supportservices",
                table: "body_records",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "clearance_station",
                schema: "supportservices",
                table: "body_records",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "release_bill_status",
                schema: "supportservices",
                table: "body_records",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "release_dues_amount",
                schema: "supportservices",
                table: "body_records",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "release_mccd_number",
                schema: "supportservices",
                table: "body_records",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "release_tag_age_years",
                schema: "supportservices",
                table: "body_records",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "release_tag_name",
                schema: "supportservices",
                table: "body_records",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "release_tag_number",
                schema: "supportservices",
                table: "body_records",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "release_tag_uhid",
                schema: "supportservices",
                table: "body_records",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "minimum_wage_settings",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    state_code = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    category = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    monthly_wage = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_minimum_wage_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "statutory_rate_settings",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    pf_wage_ceiling = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    pf_employee_rate = table.Column<decimal>(type: "numeric(7,6)", precision: 7, scale: 6, nullable: false),
                    pf_employer_rate = table.Column<decimal>(type: "numeric(7,6)", precision: 7, scale: 6, nullable: false),
                    esi_wage_ceiling = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    esi_disability_wage_ceiling = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    esi_employee_rate = table.Column<decimal>(type: "numeric(7,6)", precision: 7, scale: 6, nullable: false),
                    esi_employer_rate = table.Column<decimal>(type: "numeric(7,6)", precision: 7, scale: 6, nullable: false),
                    eps_wage_ceiling = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    edli_wage_ceiling = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    eps_rate = table.Column<decimal>(type: "numeric(7,6)", precision: 7, scale: 6, nullable: false),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_statutory_rate_settings", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_rpm_alerts_status_severity_raised_at",
                schema: "virtualcare",
                table: "rpm_alerts",
                columns: new[] { "status", "severity", "raised_at" });

            migrationBuilder.CreateIndex(
                name: "ix_minimum_wage_settings_is_deleted",
                schema: "hr",
                table: "minimum_wage_settings",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_minimum_wage_settings_state_code_category_effective_from",
                schema: "hr",
                table: "minimum_wage_settings",
                columns: new[] { "state_code", "category", "effective_from" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_statutory_rate_settings_effective_from",
                schema: "hr",
                table: "statutory_rate_settings",
                column: "effective_from",
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_statutory_rate_settings_is_deleted",
                schema: "hr",
                table: "statutory_rate_settings",
                column: "is_deleted");

            migrationBuilder.Sql(LegacyCompletedCapaSql);
            migrationBuilder.Sql(LegacyProcessedPayrollSql);
        }

        /// <summary>
        /// Actions completed before HC360 kept who completed them have no completer on record, so the rule that someone other
        /// than whoever completed an action checks that it worked could not hold for them: the quality manager who completed one
        /// could confirm it themselves. They go back in progress, with the note of what was done kept for whoever completes them
        /// again; the effectiveness check then follows the new rules (its date, and a second person). It is idempotent.
        /// </summary>
        internal const string LegacyCompletedCapaSql = """
            UPDATE quality.capas
            SET status = 'InProgress',
                completed_at = NULL,
                effectiveness_check_due = NULL
            WHERE status = 'Completed'
              AND completed_by_user_id IS NULL;
            """;

        /// <summary>
        /// Payrolls processed before HC360 compared payslips with the minimum wage have every payslip marked as neither held nor
        /// unchecked, which approval trusts: they go back to draft, to be processed again (and so checked) before they can be
        /// approved. Approved and paid months keep what they were worked out with. It is idempotent.
        /// </summary>
        internal const string LegacyProcessedPayrollSql = """
            UPDATE hr.payroll_runs
            SET status = 'Draft'
            WHERE status = 'Processed';
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "minimum_wage_settings",
                schema: "hr");

            migrationBuilder.DropTable(
                name: "statutory_rate_settings",
                schema: "hr");

            migrationBuilder.DropIndex(
                name: "ix_rpm_alerts_status_severity_raised_at",
                schema: "virtualcare",
                table: "rpm_alerts");

            migrationBuilder.DropColumn(
                name: "overdue_alert_closed_at",
                schema: "supportservices",
                table: "waste_bags");

            migrationBuilder.DropColumn(
                name: "overdue_alerted_at",
                schema: "supportservices",
                table: "waste_bags");

            migrationBuilder.DropColumn(
                name: "yellow_sub_category",
                schema: "supportservices",
                table: "waste_bags");

            migrationBuilder.DropColumn(
                name: "escalated_at",
                schema: "virtualcare",
                table: "rpm_alerts");

            migrationBuilder.DropColumn(
                name: "escalation_level",
                schema: "virtualcare",
                table: "rpm_alerts");

            migrationBuilder.DropColumn(
                name: "escalations",
                schema: "virtualcare",
                table: "rpm_alerts");

            migrationBuilder.DropColumn(
                name: "nobody_paged",
                schema: "virtualcare",
                table: "rpm_alerts");

            migrationBuilder.DropColumn(
                name: "paging_gap",
                schema: "virtualcare",
                table: "rpm_alerts");

            migrationBuilder.DropColumn(
                name: "minimum_wage_held",
                schema: "hr",
                table: "payslips");

            migrationBuilder.DropColumn(
                name: "minimum_wage_shortfall",
                schema: "hr",
                table: "payslips");

            migrationBuilder.DropColumn(
                name: "minimum_wage_unchecked",
                schema: "hr",
                table: "payslips");

            migrationBuilder.DropColumn(
                name: "disability_certificate_file_id",
                schema: "hr",
                table: "employees");

            migrationBuilder.DropColumn(
                name: "disability_certificate_number",
                schema: "hr",
                table: "employees");

            migrationBuilder.DropColumn(
                name: "disability_issued_by",
                schema: "hr",
                table: "employees");

            migrationBuilder.DropColumn(
                name: "disability_valid_until",
                schema: "hr",
                table: "employees");

            migrationBuilder.DropColumn(
                name: "has_disability",
                schema: "hr",
                table: "employees");

            migrationBuilder.DropColumn(
                name: "completed_by_user_id",
                schema: "quality",
                table: "capas");

            migrationBuilder.DropColumn(
                name: "clearance_case_number",
                schema: "supportservices",
                table: "body_records");

            migrationBuilder.DropColumn(
                name: "clearance_date",
                schema: "supportservices",
                table: "body_records");

            migrationBuilder.DropColumn(
                name: "clearance_officer_name",
                schema: "supportservices",
                table: "body_records");

            migrationBuilder.DropColumn(
                name: "clearance_officer_number",
                schema: "supportservices",
                table: "body_records");

            migrationBuilder.DropColumn(
                name: "clearance_station",
                schema: "supportservices",
                table: "body_records");

            migrationBuilder.DropColumn(
                name: "release_bill_status",
                schema: "supportservices",
                table: "body_records");

            migrationBuilder.DropColumn(
                name: "release_dues_amount",
                schema: "supportservices",
                table: "body_records");

            migrationBuilder.DropColumn(
                name: "release_mccd_number",
                schema: "supportservices",
                table: "body_records");

            migrationBuilder.DropColumn(
                name: "release_tag_age_years",
                schema: "supportservices",
                table: "body_records");

            migrationBuilder.DropColumn(
                name: "release_tag_name",
                schema: "supportservices",
                table: "body_records");

            migrationBuilder.DropColumn(
                name: "release_tag_number",
                schema: "supportservices",
                table: "body_records");

            migrationBuilder.DropColumn(
                name: "release_tag_uhid",
                schema: "supportservices",
                table: "body_records");

            migrationBuilder.AlterColumn<string>(
                name: "police_clearance",
                schema: "supportservices",
                table: "body_records",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500,
                oldNullable: true);
        }
    }
}
