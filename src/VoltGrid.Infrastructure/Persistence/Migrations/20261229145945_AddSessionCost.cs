using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VoltGrid.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSessionCost : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "Cost",
                table: "ChargingSessions",
                type: "numeric(10,2)",
                precision: 10,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                table: "ChargingSessions",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Cost",
                table: "ChargingSessions");

            migrationBuilder.DropColumn(
                name: "Currency",
                table: "ChargingSessions");
        }
    }
}
