using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProveFamilyMembersNumber : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "account_phone_confirmed_at",
                schema: "patients",
                table: "portal_family_links",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "member_code_hash",
                schema: "patients",
                table: "portal_family_codes",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.Sql(Sql);
        }

        /// <summary>
        /// A family link shows the patient's records only once the family member's number is proved theirs (FO-1,
        /// <c>PortalFamilyLink.AccountPhoneConfirmedAt</c>). A link made in the portal was proved when it was made: its
        /// account holder signed in with the number by a code sent to it. A link the front desk made was not: the desk typed
        /// the number, and only the patient's number got a code, so a digit typed wrong gave a stranger the patient's
        /// records. Those still in force are ended, with the reason on each, and the family member is added again with a code
        /// to each number (or in the portal, with a code from the patient). Ended links are history, and stay as they are.
        /// </summary>
        internal const string Sql = """
            UPDATE patients.portal_family_links
            SET account_phone_confirmed_at = linked_at
            WHERE source = 'PortalCode' AND account_phone_confirmed_at IS NULL;

            UPDATE patients.portal_family_links
            SET revoked_at = now(),
                revoked_reason = 'Ended: the family member''s number was never confirmed with a code sent to it. Share the records again at the front desk.'
            WHERE source = 'FrontDesk' AND revoked_at IS NULL AND account_phone_confirmed_at IS NULL;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "account_phone_confirmed_at",
                schema: "patients",
                table: "portal_family_links");

            migrationBuilder.DropColumn(
                name: "member_code_hash",
                schema: "patients",
                table: "portal_family_codes");
        }
    }
}
