using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AlertOncePerOutboxMessage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "source_message_id",
                schema: "platform",
                table: "user_notifications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "source_sequence",
                schema: "platform",
                table: "user_notifications",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_user_notifications_source_message",
                schema: "platform",
                table: "user_notifications",
                columns: new[] { "user_id", "source_message_id", "source_sequence" },
                unique: true,
                filter: "source_message_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_user_notifications_source_message",
                schema: "platform",
                table: "user_notifications");

            migrationBuilder.DropColumn(
                name: "source_message_id",
                schema: "platform",
                table: "user_notifications");

            migrationBuilder.DropColumn(
                name: "source_sequence",
                schema: "platform",
                table: "user_notifications");
        }
    }
}
