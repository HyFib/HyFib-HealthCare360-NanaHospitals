using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CopyStoredDocumentsToOneDrive : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "copied_at",
                schema: "platform",
                table: "stored_files",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "copy_attempts",
                schema: "platform",
                table: "stored_files",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "copy_error",
                schema: "platform",
                table: "stored_files",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "copy_hash",
                schema: "platform",
                table: "stored_files",
                type: "character varying(28)",
                maxLength: 28,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_stored_files_not_copied",
                schema: "platform",
                table: "stored_files",
                column: "created_at",
                filter: "copied_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stored_files_not_copied",
                schema: "platform",
                table: "stored_files");

            migrationBuilder.DropColumn(
                name: "copied_at",
                schema: "platform",
                table: "stored_files");

            migrationBuilder.DropColumn(
                name: "copy_attempts",
                schema: "platform",
                table: "stored_files");

            migrationBuilder.DropColumn(
                name: "copy_error",
                schema: "platform",
                table: "stored_files");

            migrationBuilder.DropColumn(
                name: "copy_hash",
                schema: "platform",
                table: "stored_files");
        }
    }
}
