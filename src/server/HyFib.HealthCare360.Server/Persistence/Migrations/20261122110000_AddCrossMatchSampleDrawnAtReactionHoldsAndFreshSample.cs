using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCrossMatchSampleDrawnAtReactionHoldsAndFreshSample : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "sample_drawn_at",
                schema: "specialtycare",
                table: "crossmatches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "previous_sample_drawn_at",
                schema: "specialtycare",
                table: "blood_requests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "previous_sample_drawn_by",
                schema: "specialtycare",
                table: "blood_requests",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "previous_sample_received_at",
                schema: "specialtycare",
                table: "blood_requests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "sample_replaced_at",
                schema: "specialtycare",
                table: "blood_requests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "held_at",
                schema: "specialtycare",
                table: "blood_components",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "hold_lifted_at",
                schema: "specialtycare",
                table: "blood_components",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "hold_reaction_id",
                schema: "specialtycare",
                table: "blood_components",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "hold_reason",
                schema: "specialtycare",
                table: "blood_components",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "lifted_reaction_id",
                schema: "specialtycare",
                table: "blood_components",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_blood_components_hold_reaction_id",
                schema: "specialtycare",
                table: "blood_components",
                column: "hold_reaction_id");

            migrationBuilder.CreateIndex(
                name: "ix_blood_components_lifted_reaction_id",
                schema: "specialtycare",
                table: "blood_components",
                column: "lifted_reaction_id");

            migrationBuilder.Sql(CrossMatchDrawSql);
        }

        /// <summary>
        /// A cross-match is valid for 72 hours from when the patient's sample was drawn, no longer from the bench test. A
        /// cross-match recorded before the change has no draw time of its own: it is given the earliest of its bench time,
        /// the request's draw and, when a second sample only confirmed the first one's group, the first sample's draw. That is
        /// what the code already counts from for such a row, so this only stores it. It is idempotent.
        /// </summary>
        internal const string CrossMatchDrawSql = """
            UPDATE specialtycare.crossmatches AS c
            SET sample_drawn_at = LEAST(
                c.performed_at,
                r.sample_drawn_at,
                CASE WHEN r.regrouped_at IS NOT NULL AND r.first_sample_group = r.patient_blood_group THEN r.first_sample_drawn_at END)
            FROM specialtycare.blood_requests AS r
            WHERE r.id = c.request_id
              AND r.sample_drawn_at IS NOT NULL
              AND c.sample_drawn_at IS NULL;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_blood_components_hold_reaction_id",
                schema: "specialtycare",
                table: "blood_components");

            migrationBuilder.DropIndex(
                name: "ix_blood_components_lifted_reaction_id",
                schema: "specialtycare",
                table: "blood_components");

            migrationBuilder.DropColumn(
                name: "sample_drawn_at",
                schema: "specialtycare",
                table: "crossmatches");

            migrationBuilder.DropColumn(
                name: "previous_sample_drawn_at",
                schema: "specialtycare",
                table: "blood_requests");

            migrationBuilder.DropColumn(
                name: "previous_sample_drawn_by",
                schema: "specialtycare",
                table: "blood_requests");

            migrationBuilder.DropColumn(
                name: "previous_sample_received_at",
                schema: "specialtycare",
                table: "blood_requests");

            migrationBuilder.DropColumn(
                name: "sample_replaced_at",
                schema: "specialtycare",
                table: "blood_requests");

            migrationBuilder.DropColumn(
                name: "held_at",
                schema: "specialtycare",
                table: "blood_components");

            migrationBuilder.DropColumn(
                name: "hold_lifted_at",
                schema: "specialtycare",
                table: "blood_components");

            migrationBuilder.DropColumn(
                name: "hold_reaction_id",
                schema: "specialtycare",
                table: "blood_components");

            migrationBuilder.DropColumn(
                name: "hold_reason",
                schema: "specialtycare",
                table: "blood_components");

            migrationBuilder.DropColumn(
                name: "lifted_reaction_id",
                schema: "specialtycare",
                table: "blood_components");
        }
    }
}
