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
            migrationBuilder.Sql(ImplicatedDonationBackfillSql);
            migrationBuilder.Sql(ReactionHoldBackfillSql);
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

        /// <summary>
        /// A reaction closed before the change as possible, probable or definite implicates its donation for good, as a close
        /// now does (<c>TransfusionService.SettleHoldsAsync</c>), but the old code left the donation's other units in use. At
        /// the upgrade, for the earliest such reaction of each donation:
        /// <list type="bullet">
        /// <item>every other unit still in stock is discarded, a reservation given back to its request (one unit fewer
        /// reserved, the status worked out again);</item>
        /// <item>one on the ward is held for that reaction, so it is not started, its hold is not lifted, and it is discarded
        /// when it comes back; one held for an open reaction is moved to it;</item>
        /// <item>a held unit being transfused is stopped in its record with the hold as the reason, no volume yet.</item>
        /// </list>
        /// It runs before <see cref="ReactionHoldBackfillSql"/>, notifies nobody (the discarded and held units show on the
        /// stock with their reason) and is idempotent: a discarded unit, and one on the ward already held for the reaction, are
        /// left as they are.
        /// </summary>
        internal const string ImplicatedDonationBackfillSql = """
            WITH implicating AS (
                SELECT DISTINCT ON (c.donation_id) r.id, r.component_id, r.unit_number, r.imputability, c.donation_id
                FROM specialtycare.transfusion_reactions AS r
                JOIN specialtycare.blood_components AS c ON c.id = r.component_id
                WHERE r.status = 'Closed'
                  AND r.imputability IN ('Possible', 'Probable', 'Definite')
                  AND NOT r.is_deleted
                ORDER BY c.donation_id, r.closed_at, r.id
            ),
            target AS (
                SELECT s.id, s.status, s.reserved_for_request_id, s.hold_reaction_id, i.id AS reaction_id, i.unit_number AS reaction_unit, i.imputability
                FROM specialtycare.blood_components AS s
                JOIN implicating AS i ON i.donation_id = s.donation_id AND s.id <> i.component_id
                WHERE NOT s.is_deleted
                  AND (s.status IN ('Quarantine', 'Available', 'Reserved')
                       OR (s.status = 'Issued' AND s.hold_reaction_id IS DISTINCT FROM i.id))
            ),
            settled AS (
                UPDATE specialtycare.blood_components AS c
                SET status = CASE WHEN t.status = 'Issued' THEN c.status ELSE 'Discarded' END,
                    discarded_at = CASE WHEN t.status = 'Issued' THEN c.discarded_at ELSE now() END,
                    discard_reason = CASE WHEN t.status = 'Issued' THEN c.discard_reason
                        ELSE 'The transfusion reaction to unit ' || t.reaction_unit || ' of the same donation was closed as ' || t.imputability
                             || ' (discarded on the upgrade)' END,
                    reserved_for_request_id = CASE WHEN t.status = 'Issued' THEN c.reserved_for_request_id ELSE NULL END,
                    reserved_at = CASE WHEN t.status = 'Issued' THEN c.reserved_at ELSE NULL END,
                    hold_reaction_id = CASE WHEN t.status = 'Issued' THEN t.reaction_id ELSE c.hold_reaction_id END,
                    held_at = CASE WHEN t.status = 'Issued' AND c.hold_reaction_id IS NULL THEN now() ELSE c.held_at END,
                    hold_reason = CASE WHEN t.status = 'Issued' AND c.hold_reaction_id IS NULL
                        THEN 'Reaction to unit ' || t.reaction_unit || ' of the same donation closed as ' || t.imputability || ' (held on the upgrade)'
                        ELSE c.hold_reason END,
                    hold_lifted_at = CASE WHEN t.status = 'Issued' THEN NULL ELSE c.hold_lifted_at END
                FROM target AS t
                WHERE c.id = t.id
                RETURNING c.id, t.status AS was, t.reserved_for_request_id AS request_id, t.reaction_unit, t.imputability
            ),
            released AS (
                SELECT request_id, count(*)::int AS units
                FROM settled
                WHERE was = 'Reserved' AND request_id IS NOT NULL
                GROUP BY request_id
            ),
            requests AS (
                UPDATE specialtycare.blood_requests AS r
                SET units_reserved = GREATEST(0, r.units_reserved - x.units),
                    status = CASE
                        WHEN r.status = 'Cancelled' THEN r.status
                        WHEN r.units_issued >= r.units_requested THEN 'Issued'
                        WHEN r.units_issued > 0 THEN 'PartiallyIssued'
                        WHEN GREATEST(0, r.units_reserved - x.units) >= r.units_requested THEN 'Ready'
                        WHEN r.grouped_at IS NOT NULL AND r.patient_blood_group <> 'Unknown' THEN 'InProcess'
                        ELSE 'Pending'
                    END
                FROM released AS x
                WHERE r.id = x.request_id
                RETURNING r.id
            )
            UPDATE specialtycare.transfusions AS tr
            SET status = 'Stopped',
                ended_at = GREATEST(now(), tr.started_at),
                ended_by_user_id = NULL,
                ended_by_name = 'HealthCare360 upgrade',
                stop_reason = 'Unit on hold: unit ' || h.reaction_unit || ' of the same donation caused a transfusion reaction, closed as ' || h.imputability
                              || '. Stop the bag, assess the patient and return the bag to the blood bank. (Held on the upgrade.)'
            FROM settled AS h
            JOIN specialtycare.blood_issues AS i ON i.component_id = h.id AND i.returned_at IS NULL AND NOT i.is_deleted
            WHERE h.was = 'Issued'
              AND tr.issue_id = i.id
              AND tr.status = 'InProgress'
              AND NOT tr.is_deleted;
            """;

        /// <summary>
        /// A reaction reported before the change is still open at the upgrade: it gets what a report now does, as the code
        /// would have done it (<c>TransfusionService.ReportReactionAsync</c>).
        /// <list type="bullet">
        /// <item>Every other unit of its donation that is still in the blood bank's hands or on the ward is held for it (the
        /// earliest open reaction to the donation other than the unit's own), so it is not reserved, cross-matched, issued or
        /// started. A reservation is released, the unit going back to stock (expired when it is past its expiry), and its
        /// request counts one unit fewer reserved, its status worked out again as the code does.</item>
        /// <item>A held unit being transfused is stopped in its record with the hold as the reason, no volume yet.</item>
        /// <item>The reaction's own unit, still charted as running, is stopped at the report with the volume it gave.</item>
        /// </list>
        /// Nobody is notified by the upgrade: the held units show on the blood bank's stock (on hold, with the reason), and the
        /// ward sees the stopped transfusions on the patient's units. It is idempotent: a unit already held (or whose hold an
        /// officer lifted), and a transfusion already ended, are left as they are.
        /// </summary>
        internal const string ReactionHoldBackfillSql = """
            WITH open_reaction AS (
                SELECT r.id, r.issue_id, r.component_id, r.unit_number, r.severity, r.reported_at, r.reported_by_name,
                       r.volume_transfused_ml, c.donation_id
                FROM specialtycare.transfusion_reactions AS r
                JOIN specialtycare.blood_components AS c ON c.id = r.component_id
                WHERE r.status IN ('Reported', 'UnderInvestigation') AND NOT r.is_deleted
            ),
            target AS (
                SELECT DISTINCT ON (s.id) s.id, s.status, s.reserved_for_request_id, o.id AS reaction_id, o.unit_number AS reaction_unit, o.severity
                FROM specialtycare.blood_components AS s
                JOIN open_reaction AS o ON o.donation_id = s.donation_id AND o.component_id <> s.id
                WHERE s.hold_reaction_id IS NULL
                  AND s.lifted_reaction_id IS NULL
                  AND NOT s.is_deleted
                  AND s.status IN ('Quarantine', 'Available', 'Reserved', 'Issued')
                ORDER BY s.id, o.reported_at, o.id
            ),
            held AS (
                UPDATE specialtycare.blood_components AS c
                SET hold_reaction_id = t.reaction_id,
                    held_at = now(),
                    hold_lifted_at = NULL,
                    hold_reason = 'Reaction (' || t.severity || ') reported to unit ' || t.reaction_unit || ' of the same donation (held on the upgrade)',
                    status = CASE WHEN t.status = 'Reserved' THEN CASE WHEN c.expires_at <= now() THEN 'Expired' ELSE 'Available' END ELSE c.status END,
                    reserved_for_request_id = CASE WHEN t.status = 'Reserved' THEN NULL ELSE c.reserved_for_request_id END,
                    reserved_at = CASE WHEN t.status = 'Reserved' THEN NULL ELSE c.reserved_at END
                FROM target AS t
                WHERE c.id = t.id
                RETURNING c.id, t.status AS was, t.reserved_for_request_id AS request_id, t.reaction_unit, t.severity
            ),
            released AS (
                SELECT request_id, count(*)::int AS units
                FROM held
                WHERE was = 'Reserved' AND request_id IS NOT NULL
                GROUP BY request_id
            ),
            requests AS (
                UPDATE specialtycare.blood_requests AS r
                SET units_reserved = GREATEST(0, r.units_reserved - x.units),
                    status = CASE
                        WHEN r.status = 'Cancelled' THEN r.status
                        WHEN r.units_issued >= r.units_requested THEN 'Issued'
                        WHEN r.units_issued > 0 THEN 'PartiallyIssued'
                        WHEN GREATEST(0, r.units_reserved - x.units) >= r.units_requested THEN 'Ready'
                        WHEN r.grouped_at IS NOT NULL AND r.patient_blood_group <> 'Unknown' THEN 'InProcess'
                        ELSE 'Pending'
                    END
                FROM released AS x
                WHERE r.id = x.request_id
                RETURNING r.id
            ),
            own_stopped AS (
                UPDATE specialtycare.transfusions AS tr
                SET status = 'Stopped',
                    ended_at = GREATEST(o.reported_at, tr.started_at),
                    ended_by_user_id = NULL,
                    ended_by_name = left(coalesce(o.reported_by_name, 'HealthCare360 upgrade'), 200),
                    volume_ml = o.volume_transfused_ml,
                    stop_reason = 'Transfusion reaction reported (' || o.severity || ')'
                FROM (SELECT DISTINCT ON (issue_id) * FROM open_reaction ORDER BY issue_id, reported_at, id) AS o
                WHERE tr.issue_id = o.issue_id AND tr.status = 'InProgress' AND NOT tr.is_deleted
                RETURNING tr.id
            )
            UPDATE specialtycare.transfusions AS tr
            SET status = 'Stopped',
                ended_at = GREATEST(now(), tr.started_at),
                ended_by_user_id = NULL,
                ended_by_name = 'HealthCare360 upgrade',
                stop_reason = 'Unit on hold: unit ' || h.reaction_unit || ' of the same donation caused a transfusion reaction (' || h.severity
                              || '). Stop the bag, assess the patient and return the bag to the blood bank. (Held on the upgrade.)'
            FROM held AS h
            JOIN specialtycare.blood_issues AS i ON i.component_id = h.id AND i.returned_at IS NULL AND NOT i.is_deleted
            WHERE h.was = 'Issued'
              AND tr.issue_id = i.id
              AND tr.status = 'InProgress'
              AND NOT tr.is_deleted
              AND tr.id NOT IN (SELECT id FROM own_stopped);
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
