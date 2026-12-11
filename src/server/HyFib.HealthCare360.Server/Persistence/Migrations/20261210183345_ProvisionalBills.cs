using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProvisionalBills : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "provisional_bills",
                schema: "billing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ip_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    admission_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pre_authorization_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    number = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    purpose = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    as_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    net_charges = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    non_payable = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    presented = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    approved_so_far = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    further_requested = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    file_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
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
                    table.PrimaryKey("pk_provisional_bills", x => x.id);
                    table.ForeignKey(
                        name: "fk_provisional_bills_ip_accounts_ip_account_id",
                        column: x => x.ip_account_id,
                        principalSchema: "billing",
                        principalTable: "ip_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_provisional_bills_payers_payer_id",
                        column: x => x.payer_id,
                        principalSchema: "billing",
                        principalTable: "payers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_provisional_bills_pre_authorizations_pre_authorization_id",
                        column: x => x.pre_authorization_id,
                        principalSchema: "billing",
                        principalTable: "pre_authorizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_provisional_bills_stored_files_file_id",
                        column: x => x.file_id,
                        principalSchema: "platform",
                        principalTable: "stored_files",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_provisional_bills_facility_id",
                schema: "billing",
                table: "provisional_bills",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_provisional_bills_file_id",
                schema: "billing",
                table: "provisional_bills",
                column: "file_id");

            migrationBuilder.CreateIndex(
                name: "ix_provisional_bills_ip_account_id_sequence",
                schema: "billing",
                table: "provisional_bills",
                columns: new[] { "ip_account_id", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_provisional_bills_is_deleted",
                schema: "billing",
                table: "provisional_bills",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_provisional_bills_number",
                schema: "billing",
                table: "provisional_bills",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_provisional_bills_payer_id",
                schema: "billing",
                table: "provisional_bills",
                column: "payer_id");

            migrationBuilder.CreateIndex(
                name: "ix_provisional_bills_pre_authorization_id",
                schema: "billing",
                table: "provisional_bills",
                column: "pre_authorization_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "provisional_bills",
                schema: "billing");
        }
    }
}
