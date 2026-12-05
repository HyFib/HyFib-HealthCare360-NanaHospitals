using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <summary>
    /// Document templates on every generated document (SRS TPL-01, TPL-03): named variants of how each kind and type of
    /// document prints, each save an immutable version, and the issued-document register of financial documents. The
    /// database refuses to change or delete a template version, and keeps each register line as the original was issued:
    /// only its reprints are counted. Each kind's first version is made at start-up from its old print.{key} setting.
    /// </summary>
    public partial class TplDocumentTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "document_templates",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    is_default = table.Column<bool>(type: "boolean", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    current_version = table.Column<int>(type: "integer", nullable: false),
                    current_version_id = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("pk_document_templates", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "issued_documents",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    template_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    first_issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    first_issued_by = table.Column<Guid>(type: "uuid", nullable: true),
                    content_sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    reprint_count = table.Column<int>(type: "integer", nullable: false),
                    last_reprinted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_reprinted_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_issued_documents", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "document_template_versions",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    template_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    options = table.Column<string>(type: "jsonb", nullable: false),
                    note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_template_versions", x => x.id);
                    table.ForeignKey(
                        name: "fk_document_template_versions_document_templates_template_id",
                        column: x => x.template_id,
                        principalSchema: "platform",
                        principalTable: "document_templates",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_document_template_versions_template_id_number",
                schema: "platform",
                table: "document_template_versions",
                columns: new[] { "template_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_document_templates_document_type_facility_id",
                schema: "platform",
                table: "document_templates",
                columns: new[] { "document_type", "facility_id" },
                unique: true,
                filter: "is_default")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_document_templates_document_type_facility_id_name",
                schema: "platform",
                table: "document_templates",
                columns: new[] { "document_type", "facility_id", "name" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_document_templates_is_deleted",
                schema: "platform",
                table: "document_templates",
                column: "is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_issued_documents_document_number",
                schema: "platform",
                table: "issued_documents",
                column: "document_number");

            migrationBuilder.CreateIndex(
                name: "ix_issued_documents_document_type_record_id",
                schema: "platform",
                table: "issued_documents",
                columns: new[] { "document_type", "record_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_issued_documents_facility_id_first_issued_at",
                schema: "platform",
                table: "issued_documents",
                columns: new[] { "facility_id", "first_issued_at" });

            // hand-written: begin
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION platform.protect_document_template_versions() RETURNS trigger AS $$
                BEGIN
                    RAISE EXCEPTION '%.% is append-only: a saved template version is never changed or deleted', TG_TABLE_SCHEMA, TG_TABLE_NAME;
                END;
                $$ LANGUAGE plpgsql;

                CREATE OR REPLACE TRIGGER trg_protect_document_template_versions BEFORE DELETE OR UPDATE ON platform.document_template_versions
                    FOR EACH ROW EXECUTE FUNCTION platform.protect_document_template_versions();
                CREATE OR REPLACE TRIGGER trg_protect_document_template_versions_truncate BEFORE TRUNCATE ON platform.document_template_versions
                    FOR EACH STATEMENT EXECUTE FUNCTION platform.protect_document_template_versions();

                CREATE OR REPLACE FUNCTION platform.protect_issued_documents() RETURNS trigger AS $$
                BEGIN
                    IF TG_OP = 'UPDATE'
                        AND NEW.id = OLD.id AND NEW.document_type = OLD.document_type AND NEW.record_id = OLD.record_id
                        AND NEW.document_number = OLD.document_number AND NEW.facility_id IS NOT DISTINCT FROM OLD.facility_id
                        AND NEW.template_version_id IS NOT DISTINCT FROM OLD.template_version_id
                        AND NEW.first_issued_at = OLD.first_issued_at AND NEW.first_issued_by IS NOT DISTINCT FROM OLD.first_issued_by
                        AND NEW.content_sha256 = OLD.content_sha256 AND NEW.reprint_count >= OLD.reprint_count THEN
                        RETURN NEW;
                    END IF;
                    RAISE EXCEPTION '%.% keeps each document as it was first issued: only its reprints are counted', TG_TABLE_SCHEMA, TG_TABLE_NAME;
                END;
                $$ LANGUAGE plpgsql;

                CREATE OR REPLACE TRIGGER trg_protect_issued_documents BEFORE DELETE OR UPDATE ON platform.issued_documents
                    FOR EACH ROW EXECUTE FUNCTION platform.protect_issued_documents();
                CREATE OR REPLACE TRIGGER trg_protect_issued_documents_truncate BEFORE TRUNCATE ON platform.issued_documents
                    FOR EACH STATEMENT EXECUTE FUNCTION platform.protect_issued_documents();
                """);
            // hand-written: end
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "document_template_versions",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "issued_documents",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "document_templates",
                schema: "platform");

            // hand-written: begin
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS platform.protect_document_template_versions();");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS platform.protect_issued_documents();");
            // hand-written: end
        }
    }
}
