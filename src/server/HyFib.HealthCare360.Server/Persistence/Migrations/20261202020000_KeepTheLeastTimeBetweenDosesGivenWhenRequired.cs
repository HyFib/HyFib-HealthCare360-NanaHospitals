using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HyFib.HealthCare360.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KeepTheLeastTimeBetweenDosesGivenWhenRequired : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "min_interval_hours",
                schema: "clinical",
                table: "prescription_items",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "max_doses_per24hours",
                schema: "inpatient",
                table: "medication_orders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "min_interval_hours",
                schema: "inpatient",
                table: "medication_orders",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "min_interval_hours",
                schema: "clinical",
                table: "prescription_items");

            migrationBuilder.DropColumn(
                name: "max_doses_per24hours",
                schema: "inpatient",
                table: "medication_orders");

            migrationBuilder.DropColumn(
                name: "min_interval_hours",
                schema: "inpatient",
                table: "medication_orders");
        }
    }
}
