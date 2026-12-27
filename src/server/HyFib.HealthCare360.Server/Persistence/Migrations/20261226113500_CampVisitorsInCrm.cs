using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CampVisitorsInCrm : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "camp_visitor_id",
                schema: "engagement",
                table: "leads",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "may_contact",
                schema: "pharmacy",
                table: "camp_visitors",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "ix_leads_camp_visitor_id",
                schema: "engagement",
                table: "leads",
                column: "camp_visitor_id",
                unique: true,
                filter: "camp_visitor_id IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_leads_camp_visitors_camp_visitor_id",
                schema: "engagement",
                table: "leads",
                column: "camp_visitor_id",
                principalSchema: "pharmacy",
                principalTable: "camp_visitors",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_leads_camp_visitors_camp_visitor_id",
                schema: "engagement",
                table: "leads");

            migrationBuilder.DropIndex(
                name: "ix_leads_camp_visitor_id",
                schema: "engagement",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "camp_visitor_id",
                schema: "engagement",
                table: "leads");

            migrationBuilder.DropColumn(
                name: "may_contact",
                schema: "pharmacy",
                table: "camp_visitors");
        }
    }
}
