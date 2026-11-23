using System;
using System.Collections.Generic;
using HyFib.HealthCare360.Modules.Patients.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OneOpenOutPatientVisitPerDay : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<List<Guid>>(
                name: "notification_log_ids",
                schema: "scheduling",
                table: "appointment_reminders",
                type: "uuid[]",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "visit_date",
                schema: "patients",
                table: "visits",
                type: "date",
                nullable: false,
                computedColumnSql: "(visited_at AT TIME ZONE 'Asia/Kolkata')::date",
                stored: true);

            // Two open out-patient visits of one patient on one hospital day, left by a database that kept running the release
            // before (which took no lock at check-in), would make the index fail: the check stops the upgrade first, naming them,
            // and changes nothing (OpenVisitDuplicates; DEPLOYMENT.md, "Before upgrading: two open visits of one patient on one day").
            migrationBuilder.Sql(OpenVisitDuplicates.StopUpgradeSql);

            migrationBuilder.CreateIndex(
                name: "ux_visits_one_open_out_patient_visit_per_day",
                schema: "patients",
                table: "visits",
                columns: new[] { "patient_id", "facility_id", "department_id", "visit_date" },
                unique: true,
                filter: "type = 'OutPatient' AND status IN ('Open', 'InProgress') AND is_deleted = false AND visit_date >= DATE '2026-11-22'")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_visits_one_open_out_patient_visit_per_day",
                schema: "patients",
                table: "visits");

            migrationBuilder.DropColumn(
                name: "visit_date",
                schema: "patients",
                table: "visits");

            migrationBuilder.DropColumn(
                name: "notification_log_ids",
                schema: "scheduling",
                table: "appointment_reminders");
        }
    }
}
