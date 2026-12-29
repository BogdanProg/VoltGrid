using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VoltGrid.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOneActiveSessionPerTag : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ChargingSessions_RfidTagId",
                table: "ChargingSessions");

            migrationBuilder.CreateIndex(
                name: "IX_ChargingSessions_RfidTagId",
                table: "ChargingSessions",
                column: "RfidTagId",
                unique: true,
                filter: "\"Status\" = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ChargingSessions_RfidTagId",
                table: "ChargingSessions");

            migrationBuilder.CreateIndex(
                name: "IX_ChargingSessions_RfidTagId",
                table: "ChargingSessions",
                column: "RfidTagId");
        }
    }
}
