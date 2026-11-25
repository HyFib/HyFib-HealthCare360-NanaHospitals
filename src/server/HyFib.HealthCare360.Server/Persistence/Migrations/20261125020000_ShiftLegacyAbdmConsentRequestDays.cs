using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ShiftLegacyAbdmConsentRequestDays : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(LegacyFailedConsentDaysSql);
        }

        /// <summary>
        /// A consent request kept its erase date as a UTC day (erase after 23:59:59 UTC) until it became the hospital's (IST)
        /// day. A failed request is asked again with its own dates, its erase date read back as an IST day, so one kept the old
        /// way would ask to keep the records a day longer. Its erase date moves to the end of the IST day it stood for (5½ hours
        /// earlier). Only failed requests are asked again, and only those still kept the old way (at 23:59 UTC) are moved, so it
        /// is idempotent; the requests the consent manager has keep what was sent.
        /// </summary>
        internal const string LegacyFailedConsentDaysSql = """
            UPDATE interop.abdm_consent_requests
            SET data_erase_at = data_erase_at - interval '5 hours 30 minutes'
            WHERE status = 'Failed'
              AND (data_erase_at AT TIME ZONE 'UTC')::time >= time '23:59';
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
