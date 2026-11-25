using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KeepPortalFeedbackSubmissionId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "submission_id",
                schema: "engagement",
                table: "feedback_responses",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_feedback_responses_submission_id",
                schema: "engagement",
                table: "feedback_responses",
                column: "submission_id",
                unique: true,
                filter: "submission_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_feedback_responses_submission_id",
                schema: "engagement",
                table: "feedback_responses");

            migrationBuilder.DropColumn(
                name: "submission_id",
                schema: "engagement",
                table: "feedback_responses");
        }
    }
}
