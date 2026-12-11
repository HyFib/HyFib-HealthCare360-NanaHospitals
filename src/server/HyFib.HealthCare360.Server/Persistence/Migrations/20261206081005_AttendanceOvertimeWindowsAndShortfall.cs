using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AttendanceOvertimeWindowsAndShortfall : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "overtime_window_minutes",
                schema: "hr",
                table: "attendance_days",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "shortfall_minutes",
                schema: "hr",
                table: "attendance_days",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "overtime_window_minutes",
                schema: "hr",
                table: "attendance_days");

            migrationBuilder.DropColumn(
                name: "shortfall_minutes",
                schema: "hr",
                table: "attendance_days");
        }
    }
}
