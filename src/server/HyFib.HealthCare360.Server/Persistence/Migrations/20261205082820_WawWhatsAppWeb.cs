using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WawWhatsAppWeb : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "whatsapp_web_acknowledgements",
                schema: "integrations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    statement_version = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    acknowledged_by = table.Column<Guid>(type: "uuid", nullable: true),
                    acknowledged_by_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("pk_whatsapp_web_acknowledgements", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "whatsapp_web_commands",
                schema: "integrations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    test_recipient = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    succeeded = table.Column<bool>(type: "boolean", nullable: true),
                    result = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("pk_whatsapp_web_commands", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "whatsapp_web_sends",
                schema: "integrations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    recipient = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    recipient_index = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    prefix_fingerprint = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    is_document = table.Column<bool>(type: "boolean", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sending_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    next_send_after = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    delivery_reported = table.Column<bool>(type: "boolean", nullable: false),
                    error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_whatsapp_web_sends", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "whatsapp_web_status",
                schema: "integrations",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    node = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    state_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    qr = table.Column<string>(type: "text", nullable: true),
                    qr_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sent_today = table.Column<int>(type: "integer", nullable: false),
                    last_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    selector_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_whatsapp_web_status", x => x.key);
                });

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_web_acknowledgements_acknowledged_at",
                schema: "integrations",
                table: "whatsapp_web_acknowledgements",
                column: "acknowledged_at");

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_web_acknowledgements_is_deleted",
                schema: "integrations",
                table: "whatsapp_web_acknowledgements",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_web_commands_completed_at_created_at",
                schema: "integrations",
                table: "whatsapp_web_commands",
                columns: new[] { "completed_at", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_web_commands_is_deleted",
                schema: "integrations",
                table: "whatsapp_web_commands",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_web_sends_created_at",
                schema: "integrations",
                table: "whatsapp_web_sends",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_web_sends_recipient_index_sent_at",
                schema: "integrations",
                table: "whatsapp_web_sends",
                columns: new[] { "recipient_index", "sent_at" });

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_web_sends_reference",
                schema: "integrations",
                table: "whatsapp_web_sends",
                column: "reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_web_sends_sent_at",
                schema: "integrations",
                table: "whatsapp_web_sends",
                column: "sent_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "whatsapp_web_acknowledgements",
                schema: "integrations");

            migrationBuilder.DropTable(
                name: "whatsapp_web_commands",
                schema: "integrations");

            migrationBuilder.DropTable(
                name: "whatsapp_web_sends",
                schema: "integrations");

            migrationBuilder.DropTable(
                name: "whatsapp_web_status",
                schema: "integrations");
        }
    }
}
