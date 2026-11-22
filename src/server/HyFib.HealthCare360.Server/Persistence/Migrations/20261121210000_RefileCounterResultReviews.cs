using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RefileCounterResultReviews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(RefileSql);
        }

        /// <summary>
        /// The result reviews of lab reports ordered at the lab counter before a counter order's hospital doctor reached the
        /// review (L4) were filed with no doctor and an empty facility, so no doctor ever saw them. Each takes the doctor the
        /// counter order names and the lab report's facility, filling only what it lacks and never replacing a doctor or a
        /// facility already there; reviews of clinical orders (order_id set) are left alone.
        /// </summary>
        internal const string RefileSql = """
            UPDATE clinical.result_reviews AS r
            SET practitioner_id = COALESCE(r.practitioner_id, o.ordering_practitioner_id),
                facility_id = CASE WHEN r.facility_id = '00000000-0000-0000-0000-000000000000'::uuid THEN lr.facility_id ELSE r.facility_id END
            FROM diagnostics.lab_reports AS lr
            JOIN diagnostics.lab_orders AS o ON o.id = lr.lab_order_id
            WHERE r.report_id = lr.id
              AND r.order_id IS NULL
              AND ((r.practitioner_id IS NULL AND o.ordering_practitioner_id IS NOT NULL)
                   OR r.facility_id = '00000000-0000-0000-0000-000000000000'::uuid);
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
